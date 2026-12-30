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
            axis: new([0, 100], false),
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
    public void TemperatureTicks_UseTheWorkingRangeAndExpandToFitRealPoints()
    {
        Assert.Equal(new double[] { 40, 50, 60, 70, 80, 90 }, FanCurveChartMath.CreateAxis([48, 85]).Ticks);
        Assert.Equal(new double[] { 40, 50, 60, 70, 80, 90, 100 }, FanCurveChartMath.CreateAxis([42, 47, 92]).Ticks);
        Assert.Equal(new double[] { 30, 40, 50, 60, 70, 80, 90, 100 }, FanCurveChartMath.CreateAxis([30, 100]).Ticks);
        Assert.Equal(new double[] { 40, 50, 60, 70, 80, 90, 100, 110 }, FanCurveChartMath.CreateAxis([45, 104]).Ticks);
    }

    [Fact]
    public void TemperatureTicks_KeepAnIsolatedZeroEditableAndSpreadOutTheRegularPoints()
    {
        double[] temperatures = [0, 48, 52, 56, 60, 64, 68, 72, 76, 80, 85];
        var axis = FanCurveChartMath.CreateAxis(temperatures);
        Assert.True(axis.HasBreak);
        Assert.Equal(new double[] { 0, 48, 60, 70, 80, 90 }, axis.Ticks);
        Point Position(double t) => FanCurveChartMath.Project(t, 50, axis, 314, 192, 28);
        var points = temperatures.Select(Position).ToArray();
        Assert.Equal(28, Position(0).X);
        Assert.Equal(69.28, Position(48).X, 3);
        Assert.Equal(286, Position(90).X);
        Assert.Equal(Position(90).X, Position(97).X);
        Assert.Equal((Position(0).X + Position(48).X) / 2, Position(24).X, 3);
        Assert.Equal((Position(52).X + Position(56).X) / 2, Position(54).X, 3);
        Assert.Equal(20.64, Position(52).X - Position(48).X, 3);
        Assert.Equal(20.64, Position(80).X - Position(76).X, 3);
        for (var i = 0; i < points.Length; i++)
        {
            Assert.Equal(i, FanCurveChartMath.NearestPointIndex(points, points[i]));
        }
    }

    [Fact]
    public void TemperatureTicks_KeepTheScaleLinearWhenThereAreSeveralLowPoints()
    {
        var axis = FanCurveChartMath.CreateAxis([0, 8, 12, 40, 55, 70, 95]);
        Assert.False(axis.HasBreak);
        Assert.Equal(new double[] { 0, 20, 40, 60, 80, 100 }, axis.Ticks);
        Assert.Equal(28, FanCurveChartMath.Project(8, 50, axis, 224, 120, 12).X, 3);
    }

    [Fact]
    public void TemperatureTicks_FromNoPointsAreEmpty() => Assert.Empty(FanCurveChartMath.CreateAxis([]).Ticks);
}
