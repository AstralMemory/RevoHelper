using System.Diagnostics;

namespace RevoHelper.Core.Telemetry;

public sealed record HardwareTelemetrySnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<DeviceTelemetry> Devices)
{
    // Elapsed-time consumers must not move readings between windows when the system clock is adjusted.
    public long CapturedTimestamp { get; init; } = Stopwatch.GetTimestamp();
}
