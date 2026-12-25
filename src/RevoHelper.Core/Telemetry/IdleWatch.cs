using RevoHelper.Core.Dashboard;

namespace RevoHelper.Core.Telemetry;

/// <param name="Observed">How much of the period the samples cover so far, at most the whole of it.</param>
/// <param name="IdlePercent">The share of samples without a real load.</param>
/// <param name="IsIdle">The whole period is covered, nearly all of it was idle, and so is the latest sample.</param>
public sealed record IdleReading(TimeSpan Observed, int IdlePercent, bool IsIdle);

/// <summary>
/// Tells from the sensor samples whether the machine had nothing to do for the last five minutes. Short bursts, such as
/// an update check, are allowed. A render, a compile or a game played with a controller is a load even while nobody
/// touches the mouse, and so is anything that cannot be read.
/// </summary>
public sealed class IdleWatch
{
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(5);
    public const int RequiredIdlePercent = 90;

    private const double CpuLoadPercent = 15;
    private const double CpuLoadWatts = 35;
    // A graphics card that has slowed itself down shows a high usage for very little work: 31 % at 442 MHz and 18 W
    // behind an idle desktop. Its power tells the two apart. Integrated graphics have no useful power reading.
    private const double DiscreteLoadWatts = 40;
    // Almost fully used is work whatever the power says: the card may be held to a low limit, or its power reading may
    // have stopped following it.
    private const double DiscreteLoadPercent = 90;
    private const double GpuLoadPercent = 50;
    // Samples come about every second. After a longer gap (sleep, lost sensors) nobody knows what happened meanwhile.
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(10);

    private readonly Queue<(DateTimeOffset At, bool Loaded)> samples = new();
    private DateTimeOffset latest;
    private int loaded;

    public IdleReading Add(HardwareTelemetrySnapshot sample)
    {
        if (samples.Count > 0 && (sample.CapturedAt <= latest || sample.CapturedAt - latest > LongestGap)) Reset();
        latest = sample.CapturedAt;
        var isLoaded = IsLoaded(sample);
        samples.Enqueue((latest, isLoaded));
        if (isLoaded) loaded++;
        // The oldest sample kept is at least a period old, so the samples cover all of it.
        while (samples.Count > 1 && latest - samples.ElementAt(1).At >= Period)
            if (samples.Dequeue().Loaded) loaded--;

        var span = latest - samples.Peek().At;
        var idlePercent = (samples.Count - loaded) * 100 / samples.Count;
        return new(span < Period ? span : Period, idlePercent, span >= Period && idlePercent >= RequiredIdlePercent && !isLoaded);
    }

    public void Reset()
    {
        samples.Clear();
        loaded = 0;
    }

    private static bool IsLoaded(HardwareTelemetrySnapshot sample) =>
        sample.Devices.All(device => device.Kind != DeviceKind.Cpu) || sample.Devices.Any(IsLoaded);

    private static bool IsLoaded(DeviceTelemetry device) => device.Kind switch
    {
        DeviceKind.Cpu => device.UsagePercent is not (>= 0 and < CpuLoadPercent) || device.PowerWatts >= CpuLoadWatts,
        // Switched off to save power: no readings, and no work.
        _ when device.Asleep => false,
        DeviceKind.DiscreteGpu when device.PowerWatts is >= 0 =>
            device.PowerWatts >= DiscreteLoadWatts || device.UsagePercent >= DiscreteLoadPercent,
        _ => device.UsagePercent >= GpuLoadPercent
    };
}
