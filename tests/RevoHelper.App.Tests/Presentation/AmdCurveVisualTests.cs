using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoHelper.App.Lifecycle;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// Presentation only: no App startup, native window, PawnIO module, PCI lock or SMU call. Runs alone with the
// other display-language classes (that collection is not parallel either).
[Collection("Display language")]
public sealed class AmdCurveVisualTests
{
    [Theory]
    [InlineData("zh-CN", AppTheme.Light, 70)]
    [InlineData("zh-CN", AppTheme.Light, 100)]
    [InlineData("zh-CN", AppTheme.Light, 130)]
    [InlineData("zh-CN", AppTheme.Dark, 70)]
    [InlineData("zh-CN", AppTheme.Dark, 100)]
    [InlineData("zh-CN", AppTheme.Dark, 130)]
    [InlineData("en-US", AppTheme.Light, 70)]
    [InlineData("en-US", AppTheme.Light, 100)]
    [InlineData("en-US", AppTheme.Light, 130)]
    [InlineData("en-US", AppTheme.Dark, 70)]
    [InlineData("en-US", AppTheme.Dark, 100)]
    [InlineData("en-US", AppTheme.Dark, 130)]
    public void Card_FitsWithItsLongestTextInEveryLanguageThemeAndScale(string language, string theme, int percent)
    {
        RunOnSta(() =>
        {
            var vm = CreateViewModel(language, theme, AmdMachine(), new LongestTextCurve(), new RemindingSession());
            // The longest texts: a negative request, a refused apply with a complete reading, an old reading and the reminder.
            vm.AmdCurveDraftSteps = -30;
            vm.AmdCurveRiskAcknowledged = true;
            vm.ApplyAmdCurveAsync().GetAwaiter().GetResult();
            typeof(MainWindowViewModel).GetMethod("NoteAmdTestConditionChange", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null);
            Assert.True(vm.HasAmdCurveNotice);
            Assert.EndsWith("（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText, StringComparison.Ordinal);
            vm.OpenPerformance();
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var (viewport, size) = Arrange(window, vm, percent);
                var card = Assert.IsType<Border>(window.FindName("AmdCurveCard"));
                var scroll = Assert.IsType<ScrollViewer>(window.FindName("PerformanceDrawerContent"));
                card.BringIntoView();
                Flush(viewport);

                Assert.Equal(Visibility.Visible, card.Visibility);
                Assert.True(card.ActualWidth > 250, $"Card width {card.ActualWidth}.");
                var hint = Assert.IsType<TextBlock>(window.FindName("DrawerSubtitleText"));
                Assert.EndsWith(UiTextCatalog.Translate("除 AMD 曲线外自动应用", language), hint.Text, StringComparison.Ordinal);
                Assert.Equal(UiTextCatalog.Translate(vm.AmdCurveRiskText, language),
                    Assert.IsType<TextBlock>(window.FindName("AmdCurveRisk")).Text);
                var notice = Assert.IsType<TextBlock>(window.FindName("AmdCurveNotice"));
                Assert.True(notice.ActualHeight > 0);
                if (language == "en-US")
                    foreach (var text in Descendants<TextBlock>(card))
                        Assert.DoesNotMatch(@"\p{IsCJKUnifiedIdeographs}", text.Text);

                var inside = card.TransformToAncestor(viewport).TransformBounds(new Rect(card.RenderSize));
                foreach (var element in Descendants<FrameworkElement>(card).Where(element => element.IsVisible && element.ActualWidth > 0))
                {
                    var bounds = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
                    Assert.True(bounds.Left >= inside.Left - 0.5 && bounds.Right <= inside.Right + 0.5,
                        $"{Describe(element)} leaves the card: {bounds} outside {inside}.");
                }

                // Single-line text and button labels must have the width they ask for: nothing is cut off.
                foreach (var text in Descendants<TextBlock>(card).Where(text => text.IsVisible && text.TextWrapping == TextWrapping.NoWrap))
                {
                    var needed = NaturalWidth(text);
                    Assert.True(needed <= text.ActualWidth + 0.5, $"\"{text.Text}\" needs {needed:0.0} but has {text.ActualWidth:0.0}.");
                }
                foreach (var name in new[] { "AmdCurveApplyButton", "AmdCurveReadButton", "AmdCurveResetButton" })
                {
                    var button = Assert.IsType<Button>(window.FindName(name));
                    var label = Assert.Single(Descendants<TextBlock>(button));
                    var needed = NaturalWidth(label);
                    Assert.True(needed <= label.ActualWidth + 0.5 && label.ActualWidth <= button.ActualWidth,
                        $"{name} label \"{label.Text}\" needs {needed:0.0} but has {label.ActualWidth:0.0}.");
                }

                var toggle = Assert.IsType<CheckBox>(window.FindName("AmdCurveRiskToggle"));
                Assert.Equal(38, toggle.ActualWidth);
                Assert.Equal(true, toggle.IsChecked);
                var track = Assert.IsType<Border>(toggle.Template.FindName("Track", toggle));
                Assert.Equal((Color)ColorConverter.ConvertFromString(AppTheme.ColorOf("SettingsAccentBrush", theme)),
                    Assert.IsType<SolidColorBrush>(track.Background).Color);
                var surface = Assert.IsType<SolidColorBrush>(card.Background).Color;
                Assert.Equal(theme == AppTheme.Dark, surface.R + surface.G + surface.B < 3 * 128);
                var slider = Assert.IsType<Slider>(window.FindName("AmdCurveSlider"));
                Assert.Equal(-30, slider.Minimum);
                Assert.Equal(0, slider.Maximum);
                Assert.Equal(-30, slider.Value);
                Assert.True(slider.IsSnapToTickEnabled);
                var scrollBounds = scroll.TransformToAncestor(viewport).TransformBounds(new Rect(scroll.RenderSize));
                Assert.True(scrollBounds.Bottom <= size.Height + 1);
                Save(viewport, size, $"amd-curve-{language}-{theme}-{percent}");
            }
            finally
            {
                window.Close();
                vm.Experiments.Dispose();
                UiLanguageService.Current.SetLanguage("zh-CN");
            }
        });
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Card_TakesNoSpaceOnIntelOrUnlistedMachines(string language)
    {
        RunOnSta(() =>
        {
            foreach (var machine in new[]
            {
                new MachineIdentity("MECHREVO", "YAOSHI Series", "YAOSHI Series", "Intel(R) Core(TM) Ultra 9 275HX", "test", 24, 24),
                new MachineIdentity("Contoso", "Laptop 16", "Board", "AMD Ryzen 9 9955HX 16-Core Processor", "test", 16, 32,
                    new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 0x1A, 0x44, 0, 9, 0)),
                new MachineIdentity("", "", "", "", "")
            })
            {
                var vm = CreateViewModel(language, AppTheme.Light, machine, new LongestTextCurve(), new RemindingSession());
                vm.OpenPerformance();
                var window = new MainWindow(vm) { AllowApplicationClose = true };
                try
                {
                    var (viewport, _) = Arrange(window, vm, 100);
                    var card = Assert.IsType<Border>(window.FindName("AmdCurveCard"));
                    Assert.Equal(Visibility.Collapsed, card.Visibility);
                    Assert.Equal(0, card.ActualHeight);
                    Assert.False(vm.HasAmdCurveNotice);
                    var hint = Assert.IsType<TextBlock>(window.FindName("DrawerSubtitleText"));
                    Assert.EndsWith(UiTextCatalog.Translate("调整后自动应用", language), hint.Text, StringComparison.Ordinal);
                    Flush(viewport);
                }
                finally
                {
                    window.Close();
                    vm.Experiments.Dispose();
                    UiLanguageService.Current.SetLanguage("zh-CN");
                }
            }
        });
    }

