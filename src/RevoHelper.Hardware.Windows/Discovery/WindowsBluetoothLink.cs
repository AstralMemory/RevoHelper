using System.Runtime.InteropServices;

namespace RevoHelper.Hardware.Windows.Discovery;

// Query only the existing Windows association endpoint. No discovery, pairing or GATT session.
internal sealed class WindowsBluetoothLink
{
    private readonly object gate = new();
    private Task<bool?>? pending;

    public async Task<bool?> ReadAsync(string id, CancellationToken token)
    {
        if (!RevoHelper.Core.Control.LiquidCoolingDeviceId.IsBluetoothEndpoint(id)) return null;
        Task<bool?> read;
        lock (gate)
        {
            if (pending is { IsCompleted: false }) return null;
            read = pending = Task.Run(() => Read(id));
        }
        try { return await read.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
    }

    private static bool? Read(string id)
    {
        var key = new Key { Format = new Guid("A35996AB-11CF-4935-8B61-A6761081ECDF"), Id = 7 };
        try
        {
            if (DevGetObjectProperties(5, id, 0, 1, in key, out uint count, out var properties) < 0) return null;
            try
            {
                if (count != 1 || properties == IntPtr.Zero) return null;
                var value = Marshal.PtrToStructure<Property>(properties);
                return value.Key.Format == key.Format && value.Key.Id == key.Id && value.Type == 0x11 &&
                    value.Size == 1 && value.Data != IntPtr.Zero ? Marshal.ReadByte(value.Data) != 0 : null;
            }
            finally { DevFreeObjectProperties(count, properties); }
        }
        catch (EntryPointNotFoundException) { return null; }
        catch (DllNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Key { public Guid Format; public uint Id, Store; public IntPtr Locale; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Property { public Key Key; public uint Type, Size; public IntPtr Data; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DevGetObjectProperties(int kind, string id, uint flags, uint requested,
        in Key key, out uint count, out IntPtr result);

    [DllImport("cfgmgr32.dll")]
    private static extern void DevFreeObjectProperties(uint count, IntPtr result);
}
