using System.ComponentModel;
using System.Diagnostics;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.Hardware.Windows.Monitoring;

/// <summary>One collector lifetime. Returns its exit code after releasing the session and process.</summary>
public delegate Task<int> FrameCaptureAttempt(
    Action onStarted, Action<PresentedFrame> onFrame, CancellationToken cancellationToken);

/// <summary>
/// Read-only ETW render-present capture in an owned, hidden upstream PresentMon process. No game injection,
/// service installation, hardware queries, or CSV files. The main UI can be hidden without pausing capture.
/// </summary>
public sealed class WindowsFrameRateSource : IFrameRateSource
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    private readonly FrameCaptureAttempt capture;
    private readonly object sync = new();
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly IProcessTargetProvider targets;
    private readonly TimeProvider timeProvider;
    private readonly string? executablePath;
    private readonly FrameTargetSelection selection = new(Environment.ProcessId);
    private readonly FrameRateAccumulator accumulator = new();
    private CancellationTokenSource? lifetimeCancellation;
    private Task? captureTask;
    private FrameRateStatus status = FrameRateStatus.Stopped;
    private string? errorDetail;
    private int retryCount;
    private int? lastExitCode;
    private long parsedFrames, targetFrames;
    private DateTimeOffset? lastFrameUtc, lastTargetFrameUtc;
    private string? failureKind;
    private bool disposed;

    public WindowsFrameRateSource(
        IProcessTargetProvider? targets = null,
        TimeProvider? timeProvider = null,
        string? executablePath = null,
        FrameCaptureAttempt? capture = null)
    {
        this.targets = targets ?? new WindowsProcessTargetProvider();
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.executablePath = executablePath;
        this.capture = capture ?? CaptureOnceAsync;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (captureTask is { IsCompleted: false }) return;
            lifetimeCancellation?.Dispose();
            lifetimeCancellation = new CancellationTokenSource();
            lock (sync)
            {
                retryCount = 0;
                lastExitCode = null;
                BeginAttemptUnsafe();
            }
            // Extraction and process startup do not block the WPF dispatcher.
            captureTask = Task.Run(() => RunCaptureAsync(lifetimeCancellation.Token), CancellationToken.None);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public void SetPinnedTarget(ProcessTarget? target)
    {
        lock (sync)
        {
            var previous = selection.CurrentTarget;
            selection.SetPinnedTarget(target);
            UpdateTargetUnsafe(previous);
        }
    }

    public FrameRateSnapshot GetSnapshot()
    {
        lock (sync)
        {
            var now = timeProvider.GetUtcNow();
            if (status is FrameRateStatus.Stopped or FrameRateStatus.Starting or FrameRateStatus.Unavailable)
            {
                return new(selection.CurrentTarget, null, now, status, errorDetail);
            }
            if (selection.PinnedTarget is { } pin && (pin.ProcessId <= 0 || selection.CurrentTarget is null))
            {
                return new(selection.PinnedTarget, null, now, FrameRateStatus.TargetExited, "固定的程序已退出，请重新选择。");
            }
            return accumulator.GetSnapshot(now);
        }
    }

    public FrameCaptureDiagnostics GetDiagnostics()
    {
        lock (sync)
        {
            return new(GetSnapshot().Status, retryCount, lastExitCode, parsedFrames, targetFrames,
                failureKind, lastFrameUtc, lastTargetFrameUtc);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            lifecycle.Release();
        }
        // Retain semaphore object: a queued StartAsync can safely acquire it and observe disposed.
    }

    private async Task StopCoreAsync()
    {
        lifetimeCancellation?.Cancel();
        if (captureTask is not null)
        {
            // Once cleanup starts it must finish even if the caller cancels its wait.
            await captureTask.ConfigureAwait(false);
            captureTask = null;
        }
        lifetimeCancellation?.Dispose();
        lifetimeCancellation = null;
        lock (sync)
        {
            status = FrameRateStatus.Stopped;
            errorDetail = null;
            accumulator.Reset();
        }
    }

    public static ProcessStartInfo CreateStartInfo(string executablePath, string sessionName)
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(executablePath),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
        {
            "--output_stdout", "--no_console_stats", "--v1_metrics", "--no_track_gpu", "--no_track_input",
            "--exclude", "dwm.exe", "--exclude", "RevoHelper.exe", "--session_name", sessionName
        })
        {
            info.ArgumentList.Add(argument);
        }
        return info;
    }

    private void BeginAttemptUnsafe()
    {
        status = FrameRateStatus.Starting;
        errorDetail = failureKind = null;
        parsedFrames = targetFrames = 0;
        lastFrameUtc = lastTargetFrameUtc = null;
        accumulator.Reset();
        RefreshTargetUnsafe();
    }

    private async Task RunCaptureAsync(CancellationToken cancellationToken)
    {
        try
        {
            // This is a continuous capture. Even exit code zero is unexpected unless we asked it to stop.
            // A quiet game or a missing target never ends an attempt and never consumes a retry.
            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exitCode = await capture(OnStarted, OnFrame, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (sync)
                {
                    lastExitCode = exitCode;
                    failureKind = "exit";
                    accumulator.Reset();
                    if (attempt == RetryDelays.Length)
                    {
                        status = FrameRateStatus.Unavailable;
                        errorDetail = "帧率采集意外退出，已重试两次。请关闭小窗后再开启。";
                        return;
                    }
                    status = FrameRateStatus.Starting;
                    errorDetail = "帧率采集意外退出，正在重试…";
                }
                await Task.Delay(RetryDelays[attempt], timeProvider, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (sync)
                {
                    retryCount++;
                    BeginAttemptUnsafe();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing the monitor or the app also cancels a pending retry.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            // Startup and verification errors are not unexpected exits. Never include paths or stderr in diagnostics.
            lock (sync)
            {
                failureKind = error switch
                {
                    FileNotFoundException or DirectoryNotFoundException or Win32Exception { NativeErrorCode: 2 or 3 } => "missing",
                    UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 or 740 } => "denied",
                    _ => status == FrameRateStatus.Starting ? "start" : "read"
                };
                errorDetail = status == FrameRateStatus.Starting
                    ? "帧率采集无法启动。请查看诊断报告。"
                    : "帧率采集通信异常。请关闭小窗后再开启。";
                status = FrameRateStatus.Unavailable;
            }
        }
    }

    private void OnStarted()
    {
        lock (sync) status = FrameRateStatus.WaitingForFrames;
    }

    private void OnFrame(PresentedFrame frame)
    {
        lock (sync)
        {
            var now = timeProvider.GetUtcNow();
            parsedFrames++;
            lastFrameUtc = now;
            if (frame.ProcessId != selection.CurrentTarget?.ProcessId) return;
            targetFrames++;
            lastTargetFrameUtc = now;
            accumulator.Add(frame, now);
        }
    }

    private async Task<int> CaptureOnceAsync(Action onStarted, Action<PresentedFrame> onFrame, CancellationToken cancellationToken)
    {
        var sessionName = $"RevoHelper.FPS.{Environment.ProcessId}.{Guid.NewGuid():N}";
        Process? process = null;
        Microsoft.Win32.SafeHandles.SafeFileHandle? job = null;
        Task? targetLoop = null;
        Task? outputReader = null;
        Task? errorReader = null;
        FileStream? executableLock = null;
        using var captureCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            executableLock = executablePath is null
                ? await PresentMonExecutable.OpenVerifiedAsync(PresentMonExecutable.DefaultCacheDirectory, cancellationToken).ConfigureAwait(false)
                : new FileStream(executablePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            cancellationToken.ThrowIfCancellationRequested();
            process = new Process { StartInfo = CreateStartInfo(executableLock.Name, sessionName) };
            if (!process.Start()) throw new InvalidOperationException("FPS 采集组件未能启动。");
            try { job = PresentMonProcessLifetime.AttachKillOnCloseJob(process); }
            catch (Win32Exception) when (process.HasExited) { return process.ExitCode; }
            onStarted();
            targetLoop = RefreshTargetsAsync(captureCancellation.Token);
            errorReader = DrainErrorsAsync(process.StandardError, captureCancellation.Token);
            outputReader = ReadFramesAsync(process.StandardOutput, onFrame, captureCancellation.Token);
            // A redirected Windows pipe may stay blocked in a read even after cancellation.
            // Stop the owned session in finally before waiting for the reader to finish.
            await outputReader.WaitAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            captureCancellation.Cancel();
            if (process is not null)
            {
                try
                {
                    // Stop our unique ETW session first, allowing upstream to exit normally.
                    PresentMonProcessLifetime.StopOwnedTraceSession(sessionName);
                    if (!process.HasExited)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { process.Kill(); }
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // The owned job closes below and kills any remaining owned child.
                }
            }
            job?.Dispose();
            process?.Dispose();
            executableLock?.Dispose();
            if (targetLoop is not null) await IgnoreCancellationAsync(targetLoop).ConfigureAwait(false);
            if (outputReader is not null) await IgnoreCancellationAsync(outputReader).ConfigureAwait(false);
            if (errorReader is not null) await IgnoreCancellationAsync(errorReader).ConfigureAwait(false);
        }
    }

    private async Task RefreshTargetsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500), timeProvider);
        do
        {
            lock (sync) RefreshTargetUnsafe();
        }
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private void RefreshTargetUnsafe()
    {
        var previous = selection.CurrentTarget;
        selection.Refresh(targets);
        UpdateTargetUnsafe(previous);
    }

    private void UpdateTargetUnsafe(ProcessTarget? previous)
    {
        var current = selection.CurrentTarget;
        if (current?.ProcessId != previous?.ProcessId || current?.StartedAtUtc != previous?.StartedAtUtc)
        {
            targetFrames = 0;
            lastTargetFrameUtc = null;
        }
        accumulator.SetTarget(current);
    }

    private static async Task ReadFramesAsync(StreamReader reader, Action<PresentedFrame> onFrame, CancellationToken cancellationToken)
    {
        var parser = new PresentMonCsvParser();
        while (!cancellationToken.IsCancellationRequested &&
               await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (parser.TryRead(line, out var frame)) onFrame(frame);
        }
    }

    private static async Task DrainErrorsAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        // A full stderr pipe stalls the child. Its contents can include private paths.
        var buffer = new char[1024];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) != 0) { }
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
}
