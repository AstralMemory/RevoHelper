using System.Numerics;

namespace RevoHelper.Core.Control.ProcessCores;

/// <summary>
/// A set of logical processors, bit n for the one Windows numbers n: the form Windows itself takes. It covers one
/// processor group, which holds up to 64; no laptop has more.
/// </summary>
public static class CoreSet
{
    public const int MaximumProcessors = 64;

    public static ulong All(int processors) => processors switch
    {
        <= 0 => 0,
        >= MaximumProcessors => ulong.MaxValue,
        _ => (1UL << processors) - 1
    };

    public static bool Contains(ulong cores, int processor) =>
        processor is >= 0 and < MaximumProcessors && (cores >> processor & 1) == 1;

    public static int Count(ulong cores) => BitOperations.PopCount(cores);

    public static ulong Of(IEnumerable<int> processors) => processors
        .Where(processor => processor is >= 0 and < MaximumProcessors)
        .Aggregate(0UL, (cores, processor) => cores | 1UL << processor);

    public static int[] Members(ulong cores) =>
        [.. Enumerable.Range(0, MaximumProcessors).Where(processor => Contains(cores, processor))];

    /// <summary>The numbers with neighbors joined, such as "0–1, 10–13, 22".</summary>
    public static string Describe(ulong cores)
    {
        var parts = new List<string>();
        for (var first = 0; first < MaximumProcessors; first++)
        {
            if (!Contains(cores, first)) continue;
            var last = first;
            while (Contains(cores, last + 1)) last++;
            parts.Add(last == first ? $"{first}" : $"{first}–{last}");
            first = last;
        }
        return string.Join(", ", parts);
    }
}
