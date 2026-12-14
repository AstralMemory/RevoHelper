namespace RevoHelper.Core.Control;

/// <param name="Frequency">In a target, null means the profile sets no cap of its own: only a cap this app still
/// holds is released (<see cref="IProcessorFrequencyLimitController.ReleaseOwnedAsync"/>). A readback always has it.</param>
public sealed record PerformanceSchedule(
    PlatformModeSelection Platform,
    CpuPolicy? Cpu,
    ProcessorBoostPolicy Boost,
    ProcessorFrequencyLimitPolicy? Frequency);

public sealed record PerformanceScheduleResult(
    bool Succeeded,
    string Reason,
    PerformanceSchedule? Readback = null)
{
    public PlatformModeSelection? ConfirmedPlatform { get; init; }

    /// <summary>
    /// Set when everything else was applied and confirmed, but a target without a cap of its own could not give
    /// back the cap this app still held. The schedule still stands: nothing is rolled back for it, the caller's
    /// frequency check tries the release again, and a check stays owed if that fails too.
    /// </summary>
    public string? FrequencyReleaseFailure { get; init; }
}
