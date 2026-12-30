using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RevoHelper.App.Settings;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App.Monitoring;

public interface IManualFrameTargetResolver
{
    ProcessTarget? FindRunning(string executablePath);
    string? GetWindowExecutablePath(ProcessTarget target) => null;
}

public sealed record ManualExecutableProcess(int ProcessId, DateTimeOffset StartedAtUtc, string ExecutablePath);

public interface IManualExecutableProcessProbe
{
    IReadOnlyList<ManualExecutableProcess> FindByExecutableName(string processName);
    ManualExecutableProcess? ReadInstance(int processId, DateTimeOffset? expectedStart) => null;
}

/// <summary>Looks up the chosen process or a saved image path. Window titles are never used as identities.</summary>
public sealed class WindowsManualFrameTargetResolver : IManualFrameTargetResolver
{
    private readonly IManualExecutableProcessProbe probe;

    public WindowsManualFrameTargetResolver(IManualExecutableProcessProbe? probe = null)
    {
        this.probe = probe ?? new WindowsExecutableProcessProbe();
    }

    public string? GetWindowExecutablePath(ProcessTarget target)
    {
        if (target.ProcessId <= 0 || target.StartedAtUtc == default) return null;
        var candidate = probe.ReadInstance(target.ProcessId, target.StartedAtUtc);
        if (candidate is null || candidate.ProcessId != target.ProcessId || candidate.StartedAtUtc != target.StartedAtUtc)
            return null;
        return MonitorProgramStore.NormalizeExecutablePath(candidate.ExecutablePath);
    }

    public ProcessTarget? FindRunning(string executablePath)
    {
        var requestedPath = MonitorProgramStore.NormalizeExecutablePath(executablePath);
        if (requestedPath is null) return null;
        // Windows drops .exe from ProcessName, but keeps e.g. the .game in ra3_demo.game.
        var name = requestedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(requestedPath) : Path.GetFileName(requestedPath);
        ManualExecutableProcess? newest = null;
        foreach (var candidate in probe.FindByExecutableName(name))
        {
            if (candidate.ProcessId <= 0 || candidate.StartedAtUtc == default ||
                MonitorProgramStore.NormalizeExecutablePath(candidate.ExecutablePath) is not { } candidatePath ||
                !string.Equals(candidatePath, requestedPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (newest is null || candidate.StartedAtUtc > newest.StartedAtUtc ||
                (candidate.StartedAtUtc == newest.StartedAtUtc && candidate.ProcessId > newest.ProcessId)) newest = candidate;
        }
        return newest is null ? null : new ProcessTarget(newest.ProcessId, newest.StartedAtUtc.ToUniversalTime(), name, Path.GetFileName(requestedPath));
    }

    private sealed class WindowsExecutableProcessProbe : IManualExecutableProcessProbe
    {
        public IReadOnlyList<ManualExecutableProcess> FindByExecutableName(string processName)
        {
            var processes = Process.GetProcessesByName(processName);
            var result = new List<ManualExecutableProcess>(processes.Length);
            foreach (var process in processes)
            {
                using (process)
                {
                    if (ReadInstance(process.Id, null) is { } instance) result.Add(instance);
                }
            }
            return result;
        }

        private const uint QueryLimitedInformation = 0x1000, StillActive = 259;
        private const int InsufficientBuffer = 122;

        public ManualExecutableProcess? ReadInstance(int processId, DateTimeOffset? expectedStart)
        {
            // One query-only handle for creation time, image and liveness, even if the PID is recycled.
            using var handle = OpenProcess(QueryLimitedInformation, false, processId);
            if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out _, out _, out _)) return null;
            var started = new DateTimeOffset(DateTime.FromFileTimeUtc(created));
            if (expectedStart.HasValue && expectedStart != started) return null;

            var buffer = new char[512];
            var length = buffer.Length;
            if (!QueryFullProcessImageName(handle, 0, buffer, ref length))
            {
                if (Marshal.GetLastPInvokeError() != InsufficientBuffer) return null;
                buffer = new char[32768];
                length = buffer.Length;
                if (!QueryFullProcessImageName(handle, 0, buffer, ref length)) return null;
            }
            if (!GetExitCodeProcess(handle, out var status) || status != StillActive) return null;
            return new(processId, started, new string(buffer, 0, length));
        }

        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long ended, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, [Out] char[] name, ref int size);
        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);
    }
}
