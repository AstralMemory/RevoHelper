using System.Runtime.InteropServices;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Hardware.Windows.ProcessCores;

/// <summary>
/// Windows' own list of processes, in one call. System.Diagnostics.Process reads the same list but makes an object for
/// each of some thousands of threads, too much for something repeated every few seconds.
/// </summary>
public static unsafe class WindowsProcessTable
{
    private const int ProcessInformation = 5;
    private const int LengthMismatch = unchecked((int)0xC0000004);
    private const uint LargestTable = 64 * 1024 * 1024;
    private static uint lastLength = 1024 * 1024;

    // SYSTEM_PROCESS_INFORMATION on 64-bit Windows, the only one RevoHelper runs on. The threads follow each entry.
    [StructLayout(LayoutKind.Explicit)]
    private struct Entry
    {
        [FieldOffset(0x00)] public uint NextEntry;
        [FieldOffset(0x20)] public long StartedAt;
        [FieldOffset(0x28)] public long UserTime;
        [FieldOffset(0x30)] public long KernelTime;
        [FieldOffset(0x38)] public ushort NameBytes;
        [FieldOffset(0x40)] public char* Name;
        [FieldOffset(0x50)] public nint Id;
        [FieldOffset(0x58)] public nint ParentId;
        [FieldOffset(0x64)] public int Session;
    }

    /// <param name="known">What was read before. Its names are used again instead of making the same text anew.</param>
    public static List<ProcessEntry> Read(int session, IReadOnlyDictionary<ProcessInstance, ProcessEntry> known)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var length = Volatile.Read(ref lastLength);
            var buffer = (byte*)NativeMemory.Alloc(length);
            try
            {
                var status = NtQuerySystemInformation(ProcessInformation, buffer, length, out var needed);
                if (status == LengthMismatch)
                {
                    // Processes may start before the next call, so there is room for some more.
                    Volatile.Write(ref lastLength, Math.Min(LargestTable, Math.Max(needed, length) + length / 4));
                    continue;
                }
                return status < 0 ? [] : Parse(buffer, Math.Min(needed, length), session, known);
            }
            finally { NativeMemory.Free(buffer); }
        }
        return [];
    }

    private static List<ProcessEntry> Parse(byte* table, uint length, int session, IReadOnlyDictionary<ProcessInstance, ProcessEntry> known)
    {
        var processes = new List<ProcessEntry>(256);
        for (uint offset = 0; offset + (uint)sizeof(Entry) <= length;)
        {
            var entry = (Entry*)(table + offset);
            // 0 is the idle time and 4 is Windows itself; neither is a program.
            if (entry->Session == session && entry->Id > 4 && entry->Name is not null && entry->NameBytes > 0)
            {
                var instance = new ProcessInstance((int)entry->Id, entry->StartedAt);
                var time = entry->UserTime + entry->KernelTime;
                processes.Add(known.TryGetValue(instance, out var same) ? same with { ProcessorTime = time }
                    : new(instance, (int)entry->ParentId, new string(entry->Name, 0, entry->NameBytes / 2), time));
            }
            if (entry->NextEntry == 0) break;
            offset += entry->NextEntry;
        }
        return processes;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int kind, byte* buffer, uint length, out uint needed);
}
