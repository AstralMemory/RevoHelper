using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Presentation;

// The home page of a real MainWindow, laid out on a hidden handle with sample readings: its alignment is checked
// every run, and with REVOHELPER_TEST_VISUAL_DIR set it is also rendered in light and dark so a layout change can
// be compared by eye. Nothing is shown on screen and nothing reaches the hardware.
[Collection("Display language")]
public sealed class HomeLayoutRenderTests
{
    [Fact]
    public void RenderHomeForReview()
    {
        if (Environment.GetEnvironmentVariable("REVOHELPER_TEST_VISUAL_DIR") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            RunOnSta(() => WithHomePage(theme, (_, content) => Save(content, Path.Combine(output, $"home-{theme}.png"))));
        RunOnSta(() => WithHomePage(AppTheme.Light, (_, content) => Save(content, Path.Combine(output, "home-light-en.png")), "en-US"));
        RunOnSta(() => WithHomePage(AppTheme.Dark, (_, content) => Save(content, Path.Combine(output, "home-dark-en.png")), "en-US"));
    }

    // S13: five custom slots, like the official console. The caption gave way ("自设方案") so all five buttons fit
    // the card in either language, clear of the caption and inside the card.
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void CustomCard_FitsFiveSlotButtonsClearOfItsCaption(string language)
    {
        RunOnSta(() => WithHomePage(AppTheme.Light, (window, content) =>
        {
            Rect Bounds(FrameworkElement element) =>
                element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
            var card = Assert.IsType<RadioButton>(window.FindName("CustomProfileRadio"));
            var caption = Assert.IsType<TextBlock>(card.Template.FindName("ProfileDescription", card));
            var selector = Assert.IsType<StackPanel>(window.FindName("CustomProfileSelector"));
            Assert.Equal(["1", "2", "3", "4", "5"],
                selector.Children.OfType<RadioButton>().Select(button => (string)button.Content).ToArray());

            var captionRight = Bounds(caption).Left + caption.DesiredSize.Width;
            Assert.True(captionRight + 4 <= Bounds(selector).Left,
                $"Caption ends at {captionRight:0.#}, the first slot starts at {Bounds(selector).Left:0.#}.");
            Assert.True(Bounds(selector).Right <= Bounds(card).Right,
                $"The last slot ends at {Bounds(selector).Right:0.#}, past the card at {Bounds(card).Right:0.#}.");
        }, language));
    }

    // 2026-12-07, home type sizes: at 10 the English "Integrated" outgrew the 44 px GPU badge and the sensor status
    // lost its time to an ellipsis. No visible home text may need more width than it is given, in either language.
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void HomeText_GetsTheWidthItNeeds(string language)
    {
        RunOnSta(() => WithHomePage(AppTheme.Light, (_, content) =>
        {
            var squeezed = new List<string>();
            foreach (var text in VisualDescendants(content).OfType<TextBlock>())
            {
                if (text.ActualWidth <= 0 || string.IsNullOrEmpty(text.Text) || text.TextWrapping != TextWrapping.NoWrap) continue;
                if (Ancestors(text).Prepend(text).TakeWhile(element => element != content)
                        .OfType<UIElement>().Any(element => element.Visibility != Visibility.Visible)) continue;
                // Text drawn past the box it sits in, such as a badge, is laid out at full width and clipped, so it
                // is checked against that box rather than against its own width.
                if (Ancestors(text).OfType<Border>().FirstOrDefault() is { ActualWidth: > 0 } box)
                {
                    var bounds = text.TransformToAncestor(box).TransformBounds(new Rect(text.RenderSize));
                    if (bounds.Left < -0.5 || bounds.Right > box.ActualWidth + 0.5)
                        squeezed.Add($"'{text.Text}' spans {bounds.Left:0.0} to {bounds.Right:0.0} in a box {box.ActualWidth:0.0} wide");
                }
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var needed = text.DesiredSize.Width - text.Margin.Left - text.Margin.Right;
                if (needed > text.ActualWidth + 0.5) squeezed.Add($"'{text.Text}' needs {needed:0.0}, has {text.ActualWidth:0.0}");
            }
            Assert.True(squeezed.Count == 0, $"Squeezed home text in {language}: {string.Join("; ", squeezed)}");
        }, language));
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    // S11 field review: the four mode cards stood about 22 px shorter than the radar and status column beside them,
    // and a band of blank space sat between the entry tiles and the bottom bar.
    [Fact]
    public void ModeCardsLineUpWithTheRightColumn_AndTheEntryTilesSitJustAboveTheBottomBar()
    {
        RunOnSta(() => WithHomePage(AppTheme.Light, (window, content) =>
        {
            Rect Bounds(string name)
            {
                var element = Assert.IsAssignableFrom<FrameworkElement>(window.FindName(name));
                return element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
            }

            // Layout rounding snaps each edge to the test machine's device pixels, so allow one pixel either way.
            Assert.Equal(Bounds("RadarPanel").Top, Bounds("OfficeProfileRadio").Top, 1.0);
            Assert.Equal(Bounds("SystemStatusPanel").Bottom, Bounds("TurboProfileRadio").Bottom, 1.0);
            // Cards only slightly taller than v1.0.9's 50.
            Assert.InRange(Bounds("OfficeProfileRadio").Height, 50, 56);

            // Three devices fit without scrolling, and the tiles end close above the bottom bar.
            var tiles = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("HomeQuickControlsPanel"));
            var scroll = Assert.IsType<ScrollViewer>(Ancestors(tiles).First(element => element is ScrollViewer));
            Assert.Equal(0, scroll.ScrollableHeight);
            Assert.InRange(Bounds("MonitorEntryButton").Top - Bounds("HomeQuickControlsPanel").Bottom, 8, 20);
        }));
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static void Save(FrameworkElement content, string path)
    {
        var size = new Size(WindowScaleGeometry.MainWidth, WindowScaleGeometry.LogicalHeight);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * 2), (int)Math.Ceiling(size.Height * 2),
            192, 192, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void WithHomePage(string theme, Action<MainWindow, FrameworkElement> inspect, string language = "zh-CN")
    {
        var dashboard = HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline home render", "Core Ultra 9 275HX", "test", 24, 24),
            ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]);
        var vm = new MainWindowViewModel(dashboard, new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme),
            new MemorySettings(), new NoStartup());
        var models = vm.Devices.ToDictionary(device => device.Kind, device => device.Model);
        vm.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
        [
            // With the voltage lines the 275HX shows, so the rows are checked and drawn as they appear on it.
            new DeviceTelemetry(DeviceKind.Cpu, models[DeviceKind.Cpu], 5, 43, 9, 2180, 2180, 1982) { VoltageV = 0.68 },
            new DeviceTelemetry(DeviceKind.DiscreteGpu, models[DeviceKind.DiscreteGpu], 0, 36, 7, 180) { VoltageV = 0.83 },
            new DeviceTelemetry(DeviceKind.IntegratedGpu, models[DeviceKind.IntegratedGpu], 2, 43, 0, 550)
        ]));
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())
                ?? throw new InvalidOperationException("No hidden window source.");
            Assert.Equal(RenderMode.SoftwareOnly, source.CompositionTarget!.RenderMode);
            source.RootVisual ??= window;
            for (var waited = 0; !window.IsLoaded && waited < 2000; waited += 20) PumpFor(TimeSpan.FromMilliseconds(20));
            Assert.False(window.IsVisible);
            // A hidden window lays nothing out by itself; the home page is arranged at its logical size.
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            var size = new Size(WindowScaleGeometry.MainWidth, WindowScaleGeometry.LogicalHeight);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            PumpFor(TimeSpan.FromMilliseconds(100));
            inspect(window, content);
        }
        finally { window.Close(); }
    }

    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The offline home render timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        private ApplicationSettings settings = new();
        public ApplicationSettings Load() => settings;
        public void Save(ApplicationSettings value) => settings = value;
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }
}
