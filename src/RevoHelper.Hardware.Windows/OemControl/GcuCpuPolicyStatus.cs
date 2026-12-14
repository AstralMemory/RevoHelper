namespace RevoHelper.Hardware.Windows.OemControl;

public sealed record GcuCpuPolicyStatus(
    int Pl1Watts,
    int Pl2Watts,
    int Pl1MinimumWatts,
    int Pl1MaximumWatts,
    int Pl2MinimumWatts,
    int Pl2MaximumWatts,
    int? OperatingMode = null,
    int? GamingProfileIndex = null,
    int? OfficeProfileIndex = null,
    int? TurboProfileIndex = null,
    int? CustomProfileIndex = null,
    int? Extreme = null,
    int? Silent = null,
    int? BatteryChargingLimitPercent = null,
    int? FanBoostEnable = null)
{
    // True only when this response carried all six CPU power values. Display
    // values retained from earlier updates must never become a fresh write baseline.
    public bool HasCpuPowerLimitSnapshot { get; init; } = true;

    public bool SupportsTurboStrategies => Extreme is 0 or 1 && Silent is 0 or 1;

    /// <summary>
    /// The packet that answered a read, when the fields above were merged with values kept from earlier packets for
    /// display; null when every field came in this answer. Whether a write took effect, and the state a write or a
    /// rollback starts from, are judged from <see cref="GetAnswer"/> only: a kept value is never evidence.
    /// </summary>
    public GcuCpuPolicyStatus? Packet { get; init; }

    /// <summary>
    /// The fields this read's own answer carried. A method, not a property: a record prints and serializes its
    /// properties, and the answer of a status that is its own answer would recurse.
    /// </summary>
    public GcuCpuPolicyStatus GetAnswer() => Packet ?? this;
}
