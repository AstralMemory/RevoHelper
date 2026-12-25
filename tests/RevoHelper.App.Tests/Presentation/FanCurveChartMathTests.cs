using System.Windows;
using RevoHelper.App.Controls;

namespace RevoHelper.App.Tests.Presentation;

public sealed class FanCurveChartMathTests
{
    [Fact]
    public void Chart_ExposesBindableItemsAndAccentWithoutAnyHardwareSurface()
    {
        Assert.True(typeof(System.Windows.FrameworkElement).IsAssignableFrom(typeof(FanCurveChart)));
        Assert.NotNull(FanCurveChart.ItemsSourceProperty);
        Assert.NotNull(FanCurveChart.AccentBrushProperty);
        Assert.DoesNotContain(typeof(FanCurveChart).GetMethods(
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.DeclaredOnly), method =>
            method.Name.Contains("Apply", StringComparison.OrdinalIgnoreCase) ||
            method.Name.Contains("Hardware", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0, 0, 10, 110)]
    [InlineData(50, 25, 100, 85)]
    [InlineData(100, 100, 190, 10)]
    public void Project_MapsTemperatureAndDutyIntoPaddedPlot(
        double temperature,
        double duty,
        double expectedX,
        double expectedY)
    {
        var point = FanCurveChartMath.Project(
            temperature,
            duty,
            minimumTemperature: 0,
            maximumTemperature: 100,
            width: 200,
            height: 120,
            padding: 10);

        Assert.Equal(expectedX, point.X, 3);
        Assert.Equal(expectedY, point.Y, 3);
    }

    [Theory]
    [InlineData(10, 100)]
    [InlineData(60, 50)]
    [InlineData(110, 0)]
    [InlineData(-20, 100)]
    [InlineData(150, 0)]
    public void DutyFromY_MapsAndClampsPointerPosition(double y, int expected)
    {
        var duty = FanCurveChartMath.DutyFromY(y, height: 120, padding: 10);

        Assert.Equal(expected, duty);
    }

    [Theory]
    [InlineData(20, 40, 80, 40)]
    [InlineData(60, 40, 80, 60)]
    [InlineData(90, 40, 80, 80)]
    [InlineData(50, null, 80, 50)]
    [InlineData(90, 40, null, 90)]
    public void ClampDuty_KeepsDraggedPointBetweenAdjacentDuties(
        int proposed,
        int? previous,
        int? next,
        int expected)
    {
        Assert.Equal(expected, FanCurveChartMath.ClampDuty(proposed, previous, next));
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(42, 0)]
    [InlineData(125, 1)]
    [InlineData(500, 2)]
    public void NearestPointIndex_UsesHorizontalDistanceAcrossEntirePlot(double pointerX, int expected)
    {
        var points = new[]
        {
            new Point(20, 100),
            new Point(110, 70),
            new Point(190, 25)
        };

        Assert.Equal(expected, FanCurveChartMath.NearestPointIndex(points, new Point(pointerX, 0)));
    }

    [Fact]
    public void TemperatureTicks_SpanThirtyToAHundredWhateverTheCurve()
    {
        double[] expected = [30, 40, 50, 60, 70, 80, 90, 100];
        Assert.Equal(expected, FanCurveChartMath.TemperatureTicks([42, 47, 52, 57, 62, 67, 72, 77, 82, 87, 92]));
        Assert.Equal(expected, FanCurveChartMath.TemperatureTicks([48, 85]));
        Assert.Equal(expected, FanCurveChartMath.TemperatureTicks([30, 100]));
    }

    [Fact]
    public void TemperatureTicks_ReachFurtherOnlyForAPointBeyondThem()
    {
        Assert.Equal(new[] { 30d, 40d, 50d, 60d, 70d, 80d, 90d, 100d, 110d }, FanCurveChartMath.TemperatureTicks([45, 104]));
        // A longer axis uses wider steps, so its labels keep their distance; every point stays inside it.
        var wide = FanCurveChartMath.TemperatureTicks([0, 48, 95]);
        Assert.Equal(0, wide[0]);
        Assert.True(wide[^1] >= 95);
        Assert.All(wide.Zip(wide.Skip(1)), pair => Assert.Equal(20, pair.Second - pair.First));
    }

    [Fact]
    public void TemperatureTicks_FromNoPointsAreEmpty() => Assert.Empty(FanCurveChartMath.TemperatureTicks([]));
}
