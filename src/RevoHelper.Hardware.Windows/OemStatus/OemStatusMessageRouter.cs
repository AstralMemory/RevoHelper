using RevoHelper.Core.Fans;
using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.OemControl;

namespace RevoHelper.Hardware.Windows.OemStatus;

public abstract record OemStatusUpdate;

public sealed record OemCpuStatusUpdate(OemCpuStatus Status) : OemStatusUpdate;

public sealed record OemFanTableUpdate(FanCurveTable Table) : OemStatusUpdate;

public sealed record OemPlatformModeUpdate(PlatformModeSelection Selection) : OemStatusUpdate;

/// <summary>
/// A mode command seen on Fan/Control and what became of it: seen, confirmed by a fresh status, or
/// unconfirmed after the last read. The command may be this app's own. For the log only.
/// </summary>
public sealed record OemModeCommandHintUpdate(string Action, string Result) : OemStatusUpdate;

public sealed record OemRuntimeCapabilitiesUpdate(OemRuntimeEvidence Evidence) : OemStatusUpdate;

public sealed record OemControlSessionUpdate : OemStatusUpdate;

public sealed record OemConnectionStateUpdate(string State, string Message) : OemStatusUpdate;

public sealed record OemLightingZoneUpdate(LightingZone Zone, LightingZoneState State) : OemStatusUpdate;

/// <summary>
/// Key and device switches as a status names them, whatever asked for it: the official console, its hotkeys
/// or this app. Only the switches the topic answers for, each one only when named. Fields says how each of
/// those fields came, for the log.
/// </summary>
public sealed record OemKeyControlsUpdate(string Topic, SystemToggleState? Toggles, ShortcutState? Shortcuts, string Fields)
    : OemStatusUpdate;

public static class OemStatusMessageRouter
{
    public static OemStatusUpdate? Route(string topic, string payload) => topic switch
    {
        "System/CpuInfo" when OemCpuStatusParser.Parse(payload) is { } status =>
            new OemCpuStatusUpdate(status),
        "Fan/Table" when OemFanTableParser.Parse(payload) is { } table =>
            new OemFanTableUpdate(table),
        "Fan/Status" when GcuCpuPolicyStatusParser.Parse(payload) is { } status &&
                          GcuPlatformModeStatusMapper.Map(status) is { } selection =>
            new OemPlatformModeUpdate(selection),
        "Keyboard/Status" when GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.Keyboard, payload) is { } state =>
            new OemLightingZoneUpdate(LightingZone.Keyboard, state),
        "HidLightbar/Status" when GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.CoastLightbar, payload) is { } state =>
            new OemLightingZoneUpdate(LightingZone.CoastLightbar, state),
        "HidLightbar_Logo/Status" when GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.Logo, payload) is { } state =>
            new OemLightingZoneUpdate(LightingZone.Logo, state),
        "BT_LC/Status" when GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.LiquidCooler, payload) is { } state =>
            new OemLightingZoneUpdate(LightingZone.LiquidCooler, state),
        "Settings/DeviceSwitchItemStatus" when GcuQuickControlsStatusParser.ParseDeviceSwitches(payload) is { } toggles =>
            new OemKeyControlsUpdate(topic, toggles, null, GcuQuickControlsStatusParser.DescribeKeyFields(payload, true)),
        "Setting/Status" when KeySettings(payload) is { } update => update,
        _ => null
    };

    // Setting/Status also carries display, power and graphics settings; a packet naming no key is no key update.
    private static OemKeyControlsUpdate? KeySettings(string payload)
    {
        var toggles = GcuQuickControlsStatusParser.ParseSettingSwitches(payload);
        var shortcuts = GcuQuickControlsStatusParser.ParseShortcuts(payload);
        return toggles is null && shortcuts is null
            ? null
            : new("Setting/Status", toggles, shortcuts, GcuQuickControlsStatusParser.DescribeKeyFields(payload, false));
    }
}
