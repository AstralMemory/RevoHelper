using System.Globalization;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Presentation;

/// <summary>Home-page text for memory and the battery. A value that was not read shows a dash and no bar, never
/// an empty bar that would read as 0%.</summary>
public static class HomeSystemStatus
{
    public const string Unknown = "—";
    public const string NoBattery = "未检测到电池";
    private const double BytesPerGigabyte = 1024d * 1024 * 1024;
    private const long MaximumDischargeMilliwatts = 1_000_000;

    /// <summary>"18.6 / 31.6 GB" in Windows' GB (2^30 bytes); the bar is filled from the same two numbers, so
    /// it moves only when the text does.</summary>
    public static (string Text, double? Fraction) Memory(MemoryReading? reading)
    {
        if (reading is not { TotalBytes: > 0 } memory || memory.AvailableBytes > memory.TotalBytes) return (Unknown, null);
        var used = Math.Round((memory.TotalBytes - memory.AvailableBytes) / BytesPerGigabyte, 1, MidpointRounding.AwayFromZero);
        var total = Math.Round(memory.TotalBytes / BytesPerGigabyte, 1, MidpointRounding.AwayFromZero);
        if (total <= 0) return (Unknown, null);
        return (string.Create(CultureInfo.InvariantCulture, $"{used:0.0} / {total:0.0} GB"), Math.Clamp(used / total, 0, 1));
    }

    /// <summary>"87%" and " · 接电": the supply follows the level in smaller type, and is empty when Windows does
    /// not know it. The battery flag counts only when Windows knows it: 255 is "unknown", not a set of bits. Bit 128
    /// is no battery, bit 8 is charging. Plugged in without the charging bit is "接电" at any level, as when a charge
    /// limit holds the battery at 80%. 0% is a real level; 255 is not. On battery, the battery's own discharge rate
    /// takes the place of "电池供电" when it is known: "62% · 放电 11.8 W".</summary>
    public static (string Text, string Supply, double? Fraction) Battery(PowerReading? reading, BatteryStateReading? state = null)
    {
        if (reading is not { } power) return (Unknown, "", null);
        var flagKnown = power.BatteryFlag != 255;
        if (flagKnown && (power.BatteryFlag & 128) != 0) return (NoBattery, "", null);
        int? percent = power.BatteryLifePercent <= 100 ? power.BatteryLifePercent : null;
        var supply = flagKnown && (power.BatteryFlag & 8) != 0
            ? "充电中"
            : power.AcLineStatus switch { 1 => "接电", 0 => Discharge(state) ?? "电池供电", _ => null };
        var level = percent is { } value ? string.Create(CultureInfo.InvariantCulture, $"{value}%") : Unknown;
        return (level, supply is null ? "" : $" · {supply}", percent / 100d);
    }

    /// <summary>"放电 11.8 W", or null when there is no real rate to show. Both calls must agree the machine runs on
    /// its battery and the battery must say it is discharging and not charging, so a battery helping the adapter
    /// under load is not shown. The rate is signed milliwatts, negative while discharging, and int.MinValue is
    /// Windows' "unknown". A rate that rounds to 0.0 W or exceeds 1000 W is not a reading. It is the whole
    /// machine's draw at the battery.</summary>
    private static string? Discharge(BatteryStateReading? state)
    {
        if (state is not { BatteryPresent: true, Charging: false, Discharging: true, AcOnLine: false, RateMilliwatts: < 0 } battery
            || battery.RateMilliwatts == int.MinValue) return null;
        var milliwatts = -(long)battery.RateMilliwatts;
        if (milliwatts > MaximumDischargeMilliwatts) return null;
        var watts = Math.Round(milliwatts / 1000d, 1, MidpointRounding.AwayFromZero);
        return watts >= 0.1 ? string.Create(CultureInfo.InvariantCulture, $"放电 {watts:0.0} W") : null;
    }
}
