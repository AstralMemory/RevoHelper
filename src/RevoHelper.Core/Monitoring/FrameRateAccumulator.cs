namespace RevoHelper.Core.Monitoring;

public readonly record struct PresentedFrame(
    int ProcessId,
    ulong SwapChainAddress,
    double TimeInSeconds,
    double MillisecondsBetweenPresents);

/// <summary>
/// Bounded, per-target rolling render-present rate. This is not display refresh rate or generated-frame FPS.
/// Each swap chain is independent; multiple surfaces in one process are never added together.
/// </summary>
public sealed class FrameRateAccumulator
{
    /// <summary>How far back the 1% low looks.</summary>
    public const int LowWindowSeconds = 10;
    private const int MaximumSwapChains = 16;
    private const int MaximumSamplesPerChain = 2048;
    // Above about 400 FPS the 1% low covers less than the full window; memory stays bounded.
    private const int MaximumLowSamplesPerChain = 4096;
    // The 1% low is shown once its slowest 1% holds this many frames (201 frames in the window), so the first
    // seconds after a start or a pause do not show one slow frame as the low.
    private const int MinimumSlowestFrames = 3;
    // A gap this long is a pause (minimized, alt-tab, loading), not a stutter: the 1% low starts again,
    // just as the FPS shows a dash after two seconds without frames.
    private const double PauseMilliseconds = 2000;
    private readonly Dictionary<ulong, Chain> chains = [];
    private readonly double[] slowest = new double[(MaximumLowSamplesPerChain + 99) / 100];
    private ProcessTarget? target;

    public void SetTarget(ProcessTarget? value)
    {
        if (target?.ProcessId == value?.ProcessId && target?.StartedAtUtc == value?.StartedAtUtc)
        {
            target = value;
            return;
        }
        target = value;
        chains.Clear();
    }

    public void Reset()
    {
        chains.Clear();
        target = null;
    }

    public void Add(PresentedFrame frame, DateTimeOffset receivedAtUtc)
    {
        if (frame.ProcessId != target?.ProcessId ||
            !double.IsFinite(frame.TimeInSeconds) || frame.TimeInSeconds < 0 ||
            !double.IsFinite(frame.MillisecondsBetweenPresents) ||
            frame.MillisecondsBetweenPresents <= 0 || frame.MillisecondsBetweenPresents > 10000)
        {
            return;
        }

        if (!chains.TryGetValue(frame.SwapChainAddress, out var chain))
        {
            if (chains.Count >= MaximumSwapChains)
            {
                var oldest = chains.MinBy(pair => pair.Value.ReceivedAtUtc).Key;
                chains.Remove(oldest);
            }
            chain = new Chain();
            chains.Add(frame.SwapChainAddress, chain);
        }

        // Reject repeated/out-of-order rows rather than counting a frame twice.
        if (chain.Samples.Count > 0 && frame.TimeInSeconds <= chain.LatestTimeInSeconds)
        {
            return;
        }
        chain.LatestTimeInSeconds = frame.TimeInSeconds;
        chain.ReceivedAtUtc = receivedAtUtc;
        var sample = new Sample(frame.TimeInSeconds, frame.MillisecondsBetweenPresents);
        chain.Samples.Enqueue(sample);
        chain.TotalIntervalMilliseconds += frame.MillisecondsBetweenPresents;
        while (chain.Samples.Count > MaximumSamplesPerChain ||
               (chain.Samples.Count > 1 && chain.Samples.Peek().TimeInSeconds < frame.TimeInSeconds - 1))
        {
            chain.TotalIntervalMilliseconds -= chain.Samples.Dequeue().MillisecondsBetweenPresents;
        }

        if (frame.MillisecondsBetweenPresents >= PauseMilliseconds)
        {
            chain.LowSamples.Clear();
            return;
        }
        chain.LowSamples.Enqueue(sample);
        while (chain.LowSamples.Count > MaximumLowSamplesPerChain ||
               chain.LowSamples.Peek().TimeInSeconds < frame.TimeInSeconds - LowWindowSeconds)
        {
            chain.LowSamples.Dequeue();
        }
    }

    public FrameRateSnapshot GetSnapshot(DateTimeOffset now)
    {
        if (target is null)
        {
            return new(null, null, now, FrameRateStatus.NoTarget);
        }

        Chain? dominant = null;
        foreach (var chain in chains.Values)
        {
            if (now - chain.ReceivedAtUtc > TimeSpan.FromSeconds(2) || now < chain.ReceivedAtUtc ||
                chain.Samples.Count < 2)
            {
                continue;
            }
            if (dominant is null || chain.Samples.Count > dominant.Samples.Count ||
                (chain.Samples.Count == dominant.Samples.Count && chain.ReceivedAtUtc > dominant.ReceivedAtUtc))
            {
                dominant = chain;
            }
        }

        if (dominant is null)
        {
            return new(target, null, now, FrameRateStatus.WaitingForFrames);
        }
        var rate = dominant.Samples.Count * 1000d / dominant.TotalIntervalMilliseconds;
        return double.IsFinite(rate) && rate > 0
            ? new(target, rate, dominant.ReceivedAtUtc, FrameRateStatus.Available,
                OnePercentLowFramesPerSecond: OnePercentLow(dominant))
            : new(target, null, now, FrameRateStatus.WaitingForFrames);
    }

    /// <summary>The rate of the slowest 1% of frames in the window: 1000 divided by their average interval, the same
    /// way the FPS itself is counted. Only the slowest few are kept while walking the window, so nothing is sorted
    /// and nothing is allocated.</summary>
    private double? OnePercentLow(Chain chain)
    {
        var keep = Math.Min(slowest.Length, (chain.LowSamples.Count + 99) / 100);
        if (keep < MinimumSlowestFrames) return null;
        var kept = slowest.AsSpan(0, keep);
        var filled = 0;
        // kept[0] is the fastest of the slowest frames kept so far.
        foreach (var sample in chain.LowSamples)
        {
            var interval = sample.MillisecondsBetweenPresents;
            int index;
            if (filled < keep)
            {
                index = filled++;
                while (index > 0 && kept[index - 1] > interval)
                {
                    kept[index] = kept[index - 1];
                    index--;
                }
                kept[index] = interval;
                continue;
            }
            if (interval <= kept[0]) continue;
            index = 0;
            while (index + 1 < keep && kept[index + 1] < interval)
            {
                kept[index] = kept[index + 1];
                index++;
            }
            kept[index] = interval;
        }

        var total = 0d;
        foreach (var interval in kept) total += interval;
        var low = keep * 1000d / total;
        return double.IsFinite(low) && low > 0 ? low : null;
    }

    private sealed class Chain
    {
        public Queue<Sample> Samples { get; } = new();
        public Queue<Sample> LowSamples { get; } = new();
        public double TotalIntervalMilliseconds { get; set; }
        public double LatestTimeInSeconds { get; set; }
        public DateTimeOffset ReceivedAtUtc { get; set; }
    }

    private readonly record struct Sample(double TimeInSeconds, double MillisecondsBetweenPresents);
}
