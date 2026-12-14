using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RevoHelper.Hardware.Windows.Discovery;

/// <summary>Physical cores and the number of physical cores behind each L3 cache, as Windows reports them.</summary>
public sealed record ProcessorTopologySnapshot(int PhysicalCores, IReadOnlyList<int> CoresPerL3);

/// <summary>
/// Reads processor topology with GetLogicalProcessorInformationEx. Read-only Win32 call; no driver involved.
/// The thread count is never halved to guess physical cores.
/// </summary>
public static class WindowsProcessorTopologyReader
{
    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;
    private const int RelationAll = 0xFFFF;
    private const int ErrorInsufficientBuffer = 122;

    public static ProcessorTopologySnapshot? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            uint length = 0;
            if (GetLogicalProcessorInformationEx(RelationAll, IntPtr.Zero, ref length) ||
                Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || length == 0)
                return null;

            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationAll, buffer, ref length)) return null;
                var bytes = new byte[length];
                Marshal.Copy(buffer, bytes, 0, (int)length);
                return Parse(bytes);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Parses SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX records (x64 layout).</summary>
    public static ProcessorTopologySnapshot? Parse(ReadOnlySpan<byte> buffer)
    {
        var cores = new List<List<(ushort Group, ulong Mask)>>();
        var l3Caches = new List<List<(ushort Group, ulong Mask)>>();
        var offset = 0;
        while (offset + 8 <= buffer.Length)
        {
            var relationship = BinaryPrimitives.ReadInt32LittleEndian(buffer[offset..]);
            var size = BinaryPrimitives.ReadInt32LittleEndian(buffer[(offset + 4)..]);
            if (size < 8 || offset + size > buffer.Length) return null;
            var record = buffer.Slice(offset + 8, size - 8);

            if (relationship == RelationProcessorCore)
            {
                // PROCESSOR_RELATIONSHIP: Flags, EfficiencyClass, Reserved[20], GroupCount (22), GroupMask[] (24).
                if (record.Length < 24) return null;
                var groupCount = BinaryPrimitives.ReadUInt16LittleEndian(record[22..]);
                var masks = ReadGroupMasks(record, 24, groupCount);
                if (masks is null) return null;
                cores.Add(masks);
            }
            else if (relationship == RelationCache)
            {
                // CACHE_RELATIONSHIP: Level (0), …, Reserved[18], GroupCount (30), GroupMask[] (32).
                if (record.Length < 32) return null;
                if (record[0] == 3)
                {
                    var groupCount = BinaryPrimitives.ReadUInt16LittleEndian(record[30..]);
                    var masks = ReadGroupMasks(record, 32, groupCount == 0 ? (ushort)1 : groupCount);
                    if (masks is null) return null;
                    l3Caches.Add(masks);
                }
            }
            offset += size;
        }

        if (cores.Count == 0) return null;
        var coresPerL3 = l3Caches
            .Select(cache => cores.Count(core => core.Any(c => cache.Any(l => l.Group == c.Group && (l.Mask & c.Mask) != 0))))
            .ToList();
        return new ProcessorTopologySnapshot(cores.Count, coresPerL3);
    }

    private static List<(ushort Group, ulong Mask)>? ReadGroupMasks(ReadOnlySpan<byte> record, int start, ushort count)
    {
        // GROUP_AFFINITY: Mask (8), Group (2), Reserved[3] (6) = 16 bytes.
        if (count == 0 || start + (count * 16) > record.Length) return null;
        var masks = new List<(ushort, ulong)>(count);
        for (var index = 0; index < count; index++)
        {
            var entry = record.Slice(start + (index * 16), 16);
            masks.Add((BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]), BinaryPrimitives.ReadUInt64LittleEndian(entry)));
        }
        return masks;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);
}
