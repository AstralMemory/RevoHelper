using RevoHelper.Core.Monitoring;
using RevoHelper.Hardware.Windows.Monitoring;

namespace RevoHelper.Hardware.Windows.Tests.Monitoring;

public sealed class WindowsFrameRateSourceTests
{
    [Fact]
    public void StartInfo_CapturesReadOnlyWithPrivateSession_WithoutInstallingOrInjecting()
    {
        var info = WindowsFrameRateSource.CreateStartInfo("C:\\RevoHelper\\PresentMon.exe", "RevoHelper.FPS.test");

        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.Contains("--output_stdout", info.ArgumentList);
        Assert.Contains("--v1_metrics", info.ArgumentList);
        Assert.Contains("--no_track_gpu", info.ArgumentList);
        Assert.Contains("--no_track_input", info.ArgumentList);
        Assert.Contains("RevoHelper.FPS.test", info.ArgumentList);
        Assert.DoesNotContain("--no_track_display", info.ArgumentList);
        Assert.DoesNotContain("--stop_existing_session", info.ArgumentList);
        Assert.DoesNotContain("--terminate_existing_session", info.ArgumentList);
        Assert.DoesNotContain("--restart_as_admin", info.ArgumentList);
        Assert.DoesNotContain("--output_file", info.ArgumentList);
    }

    [Fact]
    public async Task ConstructingOrStoppingSource_DoesNotStartCollector()
    {
        await using var source = new WindowsFrameRateSource(new FakeTargets());
        Assert.Equal(FrameRateStatus.Stopped, source.GetSnapshot().Status);
        Assert.Null(source.GetSnapshot().FramesPerSecond);

        await source.StopAsync();

        Assert.Equal(FrameRateStatus.Stopped, source.GetSnapshot().Status);
    }

    [Fact]
    public async Task EmbeddedCollector_IsPresentInHardwareAssembly()
    {
        await using var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(PresentMonExecutable.ResourceName);
        Assert.NotNull(resource);
        Assert.True(resource.Length > 100000);
        var prefix = new byte[2];
        Assert.Equal(2, await resource.ReadAsync(prefix));
        Assert.Equal(new byte[] { (byte)'M', (byte)'Z' }, prefix);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("longer")]
    [InlineData("intact")]
    public async Task Collector_IsTheBundledOneAndStaysSoWhileItIsHeld(string found)
    {
        var folder = Path.Combine(Path.GetTempPath(), "RevoHelper.tests." + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(folder, "cache");
        var collector = Path.Combine(cache, PresentMonExecutable.FileName);
        var other = Path.Combine(folder, "other.exe");
        try
        {
            using var bundled = new MemoryStream();
            await using (var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(PresentMonExecutable.ResourceName)!)
                await resource.CopyToAsync(bundled);
            var expected = bundled.ToArray();
            Directory.CreateDirectory(cache);
            await File.WriteAllBytesAsync(other, [1, 2, 3]);
            if (found != "missing")
                await File.WriteAllBytesAsync(collector, found switch
                {
                    "changed" => [.. expected[..^1], (byte)(expected[^1] ^ 1)],
                    "longer" => [.. expected, 0],
                    _ => expected
                });

            await using (var held = await PresentMonExecutable.OpenVerifiedAsync(cache))
            {
                Assert.Equal(collector, held.Name);
                Assert.Equal(expected, await File.ReadAllBytesAsync(collector));
                // From the comparison to the end of the capture nobody can put another program in its place.
                Assert.ThrowsAny<IOException>(() => File.WriteAllBytes(collector, [1]));
                Assert.NotNull(Record.Exception(() => File.Move(other, collector, overwrite: true)));
                Assert.NotNull(Record.Exception(() => File.Move(collector, collector + ".moved")));
                Assert.NotNull(Record.Exception(() => Directory.Move(cache, cache + ".moved")));
                Assert.Equal(expected, await File.ReadAllBytesAsync(collector));
            }
            Assert.Equal([collector], Directory.GetFiles(cache));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task EvenACleanExitOfContinuousCaptureGetsOnlyTwoRetries()
    {
        var clock = new RetryClock();
        var attempts = 0;
        await using var source = new WindowsFrameRateSource(new FakeTargets(), clock, capture: (ready, _, _) =>
        {
            ready();
            return Task.FromResult(++attempts == 1 ? 0 : -attempts);
        });

        await source.StartAsync();
        await WaitUntilUnavailableAsync(source);

        Assert.Equal(3, attempts);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)], clock.Delays);
        Assert.Equal(new FrameCaptureDiagnostics(FrameRateStatus.Unavailable, 2, -3, 0, 0, "exit"), source.GetDiagnostics());
        Assert.Contains("已重试两次", source.GetSnapshot().Detail);
        Assert.Null(source.GetSnapshot().FramesPerSecond);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopOrDisposeDuringBackoffCancelsTheRetry(bool dispose)
    {
        var clock = new RetryClock(hold: true);
        var attempts = 0;
        await using var source = new WindowsFrameRateSource(new FakeTargets(), clock, capture: (ready, _, _) =>
        {
            ready();
            attempts++;
            return Task.FromResult(11);
        });

        await source.StartAsync();
        await clock.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(FrameRateStatus.Starting, source.GetSnapshot().Status);
        Assert.Contains("正在重试", source.GetSnapshot().Detail);
        await source.StartAsync(); // Already running. A second call cannot bypass the wait.
        if (dispose) await source.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        else await source.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, attempts);
        Assert.Equal(0, source.GetDiagnostics().RetryCount);
        Assert.Equal(FrameRateStatus.Stopped, source.GetSnapshot().Status);
    }

