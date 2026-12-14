using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoHelper.App.Diagnostics;
using RevoHelper.App.Lifecycle;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.App.SystemControl;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.OemControl;

namespace RevoHelper.App.Tests.Presentation;

// Opt-in UI audit for the V1.0.5 UI work: with REVOHELPER_UI_AUDIT_DIR set, renders every drawer in
// Chinese/English and light/dark, and lists leftover Chinese text, clipped labels and low contrast.
// Without the variable it returns at once. The fake channel only reads; nothing touches hardware.
[Collection("WPF alone")]
public sealed class UiAuditRenderTests
{
    [Fact]
    public void RenderEveryDrawerForAudit()
    {
        if (Environment.GetEnvironmentVariable("REVOHELPER_UI_AUDIT_DIR") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        var report = new StringBuilder();
        foreach (var (language, theme) in new[] { ("zh-CN", "light"), ("en-US", "light"), ("en-US", "dark") })
            RunOnSta(() => RenderAll(language, theme, output, report));
        File.WriteAllText(Path.Combine(output, "report.txt"), report.ToString(), Encoding.UTF8);
    }

    [Theory]
    [InlineData("zh-CN", "light", 100)]
    [InlineData("en-US", "light", 70)]
    [InlineData("en-US", "dark", 130)]
    public void AmdComparisonPanel_ShowsLocalisedReadinessAndUnclippedActions(string language, string theme, int percent)
    {
        RunOnSta(() =>
        {
            var cpu = new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 0x1A, 0x44, 0, 9);
            var machine = new MachineIdentity("MECHREVO", "AMD audit", "Test board", "AMD Ryzen 9 9955HX",
                "Test BIOS", 16, 32, cpu);
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(machine, []),
                new ApplicationSettings { UiLanguageCode = language, UiThemeCode = theme },
                new Settings(), new Startup(), verificationDelay: (_, token) => Task.Delay(Timeout.Infinite, token),
                officialFrontendExit: new OfficialFrontendExit(new RunningOfficialTray(), (_, _) => Task.CompletedTask));
            vm.OpenSettings();
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                vm.WindowScalePercent = percent;
                var viewport = Assert.IsType<Viewbox>(window.Content);
                var size = new Size(940 * percent / 100d, 550 * percent / 100d);
                viewport.Measure(size);
                viewport.Arrange(new Rect(size));
                Flush();
                viewport.UpdateLayout();

                // The read-only records sit in a section that starts folded; open it to check its contents.
                var records = Assert.IsType<Expander>(window.FindName("AmdCurveTestRecords"));
                Assert.False(records.IsExpanded);
                Assert.Equal(UiTextCatalog.Translate("AMD 调校前后记录（只读）", language), records.Header);
                records.IsExpanded = true;
                Flush();
                viewport.UpdateLayout();

                var panel = Assert.IsType<StackPanel>(window.FindName("AmdCurveTestPanel"));
                Assert.Equal(Visibility.Visible, panel.Visibility);
                var spec = Assert.IsType<TextBlock>(window.FindName("AmdCurveSpecification"));
                var readiness = Assert.IsType<TextBlock>(window.FindName("AmdCurveReadiness"));
                Assert.Contains("Curve Optimizer", spec.Text);
                Assert.False(string.IsNullOrWhiteSpace(readiness.Text));
                var record = Assert.IsType<Button>(window.FindName("AmdRecordBaselineButton"));
                var tuned = Assert.IsType<Button>(window.FindName("AmdRecordTunedButton"));
                var cancel = Assert.IsType<Button>(window.FindName("AmdCancelRecordingButton"));
                Assert.True(record.IsEnabled && tuned.IsEnabled);
                Assert.Equal(Visibility.Collapsed, cancel.Visibility);

                var running = vm.RecordAmdCurveTestAsync(afterTuning: false, CancellationToken.None);
                try
                {
                    Flush();
                    viewport.UpdateLayout();
                    Assert.False(record.IsEnabled || tuned.IsEnabled);
                    Assert.Equal(Visibility.Visible, cancel.Visibility);
                    foreach (var action in new[] { record, tuned, cancel })
                    {
                        var label = Assert.Single(Descendants(action).OfType<TextBlock>(),
                            text => text.Text == (string)action.Content);
                        var glyphs = new FormattedText(label.Text, CultureInfo.InvariantCulture, label.FlowDirection,
                            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
                            label.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(label).PixelsPerDip);
                        var box = label.TransformToAncestor(action).TransformBounds(new Rect(label.RenderSize));
                        Assert.True(glyphs.Width <= label.ActualWidth + 1 && box.Left >= -1 && box.Right <= action.ActualWidth + 1,
                            $"{action.Content} is clipped at {percent}%.");
                    }
                    if (language == "en-US")
                        Assert.DoesNotContain(Descendants(panel).OfType<TextBlock>(), text => text.Text.Any(c => c is >= '一' and <= '鿿'));
                    if (Environment.GetEnvironmentVariable("REVOHELPER_UI_AUDIT_DIR") is { Length: > 0 } output)
                    {
                        Directory.CreateDirectory(output);
                        var root = Assert.IsType<Border>(window.FindName("WindowLogicalRoot"));
                        Save(panel, panel.RenderSize, Path.Combine(output, $"{language}-{theme}-settings-amd-{percent}.png"), root.Background);
                    }
                }
                finally { vm.CancelAmdCurveTest(); }
                Wait(running);
                Assert.True(running.IsCompletedSuccessfully);
                Assert.False(running.Result);
            }
            finally { window.Close(); }
        });
    }

    private static void RenderAll(string language, string theme, string output, StringBuilder report)
    {
        var pages = new (string Name, string Scroll, Action<MainWindowViewModel> Open)[]
        {
            ("performance", "PerformanceDrawerContent", vm => vm.OpenPerformance()),
            ("performance-separate", "PerformanceDrawerContent", vm =>
            {
                vm.OpenPerformance();
                vm.IsProcessorFrequencyLimitEnabled = true;
                vm.IsSeparateCoreFrequencyLimitEnabled = true;
                vm.SelectedMaximumEfficiencyCoreFrequencyMhz = 2200;
            }),
            ("fan", "FanDrawerContent", vm => vm.OpenFanCurve()),
            ("gpu", "GpuOutputDrawerContent", vm => Wait(vm.OpenGpuOutputAsync(default))),
            ("lighting-keyboard", "LightingDrawerContent", vm => Wait(vm.OpenLightingAsync(default))),
            ("lighting-coast", "LightingDrawerContent", vm => { Wait(vm.OpenLightingAsync(default)); vm.SelectLightingZone(LightingZone.CoastLightbar); }),
            ("lighting-water", "LightingDrawerContent", vm => { Wait(vm.OpenLightingAsync(default)); vm.SelectLightingZone(LightingZone.LiquidCooler); }),
            ("liquid", "LiquidCoolingDrawerContent", vm => Wait(vm.OpenLiquidCoolingAsync(default))),
            ("keyboard", "KeyboardDrawerContent", vm => Wait(vm.OpenKeyboardControlsAsync(default))),
            ("battery", "BatteryDrawerContent", vm => Wait(vm.OpenBatteryAsync(default))),
            ("display-color", "DisplayColorDrawerContent", vm => { Wait(vm.OpenDisplayAsync(default)); vm.SelectDisplaySettingsPage(DisplaySettingsPage.ColorCalibration); }),
            ("display-feature", "DisplayColorDrawerContent", vm => { Wait(vm.OpenDisplayAsync(default)); vm.SelectDisplaySettingsPage(DisplaySettingsPage.DisplayFeatures); }),
            ("display-refresh", "DisplayColorDrawerContent", vm => { Wait(vm.OpenDisplayAsync(default)); vm.SelectDisplaySettingsPage(DisplaySettingsPage.RefreshRate); }),
            ("other", "OtherDrawerContent", vm => Wait(vm.OpenOtherAsync(default))),
            ("settings", "SettingsDrawerContent", vm => vm.OpenSettings()),
            // The official tray runs, so the exit pill shows its red state.
            ("settings-official-running", "SettingsDrawerContent", vm => vm.OpenSettings()),
            ("settings-report", "SettingsDrawerContent", vm => { vm.OpenSettings(); Wait(vm.GenerateDiagnosticReportAsync(DiagnosticReportDetail.Brief, default)); }),
            ("more-profiles", "MoreProfilesDrawerContent", vm => vm.OpenMoreProfiles()),
            ("monitor", "PerformanceMonitorDrawerContent", vm => vm.OpenPerformanceMonitor()),
            ("about", "AnnouncementsDrawerContent", vm => vm.OpenAnnouncements()),
        };
        foreach (var page in pages)
        {
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
                    new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline audit", "Core Ultra 9 275HX", "test", 24, 24),
                    ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]),
                new ApplicationSettings { UiLanguageCode = language, UiThemeCode = theme },
                new Settings(), new Startup(),
                quickControlsController: new GcuQuickControlsController(new FakeChannel(), (_, _) => Task.CompletedTask),
                // Enabled GPU output cards with the discrete card selected, as on the 275HX.
                gpuOutputModeController: new AuditGpuOutput(),
                verificationDelay: (_, _) => Task.CompletedTask,
                diagnosticReport: new SampleReportSource(),
                // The 275HX reports 8 P-cores in class 1 and 16 E-cores in class 0.
                processorCoreClasses: new ProcessorCoreClasses(1, 8, 16),
                officialFrontendExit: page.Name == "settings-official-running"
                    ? new OfficialFrontendExit(new RunningOfficialTray(), (_, _) => Task.CompletedTask)
                    : null);
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                page.Open(vm);
                typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                if (page.Name.StartsWith("lighting", StringComparison.Ordinal))
                    typeof(MainWindow).GetMethod("SynchronizeLightingZoneButtons", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                Flush();
                var viewport = Assert.IsType<Viewbox>(window.Content);
                var size = new Size(940, 550);
                viewport.Measure(size);
                viewport.Arrange(new Rect(size));
                Flush();
                viewport.UpdateLayout();
                var tag = $"{language}-{theme}-{page.Name}";
                Save(viewport, size, Path.Combine(output, tag + ".png"), null);
                var scroll = Assert.IsType<ScrollViewer>(window.FindName(page.Scroll));
                report.AppendLine($"[{tag}] content {scroll.ExtentHeight:0} / visible {scroll.ViewportHeight:0}");
                if (scroll.Content is FrameworkElement content && content.ActualHeight > 0)
                {
                    var root = Assert.IsType<Border>(window.FindName("WindowLogicalRoot"));
                    Save(content, new Size(content.ActualWidth, content.ActualHeight), Path.Combine(output, tag + "-full.png"), root.Background);
                    Inspect(content, tag, language, report);
                }
            }
            catch (Exception exception)
            {
                report.AppendLine($"[{language}-{theme}-{page.Name}] RENDER FAILED: {exception.GetType().Name}: {exception.Message}");
            }
            finally { window.Close(); }
        }
    }

    private static void Inspect(FrameworkElement content, string tag, string language, StringBuilder report)
    {
        foreach (var block in Descendants(content).OfType<TextBlock>())
        {
            if (block.ActualWidth <= 0 || block.ActualHeight <= 0 || !IsShown(block, content)) continue;
            var text = block.Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (language == "en-US" && text.Any(c => c is >= '一' and <= '鿿'))
                report.AppendLine($"[{tag}] CJK: {text.Replace("\n", " / ")}");
            if (block.Foreground is SolidColorBrush { Color: var fore } && Background(block) is { } back &&
                block.Opacity * fore.A / 255d > 0.6 && Contrast(fore, back) < 3)
                report.AppendLine($"[{tag}] LOW CONTRAST {Contrast(fore, back):0.0} ({fore} on {back}): {text.Replace("\n", " / ")}");
            if (block.TextWrapping == TextWrapping.NoWrap)
            {
                var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, block.FlowDirection,
                    new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, Brushes.Black, 1);
                if (formatted.Width > block.ActualWidth + 0.5)
                    report.AppendLine($"[{tag}] CLIPPED ({formatted.Width:0.0} > {block.ActualWidth:0.0}): {text.Replace("\n", " / ")}");
            }
            if (VisualTreeHelper.GetParent(block) is FrameworkElement parent && parent.ActualWidth > 0)
            {
                var bounds = block.TransformToAncestor(parent).TransformBounds(new Rect(block.RenderSize));
                if (bounds.Right > parent.ActualWidth + 0.5 || bounds.Left < -0.5)
                    report.AppendLine($"[{tag}] OVERFLOW parent {parent.GetType().Name} ({bounds.Right:0.0} > {parent.ActualWidth:0.0}): {text.Replace("\n", " / ")}");
            }
        }
    }

    private static Color? Background(DependencyObject element)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            var brush = current switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                _ => null
            };
            if (brush is SolidColorBrush { Color.A: > 200 } solid) return solid.Color;
        }
        return null;
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value) { var c = value / 255d; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static bool IsShown(DependencyObject element, DependencyObject stop)
    {
        for (var current = element; current is not null && current != stop; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Save(Visual visual, Size size, string path, Brush? background)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * 2), (int)Math.Ceiling(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
        if (background is null) bitmap.Render(visual);
        else
        {
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(background, null, new Rect(size));
                context.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(size));
            }
            bitmap.Render(drawing);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Audit render timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class Settings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    // Made-up readings so the report box and its buttons show in the settings render.
    private sealed class AuditGpuOutput : IGpuOutputModeController
    {
        public ValueTask<GpuOutputModeState?> ReadStateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<GpuOutputModeState?>(
                new(GpuOutputMode.Discrete, new(true, true, true), PanelOnDiscreteGpu: true));

        public ValueTask<ControlResult> SetModeAsync(GpuOutputMode mode, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "audit"));
    }

    private sealed class SampleReportSource : IDiagnosticReportSource
    {
        public Task<DiagnosticSystemFacts> ReadAsync(DiagnosticReportDetail detail, CancellationToken cancellationToken) =>
            Task.FromResult(new DiagnosticSystemFacts(
                new("MECHREVO", "YAOSHI16 Ultra", "YAOSHI", "MRO24", "N.1.08MRO24", "1.8", "Intel(R) Core(TM) Ultra 9 275HX", "10.0.26300.0"),
                "平衡", true, [new("NVIDIA GeForce RTX 5090 Laptop GPU", "621.14", "150", "95", "175")], null,
                ["2026-11-19T10:00:00+08:00 gcu-connection: 连接失败"], DiagnosticLogState.Read, [], null));
    }

    // Only listed, never closed: the audit does not click the pill.
    private sealed class RunningOfficialTray : IOfficialFrontendProcesses
    {
        public OfficialFrontendSnapshot Find() => new([new(20336, "SystrayComponent")]);
        public OfficialFrontendCloseOutcome Close(OfficialFrontendProcess process, Func<bool> mayClose) => OfficialFrontendCloseOutcome.Failed;
    }

    private sealed class Startup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }

    private sealed class FakeChannel : IGcuQuickControlsChannel
    {
        private const string Lightbar = """{"powerStatus":"On","type":"MEZone_Lighbar4","effect":"Single","light":3,"speed":3,"direction":"0","R":0,"G":176,"B":255}""";
        public ValueTask<string> ReadSettingStatusAsync(CancellationToken token) =>
            ValueTask.FromResult("""{"WinKey":"WINKEY_UNLOCK","FnKey":"FNKEY_UNLOCK","OSD":"OSD_HIDDEN_OFF","CopilotKey":"COPILOTKEY_UNLOCK","UsbCharger":true,"AcRecoverySwitch_Support":true,"AcRecoverySwitch_Status":true,"DeepSleepSwitch":true,"DeepSleepTime":30,"CloseTimer":120}""");
        public ValueTask<string> ReadDeviceSwitchStatusAsync(CancellationToken token) =>
            ValueTask.FromResult("""{"WIFIEnable":true,"BluetoothEnable":true,"TouchPadEnable":true,"CameraEnable":true}""");
        public ValueTask<string> ReadKeyboardStatusAsync(CancellationToken token) =>
            ValueTask.FromResult("""{"powerStatus":"On","type":"PerKey","effect":"Single","light":3,"speed":2,"direction":"0","R":0,"G":180,"B":255}""");
        public ValueTask<string> ReadLightingStatusAsync(LightingZone zone, CancellationToken token) => zone switch
        {
            LightingZone.Keyboard => ReadKeyboardStatusAsync(token),
            LightingZone.LiquidCooler => ReadLiquidCoolingAsync(token),
            _ => ValueTask.FromResult(Lightbar)
        };
        public ValueTask<string> ReadBatteryProtectionAsync(CancellationToken token) =>
            ValueTask.FromResult("{\"HealthProtectionStatus\":2,\"BatteryPercent\":70}");
        public ValueTask<string> ReadLiquidCoolingAsync(CancellationToken token) =>
            ValueTask.FromResult("""{"connected":true,"LCLED_Mode":0,"LCFanLED_Mode":0,"LCLED_R":0,"LCLED_G":176,"LCLED_B":255}""");
        public ValueTask<int?> ReadBatteryChargeLimitAsync(CancellationToken token) => ValueTask.FromResult<int?>(80);
        public ValueTask WriteSettingAsync(string payload, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteKeyboardAsync(string payload, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteLightingAsync(LightingZone zone, string payload, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask<string> WriteLightingAndReadStatusAsync(LightingZone zone, string payload, CancellationToken token) => ReadLightingStatusAsync(zone, token);
        public ValueTask WriteBatteryProtectionAsync(string payload, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteLiquidCoolingAsync(string payload, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask WriteBatteryChargeLimitAsync(string payload, CancellationToken token) => ValueTask.CompletedTask;
    }
}
