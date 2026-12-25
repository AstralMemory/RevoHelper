using System.Runtime.InteropServices;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.Hardware.Windows.Telemetry;

/// <summary>Physical memory and the power supply for the home page: two kernel32 calls and one powrprof call, no
/// WMI, no driver and no writes. Each part is read on its own, so one failing leaves the others.</summary>
public static class WindowsSystemStatusReader
{
    private const int SystemBatteryStateLevel = 5;

    /// <summary>The battery's own state is read only when the home page can show its rate: on battery, with a battery
    /// and not charging. An unknown flag (255) is no set of bits, so then it is read as well.</summary>
    public static SystemStatusSnapshot Read()
    {
        var power = ReadPower();
        var mayShowDischarge = power is { AcLineStatus: 0 } supply &&
            (supply.BatteryFlag == 255 || (supply.BatteryFlag & (8 | 128)) == 0);
        return new(ReadMemory(), power, mayShowDischarge ? ReadBatteryState() : null);
    }

    /// <summary>Physical memory alone, for the performance monitor: one kernel32 call.</summary>
    public static MemoryReading? ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? new MemoryReading(status.TotalPhys, status.AvailPhys) : null;
    }

    private static PowerReading? ReadPower() =>
        GetSystemPowerStatus(out var status)
            ? new PowerReading(status.ACLineStatus, status.BatteryFlag, status.BatteryLifePercent)
            : null;

    // The rate is declared DWORD but holds signed milliwatts; it is passed on as Windows gave it.
    private static BatteryStateReading? ReadBatteryState() =>
        CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out var state,
            (uint)Marshal.SizeOf<SystemBatteryState>()) == 0
            ? new BatteryStateReading(state.AcOnLine != 0, state.BatteryPresent != 0, state.Charging != 0,
                state.Discharging != 0, unchecked((int)state.Rate))
            : null;

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferLength,
        out SystemBatteryState outputBuffer, uint outputBufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    // SYSTEM_BATTERY_STATE: four BOOLEANs, three spare bytes and a tag, then six DWORDs (32 bytes).
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemBatteryState
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare1;
        public byte Spare2;
        public byte Spare3;
        public byte Tag;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public uint Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }
}
