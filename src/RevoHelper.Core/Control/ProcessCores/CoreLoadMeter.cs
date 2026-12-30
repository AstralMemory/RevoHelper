namespace RevoHelper.Core.Control.ProcessCores;

/// <summary>How long one logical processor has been idle, out of all the time counted for it, in 100 ns steps.</summary>
public readonly record struct CoreTimes(long Idle, long Total);

public interface ICoreTimesSource
{
    /// <summary>One entry for each logical processor, in Windows' order; empty when Windows gives none.</summary>
    IReadOnlyList<CoreTimes> Read();
}

/// <summary>Turns two readings into how busy each logical processor was in between, from 0 to 100.</summary>
public sealed class CoreLoadMeter(ICoreTimesSource source)
{
    private IReadOnlyList<CoreTimes> previous = [];

    /// <summary>Null when there is nothing to compare with yet.</summary>
    public double[]? Next()
    {
        var current = source.Read();
        var before = previous;
        previous = current;
        if (current.Count == 0 || before.Count != current.Count) return null;
        return [.. current.Zip(before, (now, then) =>
        {
            var total = now.Total - then.Total;
            return total <= 0 ? 0 : Math.Clamp(100d * (total - (now.Idle - then.Idle)) / total, 0, 100);
        })];
    }

    public void Reset() => previous = [];
}

/// <summary>The latest loads of one logical processor, newest first.</summary>
public sealed class LoadTrace
{
    public const int Capacity = 240;
    private readonly float[] values = new float[Capacity];
    private int next;

    public int Count { get; private set; }

    /// <param name="back">0 for the newest.</param>
    public double this[int back] => values[(next - 1 - back + Capacity) % Capacity];

    public void Add(double load)
    {
        values[next] = (float)load;
        next = (next + 1) % Capacity;
        if (Count < Capacity) Count++;
    }

    public void Clear() => (next, Count) = (0, 0);
}
