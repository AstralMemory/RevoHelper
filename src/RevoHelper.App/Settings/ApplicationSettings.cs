using RevoHelper.Core.Control;

namespace RevoHelper.App.Settings;

/// <remarks>
/// The first three frequency fields keep the meaning older builds read: the cap in effect, 0 while it is off or
/// set to "不限" (no limit). The fields after them keep what the user left in the profile while the cap does not
/// apply, so a downgrade never turns back on a cap that was off. Null there: not saved by this build yet.
/// </remarks>
public sealed record PerformanceProfileSettings(
    int Pl1Watts,
    int Pl2Watts,
    ProcessorBoostMode BoostMode,
    int MaximumProcessorFrequencyMhz = 0,
    bool MaximumProcessorFrequencyConfigured = false,
    // E-core cap on processors with P- and E-cores; MaximumProcessorFrequencyMhz is then the
    // P-core cap. 0 means the E-cores take the P-core value, as in settings saved before V1.0.8.
    int EfficiencyCoreMaximumFrequencyMhz = 0,
    // The switch, which tells "on at 不限" from "off": both write 0 above.
    bool? FrequencyLimitEnabled = null,
    // The cap shown in the profile, kept while it is off: 1000–6000 MHz, or 0 for "不限".
    int? FrequencyLimitDraftMhz = null,
    // Separate P- and E-core caps chosen, kept while the cap is off.
    bool? SeparateCoreFrequencyLimits = null,
    // The E-core cap last chosen, kept while one cap covers every core.
    int? EfficiencyCoreFrequencyLimitDraftMhz = null,
    // PL1/PL2 above are only the 45/65 the editor showed: the profile had no OEM file, and the user set none. Saved
    // so its Boost and cap are kept, but never loaded or written as its PL. False in settings saved before V1.1.0.
    bool PowerLimitsPlaceholder = false);

/// <summary>
/// A profile's frequency choice, kept apart while the profile has no PL or Boost of its own saved. A profile entry
/// would have to hold PL and Boost too, and values the user never chose would then be applied as if saved. Older
/// builds do not read it, so for them the profile stays as never set.
/// </summary>
public sealed record FrequencyOnlyProfileSettings(
    bool FrequencyLimitEnabled,
    // 1000–6000 MHz, or 0 for "不限".
    int FrequencyLimitDraftMhz,
    bool SeparateCoreFrequencyLimits,
    int? EfficiencyCoreFrequencyLimitDraftMhz = null);

public sealed record ApplicationSettings(
    bool StartWithWindows = false,
    bool AlwaysOnTop = false,
    bool RememberWindowPosition = false,
    double? WindowLeft = null,
    double? WindowTop = null,
    bool AutomaticRefreshRate = false,
    int PreferredAcRefreshRateHz = 0,
    Dictionary<string, PerformanceProfileSettings>? PerformanceProfiles = null,
    bool AutoConnectLiquidCooling = true,
    int WindowScalePercent = 100,
    bool FrequencySafetyMigrationCompleted = false,
    string UiLanguageCode = "zh-CN",
    string UiThemeCode = "light",
    bool CheckForUpdatesAutomatically = true,
    DateTimeOffset? LastUpdateCheckUtc = null,
    string? LatestReleaseTag = null,
    DateTimeOffset? LastSuccessfulUpdateCheckUtc = null,
    string? VersionFirstSeen = null,
    DateTimeOffset? VersionFirstSeenUtc = null,
    string? PossibleUpdateNoticeReadVersion = null,
    // 60, 80 or 100 while the user has the charge limit switched on; 0 after they switch it off.
    int ChargeLimitResumePercent = 0,
    // Close the official control center's window and tray after RevoHelper starts; its services stay.
    bool ExitOfficialConsole = false,
    // Frequency choices of profiles with no PerformanceProfiles entry yet. Once a profile is saved there, its entry
    // holds the choice and this one goes.
    Dictionary<string, FrequencyOnlyProfileSettings>? FrequencyOnlyProfiles = null,
    // Switch to Office mode once nobody has used the machine for five minutes and it has nothing to do.
    bool OfficeWhenIdle = false);
