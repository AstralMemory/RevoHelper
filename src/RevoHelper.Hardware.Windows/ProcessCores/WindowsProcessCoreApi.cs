using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Hardware.Windows.ProcessCores;

/// <summary>
/// Reads and sets which logical processors a process may use (its affinity). On the tested 24-core machine the softer
/// ways Windows offers, CPU sets and efficiency mode, left most threads on other cores; this one kept all of them.
/// </summary>
public sealed unsafe class WindowsProcessCoreApi : IProcessCoreApi
{
    private const uint QueryLimitedInformation = 0x1000, SetInformation = 0x0200;
    private const int InvalidParameter = 87;
    private const uint StillActive = 259;

    private readonly int ownId = Environment.ProcessId;
    private readonly long ownStart;
    private readonly int ownSession;
    private readonly string ownProgram = Path.GetFileName(Environment.ProcessPath) ?? "";
    private readonly string windowsFolder =
        Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + Path.DirectorySeparatorChar;
    private Dictionary<ProcessInstance, ProcessEntry> entries = [];

    public WindowsProcessCoreApi()
    {
        AllCores = GetActiveProcessorGroupCount() == 1 && GetProcessAffinityMask(GetCurrentProcess(), out _, out var system) ? system : 0;
        if (!ProcessIdToSessionId(ownId, out ownSession)) ownSession = -1;
        using var own = Process.GetCurrentProcess();
        ownStart = own.StartTime.ToFileTimeUtc();
    }

    public ulong AllCores { get; }

    public IReadOnlyList<ProcessEntry> List()
    {
        var known = entries;
        var seen = new Dictionary<ProcessInstance, ProcessEntry>(known.Count);
        foreach (var process in WindowsProcessTable.Read(ownSession, known))
        {
            // Also not what RevoHelper runs itself, such as the frame rate reader. An older program is not: its parent
            // had the same process number before.
            if (process.Instance.Id == ownId || (process.ParentId == ownId && process.Instance.StartedAt > ownStart) ||
                process.Program.Equals(ownProgram, StringComparison.OrdinalIgnoreCase)) continue;
            seen[process.Instance] = process.Path is null ? WithPath(process) : process;
        }
        entries = seen;
        return [.. seen.Values];
    }

    private ProcessEntry WithPath(ProcessEntry process)
    {
        using var handle = Open(process.Instance, QueryLimitedInformation, out _);
        return handle is not null && PathOf(handle) is { } path ? process with { Path = path, IsPartOfWindows = IsInWindows(path) } : process;
    }

    private bool IsInWindows(string path) => path.StartsWith(windowsFolder, StringComparison.OrdinalIgnoreCase);

    private static string? PathOf(SafeProcessHandle handle)
    {
        var name = stackalloc char[1024];
        var length = 1024;
        return QueryFullProcessImageName(handle, 0, name, ref length) ? new string(name, 0, length) : null;
    }

    public CoreChange Read(ProcessInstance process)
    {
        using var handle = Open(process, QueryLimitedInformation, out var access);
        if (handle is null) return new(access);
        return GetProcessAffinityMask(handle, out var cores, out _) ? new(CoreAccess.Done, cores, cores) : new(AccessAfterFailure(handle));
    }

    public CoreChange Set(ProcessInstance process, ulong cores, ulong? onlyFrom = null)
    {
        ulong before;
        bool NothingToWrite() => before == cores || (onlyFrom is { } expected && before != expected);
        // Reading needs fewer rights than writing, so a protected process that already has its cores is no failure. And of
        // Windows' own programs none is opened for a change: protection software watches even that.
        using (var reading = Open(process, QueryLimitedInformation, out var readAccess))
        {
            if (reading is null) return new(readAccess);
            if (!GetProcessAffinityMask(reading, out before, out _)) return new(AccessAfterFailure(reading));
            if (NothingToWrite()) return new(CoreAccess.Done, before, before);
            if (PathOf(reading) is not { } path || IsInWindows(path)) return new(AccessAfterFailure(reading), before, before);
        }
        using var handle = Open(process, QueryLimitedInformation | SetInformation, out var access);
        if (handle is null) return new(access, before, before);
        // Read again right before writing: another program may have changed it in the meantime.
        if (!GetProcessAffinityMask(handle, out before, out _)) return new(AccessAfterFailure(handle));
        if (NothingToWrite()) return new(CoreAccess.Done, before, before);
        if (!SetProcessAffinityMask(handle, cores)) return new(AccessAfterFailure(handle), before, before);
        // It is written. Without the answer read back it does not count as placed.
        return GetProcessAffinityMask(handle, out var after, out _) ? new(CoreAccess.Done, before, after)
            : Runs(handle) ? new(CoreAccess.Done, before, 0) : new(CoreAccess.Gone);
    }

    /// <summary>The process itself while it runs, not another one that has got its number since.</summary>
    private static SafeProcessHandle? Open(ProcessInstance process, uint rights, out CoreAccess access)
    {
        var handle = OpenProcess(rights, false, process.Id);
        if (handle.IsInvalid)
        {
            access = Marshal.GetLastPInvokeError() == InvalidParameter ? CoreAccess.Gone : CoreAccess.Refused;
            handle.Dispose();
            return null;
        }
        // An ended process can still be opened for as long as someone else holds on to it.
        if (GetProcessTimes(handle, out var started, out _, out _, out _) && started == process.StartedAt && Runs(handle))
        {
            access = CoreAccess.Done;
            return handle;
        }
        access = CoreAccess.Gone;
        handle.Dispose();
        return null;
    }

    private static CoreAccess AccessAfterFailure(SafeProcessHandle handle) => Runs(handle) ? CoreAccess.Refused : CoreAccess.Gone;

    private static bool Runs(SafeProcessHandle handle) => !GetExitCodeProcess(handle, out var code) || code == StillActive;

    [DllImport("kernel32.dll")] private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(int processId, out int sessionId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, char* name, ref int length);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long started, out long ended, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(IntPtr process, out ulong cores, out ulong system);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(SafeProcessHandle process, out ulong cores, out ulong system);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessAffinityMask(SafeProcessHandle process, ulong cores);
}
