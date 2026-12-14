using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace RevoHelper.App.Lifecycle;

/// <summary>
/// Now and then one line with the memory this process holds, so Task Manager's figure can be split up on the
/// machine itself. Windows does not let another, unelevated process read these from RevoHelper, so each process
/// reports its own counters; nothing is changed. Each process writes a small file of its own
/// (memory-main.log, memory-charge-worker.log beside runtime.log): no lock or file is shared with the lifecycle
/// log, which the charge-limit worker needs at shutdown.
/// </summary>
public static class MemoryDiagnostics
{
    private const long MaximumFileBytes = 64 * 1024;

    /// <summary>2 and 15 minutes after start, then hourly.</summary>
    public static IEnumerable<TimeSpan> Waits()
    {
        yield return TimeSpan.FromMinutes(2);
        yield return TimeSpan.FromMinutes(13);
        while (true) yield return TimeSpan.FromHours(1);
    }

    /// <param name="role">Which process this is, and the name of its file: main or charge-worker.</param>
    /// <param name="context">More to say at the time, such as whether the window is shown.</param>
    public static async Task LogAsync(string role, Func<string>? context, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var wait in Waits())
            {
                await Task.Delay(wait, cancellationToken);
                var extra = context?.Invoke();
                Append(role, $"pid={Environment.ProcessId}{(string.IsNullOrEmpty(extra) ? "" : " " + extra)} {Describe()}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Diagnostics must never affect the program. */ }
    }

    /// <summary>
    /// private-ws: Task Manager's "Memory"; commit: private bytes; ws: the whole working set. gc-heap and
    /// gc-committed are as of the latest collection (? before the first). gen0-before is how large the youngest
    /// generation had grown when the latest young collection began: a hint at its budget, not the budget itself.
    /// allocated counts everything allocated since start; gcs counts collections by generation.
    /// </summary>
    public static string Describe()
    {
        var all = GC.GetGCMemoryInfo();
        var young = GC.GetGCMemoryInfo(GCKind.Ephemeral);
        long? youngBefore = young.Index > 0 && young.GenerationInfo.Length > 0 ? young.GenerationInfo[0].SizeBeforeBytes : null;
        var collected = all.Index > 0;
        var counters = ReadCounters();
        return string.Join(" ",
            $"private-ws={MiB(counters?.PrivateWorkingSet)}",
            $"commit={MiB(counters?.PrivateCommit)}",
            $"ws={MiB(counters?.WorkingSet)}",
            $"gc-heap={MiB(collected ? all.HeapSizeBytes : null)}",
            $"gc-committed={MiB(collected ? all.TotalCommittedBytes : null)}",
            $"gen0-before={MiB(youngBefore)}",
            $"allocated={MiB(GC.GetTotalAllocatedBytes())}",
            $"gcs={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
    }

    private static void Append(string role, string text)
    {
        try
        {
            var directory = RuntimeDiagnosticLog.DirectoryPath;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"memory-{role}.log");
            if (File.Exists(path) && new FileInfo(path).Length > MaximumFileBytes)
                File.Move(path, path + ".previous", overwrite: true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
        }
        catch (Exception) { /* Diagnostics must never affect the program. */ }
    }

    private static string MiB(long? bytes) =>
        bytes is { } value ? (value / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) : "?";

    private static (long WorkingSet, long PrivateCommit, long? PrivateWorkingSet)? ReadCounters()
    {
        // PROCESS_MEMORY_COUNTERS_EX2 is 96 bytes on x64 and adds the private working set to EX (80 bytes). Where
        // Windows does not take EX2, EX still gives the working set and commit; the private working set stays ?.
        var counters = new ProcessMemoryCountersEx2 { Size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>() };
        var withPrivateWorkingSet = GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size);
        if (!withPrivateWorkingSet)
        {
            counters = new ProcessMemoryCountersEx2 { Size = ExSize };
            if (!GetProcessMemoryInfo(GetCurrentProcess(), ref counters, ExSize)) return null;
        }
        return ((long)counters.WorkingSetSize, (long)counters.PrivateUsage,
            withPrivateWorkingSet && counters.PrivateWorkingSetSize != 0 ? (long)counters.PrivateWorkingSetSize : null);
    }

    private static readonly uint ExSize = (uint)Marshal.OffsetOf<ProcessMemoryCountersEx2>(
        nameof(ProcessMemoryCountersEx2.PrivateWorkingSetSize));

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCountersEx2 counters, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
