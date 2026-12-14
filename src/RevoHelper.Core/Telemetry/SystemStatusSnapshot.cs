namespace RevoHelper.Core.Telemetry;

/// <summary>Physical memory as Windows reports it, in bytes.</summary>
public readonly record struct MemoryReading(ulong TotalBytes, ulong AvailableBytes);

/// <summary>The power-supply fields the home page shows, exactly as Windows reports them. In each, 255 means
/// Windows does not know.</summary>
public readonly record struct PowerReading(byte AcLineStatus, byte BatteryFlag, byte BatteryLifePercent);

/// <summary>The battery's own state from CallNtPowerInformation(SystemBatteryState), as Windows reports it. Windows
/// declares the rate unsigned, but it is signed milliwatts: negative while discharging, int.MinValue when unknown.</summary>
public readonly record struct BatteryStateReading(bool AcOnLine, bool BatteryPresent, bool Charging, bool Discharging,
    int RateMilliwatts);

/// <summary>One reading of memory and the power supply. A part is null when its call failed, so any can
/// fail without the others.</summary>
public sealed record SystemStatusSnapshot(MemoryReading? Memory, PowerReading? Power, BatteryStateReading? BatteryState = null)
{
    public static SystemStatusSnapshot Unavailable { get; } = new(null, null);
}