    private static MainWindowViewModel CreateViewModel(
        string language, string theme, MachineIdentity machine, IAmdCurveControl curve, IAmdCurveSessionLog session) =>
        new(HomeDashboardFactory.Create(machine, ["AMD Radeon(TM) 610M", "NVIDIA GeForce RTX 5070 Ti Laptop GPU"]),
            new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme), new MemorySettings(), new NoStartup(),
            utcNow: () => new DateTimeOffset(2026, 12, 13, 6, 3, 0, TimeSpan.Zero),
            amdCurveFactory: _ => curve,
            amdCurveSession: session);

    private static MachineIdentity AmdMachine() => new(
        "MECHREVO", "CANGLONG 16 Pro", "CANGLONG Series", "AMD Ryzen 9 9955HX 16-Core Processor", "N.1.07", 16, 32,
        new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 0x1A, 0x44, 0, 9, 0));

    /// <summary>The window's content in a plain host that keeps the window's (themed) resources.</summary>
    private static (Border Viewport, Size Size) Arrange(MainWindow window, MainWindowViewModel vm, int percent)
    {
        typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        vm.WindowScalePercent = percent;
        var content = Assert.IsType<Viewbox>(window.Content);
        window.Content = null;
        var host = new Border { Child = content, DataContext = vm, Background = window.Background };
        host.Resources.MergedDictionaries.Add(window.Resources);
        var size = new Size(940 * percent / 100d, WindowScaleGeometry.LogicalHeight * percent / 100d);
        host.Measure(size);
        host.Arrange(new Rect(size));
        Flush(host);
        return (host, size);
    }

    private static void Flush(Border host)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        host.UpdateLayout();
    }

    private static double NaturalWidth(TextBlock text)
    {
        var probe = new TextBlock
        {
            Text = text.Text,
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontWeight = text.FontWeight,
            FontStyle = text.FontStyle,
            FontStretch = text.FontStretch,
            TextWrapping = TextWrapping.NoWrap
        };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private static string Describe(FrameworkElement element) =>
        element is TextBlock text ? $"\"{text.Text}\"" : string.IsNullOrEmpty(element.Name) ? element.GetType().Name : element.Name;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var found in Descendants<T>(child)) yield return found;
        }
    }

    private static void Save(Border viewport, Size size, string name)
    {
        if (Environment.GetEnvironmentVariable("REVOHELPER_TEST_VISUAL_DIR") is not { Length: > 0 } output) return;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(viewport);
        Directory.CreateDirectory(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(stream);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "Offline WPF render timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    /// <summary>A refused apply that still returns a complete reading: the longest status the card shows.</summary>
    private sealed class LongestTextCurve : IAmdCurveControl
    {
        public AmdCurveEligibility Eligibility { get; } =
            new(AmdCurveEligibilityStatus.Eligible, AmdCurveCatalog.FindSku("9955HX"), AmdCurveSeries.Canglong, [], "test");

        public bool IsBusy => false;

        public Task<AmdCurveOutcome> RunAsync(AmdCurveRequest request, CancellationToken cancellation = default)
        {
            var positions = Enumerable.Range(0, 16).Select(index => (index / 8, index % 8)).ToList();
            var round = positions.Select(position => new AmdCurveCoreValue(position.Item1, position.Item2, -12)).ToList();
            var reading = AmdCurveReadSummary.Combine(positions, round, round);
            return Task.FromResult(new AmdCurveOutcome(
                request.Kind, AmdCurveOutcomeKind.NotSent, AmdCurveStage.Ownership, request.TargetSteps, false, false, 0, 16, -12,
                "当前曲线不是零，且不是本次运行设置的（可能来自 BIOS、其他工具或程序重启前的设置），未发送。完整重启后再试。",
                reading, AmdCurveOwnership.None, "amd-co op=Apply result=NotSent"));
        }
    }

    private sealed class RemindingSession : IAmdCurveSessionLog
    {
        public AmdCurveStartupNotice Inspect(string sku, string cpuSignature) => AmdCurveStartupNotice.AbnormalExit;

        public void MarkAcknowledged() { }

        public void MarkCleanExit() { }
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();

        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;

        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup writes in visual tests.");
    }
}
