using System.Runtime.InteropServices;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Hardware.Windows.ProcessCores;

/// <summary>The time each logical processor has spent idle, as Windows counts it. One call takes some microseconds.</summary>
public sealed unsafe class WindowsCoreTimesSource : ICoreTimesSource
{
    private const int ProcessorPerformanceInformation = 8;

    // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION; the kernel time includes the idle time.
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        public long Idle;
        public long Kernel;
        public long User;
        public long Deferred;
        public long Interrupt;
        public uint Interrupts;
    }

    public IReadOnlyList<CoreTimes> Read()
    {
        var entries = stackalloc Entry[CoreSet.MaximumProcessors];
        if (NtQuerySystemInformation(ProcessorPerformanceInformation, entries,
                (uint)(sizeof(Entry) * CoreSet.MaximumProcessors), out var length) < 0) return [];
        var times = new CoreTimes[length / (uint)sizeof(Entry)];
        for (var index = 0; index < times.Length; index++)
            times[index] = new(entries[index].Idle, entries[index].Kernel + entries[index].User);
        return times;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int kind, void* buffer, uint length, out uint needed);
}
