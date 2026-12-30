using System.Windows;

namespace RevoHelper.App.Controls;

public static class FanCurveChartMath
{
    public static Point Project(
        double temperature,
        double duty,
        TemperatureAxis axis,
        double width,
        double height,
        double padding)
    {
        var usableWidth = Math.Max(0, width - (padding * 2));
        var usableHeight = Math.Max(0, height - (padding * 2));
        var xRatio = axis.Share(temperature);
        var yRatio = 1 - Math.Clamp(duty / 100d, 0, 1);
        return new(
            padding + (xRatio * usableWidth),
            padding + (yRatio * usableHeight));
    }

    public static int DutyFromY(double y, double height, double padding)
    {
        var usableHeight = Math.Max(1, height - (padding * 2));
        var ratio = 1 - ((y - padding) / usableHeight);
        return (int)Math.Round(Math.Clamp(ratio, 0, 1) * 100, MidpointRounding.AwayFromZero);
    }

    public static int ClampDuty(int proposed, int? previousDuty, int? nextDuty)
    {
        var minimum = Math.Clamp(previousDuty ?? 0, 0, 100);
        var maximum = Math.Clamp(nextDuty ?? 100, minimum, 100);
        return Math.Clamp(proposed, minimum, maximum);
    }

    public static int NearestPointIndex(IReadOnlyList<Point> projectedPoints, Point pointer)
    {
        if (projectedPoints.Count == 0)
        {
            return -1;
        }

        return projectedPoints
            .Select((point, index) => (index, distance: Math.Abs(point.X - pointer.X)))
            .OrderBy(candidate => candidate.distance)
            .ThenBy(candidate => candidate.index)
            .First()
            .index;
    }

    private const double ShortSpan = 8;

    // A lone low point gets a short interval up to the next real point. Keep that point
    // on a labelled grid line, then return to round numbers without crowding its label.
    public static TemperatureAxis CreateAxis(IEnumerable<double> temperatures)
    {
        var values = temperatures.Where(double.IsFinite).Order().ToArray();
        if (values.Length == 0) return new([], false);

        var upper = Math.Max(90, Math.Ceiling(values[^1] / 10) * 10);
        var start = Math.Min(40, Math.Floor(values[0] / 10) * 10);
        var anchor = values.Length > 1 ? Math.Min(50, values[1]) : values[0];
        var compress = anchor - values[0] >= 30;
        if (compress) start = Math.Ceiling((anchor + ShortSpan) / 10) * 10;
        var step = 10 * Math.Ceiling((upper - start) / (compress ? 60 : 80));
        var ticks = Enumerable.Range(0, (int)Math.Ceiling((upper - start) / step) + 1)
            .Select(index => start + index * step);
        return compress ? new([values[0], anchor, .. ticks], true) : new(ticks.ToArray(), false);
    }

    public readonly record struct TemperatureAxis(IReadOnlyList<double> Ticks, bool HasBreak)
    {
        public double Share(double temperature)
        {
            if (Ticks.Count < 2 || temperature <= Ticks[0]) return 0;
            if (temperature >= Ticks[^1]) return 1;
            if (!HasBreak) return (temperature - Ticks[0]) / (Ticks[^1] - Ticks[0]);

            // Only the first interval changes scale. All later degrees take exactly the same space.
            var distance = temperature < Ticks[1]
                ? ShortSpan * (temperature - Ticks[0]) / (Ticks[1] - Ticks[0])
                : ShortSpan + temperature - Ticks[1];
            return distance / (ShortSpan + Ticks[^1] - Ticks[1]);
        }
    }
}
