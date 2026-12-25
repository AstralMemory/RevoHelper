using System.Windows;

namespace RevoHelper.App.Controls;

public static class FanCurveChartMath
{
    public static Point Project(
        double temperature,
        double duty,
        double minimumTemperature,
        double maximumTemperature,
        double width,
        double height,
        double padding)
    {
        var usableWidth = Math.Max(0, width - (padding * 2));
        var usableHeight = Math.Max(0, height - (padding * 2));
        var temperatureRange = Math.Max(1, maximumTemperature - minimumTemperature);
        var xRatio = Math.Clamp((temperature - minimumTemperature) / temperatureRange, 0, 1);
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

    /// <summary>
    /// The temperature axis: 30 to 100 °C in steps of 10, reaching further only when a point lies beyond it. It stays
    /// the same while points are dragged and while the current temperature moves.
    /// </summary>
    public static IReadOnlyList<double> TemperatureTicks(IEnumerable<double> temperatures)
    {
        var values = temperatures.Where(double.IsFinite).ToArray();
        if (values.Length == 0) return [];
        var lower = Math.Min(30, Math.Floor(values.Min() / 10) * 10);
        var upper = Math.Max(100, Math.Ceiling(values.Max() / 10) * 10);
        var step = upper - lower > 80 ? 20 : 10;
        return Enumerable.Range(0, (int)Math.Ceiling((upper - lower) / step) + 1).Select(index => lower + index * step).ToArray();
    }
}
