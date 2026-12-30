namespace RevoHelper.Core.Monitoring;

/// <summary>Start time is part of the identity: a reused PID must not inherit a pinned target.</summary>
public sealed record ProcessTarget(
    int ProcessId,
    DateTimeOffset StartedAtUtc,
    string ProcessName,
    string DisplayName)
{
    public override string ToString() => $"{DisplayName} ({ProcessId})";
}

public enum FrameRateStatus
{
    Stopped,
    Starting,
    NoTarget,
    WaitingForFrames,
    Available,
    TargetExited,
    Unavailable
}

/// <param name="OnePercentLowFramesPerSecond">The rate of the slowest 1% of frames in the last
/// <see cref="FrameRateAccumulator.LowWindowSeconds"/> seconds; null until enough frames arrived.</param>
public sealed record FrameRateSnapshot(
    ProcessTarget? Target,
    double? FramesPerSecond,
    DateTimeOffset ObservedAtUtc,
    FrameRateStatus Status,
    string? Detail = null,
    double? OnePercentLowFramesPerSecond = null);

/// <summary>Frame counts describe the current collector run. The target count also resets on a
/// target change. No process identity, window title, file path or free-form error text is included.</summary>
public sealed record FrameCaptureDiagnostics(
    FrameRateStatus Status,
    int RetryCount,
    int? LastExitCode,
    long ParsedFrames,
    long TargetFrames,
    string? FailureKind = null,
    DateTimeOffset? LastFrameUtc = null,
    DateTimeOffset? LastTargetFrameUtc = null);

public interface IFrameRateSource : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    void SetPinnedTarget(ProcessTarget? target);
    FrameRateSnapshot GetSnapshot();
    FrameCaptureDiagnostics? GetDiagnostics() => null;
}

public interface IProcessTargetProvider
{
    ProcessTarget? GetForegroundTarget();
    bool IsAlive(ProcessTarget target);
    IReadOnlyList<ProcessTarget> GetWindowTargets();
}
