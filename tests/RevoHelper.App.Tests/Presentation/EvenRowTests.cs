using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RevoHelper.App.Controls;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// V1.1.1 S7: at the user's 125 % the colors sat off the middle of their frames, 2 pixels from the left and 3 from the
// right, and the last two were closer together than the rest. Everything is measured in pixels of the screen here.
[Collection("Display language")]
public sealed class EvenRowTests
{
    [Theory]
    [InlineData(1, 289.6, 7)]
    [InlineData(1.25, 289.6, 7)]
    [InlineData(1.25, 180, 3)]
    [InlineData(1.25, 301.3, 4)]
    [InlineData(1.5, 289.6, 7)]
    [InlineData(1.75, 290, 5)]
    [InlineData(2, 283.5, 3)]
    public void EveryGapIsTheSame_AndWidthsDifferByAPixelAtMost(double scale, double width, int count) => OnSta(() =>
    {
        var row = new EvenRow { UseLayoutRounding = true };
        for (var index = 0; index < count; index++) row.Children.Add(new Border());
        row.Children.Insert(1, new Border { Visibility = Visibility.Collapsed });   // Takes no share.
        VisualTreeHelper.SetRootDpi(row, new DpiScale(scale, scale));
        width = Math.Round(width * scale) / scale;
        row.Measure(new Size(width, 28));
        row.Arrange(new Rect(0, 0, width, 28));

        var places = row.Children.OfType<Border>().Where(child => child.Visibility == Visibility.Visible)
            .Select(child => (Left: child.TranslatePoint(default, row).X * scale, Width: child.ActualWidth * scale)).ToArray();
        Assert.Equal(count, places.Length);
        Assert.All(places, place => Assert.Equal(Math.Round(place.Left), place.Left, 6));
        var gaps = places.Zip(places.Skip(1), (one, next) => next.Left - one.Left - one.Width).ToArray();
        Assert.All(gaps, gap => Assert.Equal(Math.Round(4 * scale, MidpointRounding.AwayFromZero), gap, 6));
        Assert.True(places.Max(place => place.Width) - places.Min(place => place.Width) <= 1.000001);
        Assert.Equal(0, places[0].Left);
        Assert.Equal(width * scale, places[^1].Left + places[^1].Width, 6);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    public void ColorSwatch_StandsInTheMiddleOfItsFrame(double scale) => OnSta(() =>
    {
        var vm = new MainWindowViewModel(HomeDashboardFactory.Create(new MachineIdentity("MECHREVO", "offline", "offline", "CPU", ""), []),
            new ApplicationSettings(), new NoSettings(), new NoStartup());
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            var style = Assert.IsType<Style>(window.FindResource("LightingColorChipStyle"));
            foreach (var width in new[] { 37.6, 38.4, 41, 60 })
            {
                var chip = new Button { Style = style, Background = Brushes.Red, UseLayoutRounding = true, Width = Math.Round(width * scale) / scale };
                VisualTreeHelper.SetRootDpi(chip, new DpiScale(scale, scale));
                chip.Measure(new Size(200, 200));
                chip.Arrange(new Rect(chip.DesiredSize));
                var frame = Assert.IsType<Border>(chip.Template.FindName("Outline", chip));
                var swatch = Assert.IsType<Border>(chip.Template.FindName("Swatch", chip));
                var place = swatch.TransformToVisual(frame).TransformBounds(new Rect(swatch.RenderSize));
                var room = new[] { place.Left, frame.ActualWidth - place.Right, place.Top, frame.ActualHeight - place.Bottom };
                Assert.All(room, side => Assert.Equal(Math.Round(4 * scale), side * scale, 6));
            }
        }
        finally { window.Close(); }
    });

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The layout check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class NoSettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup writes allowed.");
    }
}