    [Fact]
    public async Task RestartKeepsThePinnedTargetButNeverItsOldFrames()
    {
        var attempts = 0;
        var resumed = new TaskCompletionSource<Action<PresentedFrame>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ProcessTarget(113, DateTimeOffset.UnixEpoch, "private", "secret");
        await using var source = new WindowsFrameRateSource(new FakeTargets(), new RetryClock(), capture: async (ready, add, ct) =>
        {
            ready();
            if (++attempts == 1)
            {
                add(new(first.ProcessId, 1, 50, 10));
                add(new(first.ProcessId, 1, 51, 10));
                return 7;
            }
            resumed.SetResult(add);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        });
        source.SetPinnedTarget(first);
        await source.StartAsync();
        var add = await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new FrameCaptureDiagnostics(FrameRateStatus.WaitingForFrames, 1, 7, 0, 0), source.GetDiagnostics());
        Assert.Equal(first, source.GetSnapshot().Target);
        Assert.Null(source.GetSnapshot().FramesPerSecond);
        add(new(first.ProcessId + 1, 1, 10, 20));
        Assert.NotNull(source.GetDiagnostics().LastFrameUtc);
        Assert.Null(source.GetDiagnostics().LastTargetFrameUtc);
        add(new(first.ProcessId, 1, 11, 20));
        add(new(first.ProcessId, 1, 12, 20));
        source.SetPinnedTarget(first with { DisplayName = "different title" });
        var current = source.GetDiagnostics();
        Assert.Equal(3, current.ParsedFrames);
        Assert.Equal(2, current.TargetFrames);
        Assert.NotNull(current.LastTargetFrameUtc);
        Assert.Equal(FrameRateStatus.Available, current.Status);
        Assert.Equal(50d, source.GetSnapshot().FramesPerSecond);
        Assert.DoesNotContain("private", current.ToString());

        source.SetPinnedTarget(first with { StartedAtUtc = first.StartedAtUtc.AddMinutes(1) });
        Assert.Equal(current with { Status = FrameRateStatus.WaitingForFrames, TargetFrames = 0, LastTargetFrameUtc = null },
            source.GetDiagnostics());
        Assert.Null(source.GetSnapshot().FramesPerSecond);

        await source.StopAsync();
        Assert.Equal(2, attempts);
        Assert.Equal(1, source.GetDiagnostics().RetryCount);
    }

    [Fact]
    public async Task NoTargetAndNoFramesDoNotTriggerRecoveryAndExplicitRestartHasAFreshBudget()
    {
        var attempts = 0;
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reopened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var source = new WindowsFrameRateSource(new FakeTargets(), new RetryClock(), capture: async (ready, _, ct) =>
        {
            ready();
            if (++attempts == 1) return 10;
            (attempts == 2 ? resumed : reopened).SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        });

        await source.StartAsync();
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new FrameCaptureDiagnostics(FrameRateStatus.NoTarget, 1, 10, 0, 0), source.GetDiagnostics());
        await source.StopAsync();
        await source.StartAsync();
        await reopened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new FrameCaptureDiagnostics(FrameRateStatus.NoTarget, 0, null, 0, 0), source.GetDiagnostics());
        await source.StopAsync();
        Assert.Equal(3, attempts);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("denied")]
    [InlineData("start")]
    [InlineData("read")]
    public async Task StartupAndStreamFailuresDoNotRetryOrExposePaths(string kind)
    {
        var clock = new RetryClock();
        const string path = @"C:\Users\Private\component.exe";
        await using var source = new WindowsFrameRateSource(new FakeTargets(), clock, capture: (ready, _, _) =>
        {
            if (kind == "read") ready();
            throw kind switch
            {
                "missing" => (Exception)new FileNotFoundException(path),
                "denied" => new UnauthorizedAccessException(path),
                _ => new IOException(path)
            };
        });

        await source.StartAsync();
        await WaitUntilUnavailableAsync(source);

        Assert.Equal(new FrameCaptureDiagnostics(FrameRateStatus.Unavailable, 0, null, 0, 0, kind), source.GetDiagnostics());
        Assert.Empty(clock.Delays);
        Assert.DoesNotContain("Private", source.GetSnapshot().Detail);
    }

    private static async Task WaitUntilUnavailableAsync(WindowsFrameRateSource source)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (source.GetSnapshot().Status != FrameRateStatus.Unavailable)
            await Task.Delay(5, timeout.Token);
    }

    // Record the requested delay, then elapse it immediately or hold it until the caller cancels.
    private sealed class RetryClock(bool hold = false) : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = [];
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            Waiting.TrySetResult();
            return System.CreateTimer(callback, state, hold ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, period);
        }
    }

    private sealed class FakeTargets : IProcessTargetProvider
    {
        public ProcessTarget? GetForegroundTarget() => null;
        public bool IsAlive(ProcessTarget target) => true;
        public IReadOnlyList<ProcessTarget> GetWindowTargets() => [];
    }
}
