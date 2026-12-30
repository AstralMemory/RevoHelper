using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Documents;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;
using Forms = System.Windows.Forms;

namespace RevoHelper.App.Tests.Presentation;

// V1.1.1 S5: the texts that say what is set now: the line under each home entry, the header every page shares, the
// readings of the device table, and the cooler's short name. Plus the tray menu's colors.
[Collection("Display language")]
public sealed class PageStateTextTests
{
    [Theory]
    [InlineData("34%", 34d)]
    [InlineData("63°C", 63d)]
    [InlineData("P 3292 MHz", 3292d)]
    [InlineData("1.05 V", 1.05)]
    [InlineData("-5 W", -5d)]
    [InlineData("N/A", null)]
    [InlineData("—", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("24 核 · 24 线程", null)]
    public void Reading_GivesItsNumberOrNothing(string? reading, double? number) => Assert.Equal(number, ReadingText.Number(reading));

    // V1.1.1 S7: each device has its own limit; how it is chosen is tested with the dashboard factory.
    [Theory]
    [InlineData("89°C", 90, false)]
    [InlineData("90°C", 90, true)]
    [InlineData("104 °C", 90, true)]
    [InlineData("79°C", 80, false)]
    [InlineData("80°C", 80, true)]
    [InlineData("N/A", 80, false)]
    [InlineData("", 80, false)]
    public void Device_IsHotFromItsOwnLimit(string reading, double limit, bool hot)
    {
        var device = new DeviceStatus(DeviceKind.Cpu, "CPU", "CPU", "", "10%", reading, "20W", "3000MHz") { HotFromCelsius = limit };
        Assert.Equal(hot, new HotReadingConverter().Convert(device, typeof(bool), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Reading_IsDrawnAsLetterNumberAndUnitAndAlwaysReadsTheSame() => RunOnSta(() =>
    {
        var text = new TextBlock();
        string[] Parts() => text.Inlines.OfType<Run>().Select(run => run.Text).ToArray();
        ReadingText.SetValue(text, "P 3292 MHz");
        Assert.Equal(["P ", "3292", " MHz"], Parts());
        var runs = text.Inlines.ToArray();

        // A new reading every second: the same three runs, only with new text.
        ReadingText.SetValue(text, "34%");
        Assert.Equal(["", "34", " %"], Parts());
        ReadingText.SetValue(text, "N/A");
        Assert.Equal(["", "N/A", ""], Parts());
        ReadingText.SetValue(text, null);
        Assert.Equal(["", "", ""], Parts());
        Assert.Equal(runs, text.Inlines);
    });

    [Theory]
    [InlineData("BluetoothLE#BluetoothLE00:11:22:33:44:55-66:77:88:99:aa:bb", "水冷箱 · 尾号 99:AA:BB")]
    [InlineData("CoolingSystem LCT22002 (59:05)", "CoolingSystem LCT22002 (59:05)")]
    [InlineData("BluetoothLE#broken-66:77:88:99:aa", "BluetoothLE#broken-66:77:88:99:aa")]
    [InlineData("66:77:88:99:zz:bb", "66:77:88:99:zz:bb")]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void CoolerName_IsTheEndOfItsAddressAndOtherIdsStayWhole(string? id, string? name) => Assert.Equal(name, LiquidCoolerName.For(id));

    [Fact]
    public async Task HomeEntries_SayWhatThePageIsForUntilItsStateHasBeenRead()
    {
        var quick = OneClickChoiceTests.QuickControls.Create();
        var gpu = new GpuOutput();
        var vm = CreateViewModel(quick, gpu, new Display());
        try
        {
            Assert.Equal(
                [vm.UiCopy.GpuOutputSubtitle, vm.UiCopy.LightingSubtitle, vm.UiCopy.LiquidCoolingSubtitle, vm.UiCopy.KeyboardSubtitle, vm.UiCopy.BatterySubtitle, vm.UiCopy.DisplaySubtitle, vm.UiCopy.OtherSubtitle],
                States(vm));

            await vm.InitializeGpuOutputModeAsync(CancellationToken.None);
            await vm.OpenKeyboardControlsAsync(CancellationToken.None);
            await vm.OpenLiquidCoolingAsync(CancellationToken.None);
            await vm.RefreshHomeDisplayRateAsync();
            Assert.Equal("混合输出", vm.HomeGpuOutputState);
            Assert.Equal("Win 键可用", vm.HomeKeyboardState);
            Assert.Equal("已连接", vm.HomeLiquidCoolingState);
            Assert.Equal("240 Hz", vm.HomeDisplayState);

            // A mode that waits for the restart is not called the current one.
            gpu.State = gpu.State with { Mode = GpuOutputMode.Discrete, PanelOnDiscreteGpu = false };
            await vm.InitializeGpuOutputModeAsync(CancellationToken.None);
            Assert.Equal("重启后生效", vm.HomeGpuOutputState);

            vm.SelectedUiLanguageCode = "en-US";
            Assert.All(States(vm), state => Assert.DoesNotMatch(new Regex(@"\p{IsCJKUnifiedIdeographs}"), state));
        }
        finally { UiLanguageService.Current.SetLanguage("zh-CN"); }
    }

    [Fact]
    public async Task PageHeader_KeepsQuietUntilSomethingNeedsTheUser()
    {
        var quick = OneClickChoiceTests.QuickControls.Create();
        var vm = CreateViewModel(quick, new GpuOutput(), new Display());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, change) => changed.Add(change.PropertyName);

        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal((true, false, ""), (vm.DrawerShowsReadyDot, vm.HasDrawerNotice, vm.DrawerNotice));
        Assert.Equal("已连接", vm.DrawerSubtitle.Replace("状态：", ""));

        // Refused: the reason stands in the notice, the line under the title goes on naming the connection.
        quick.Refuse = true;
        changed.Clear();
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Maximum, CancellationToken.None);
        Assert.Equal("写入后未得到目标状态回读", vm.DrawerNotice);
        Assert.Equal((false, true), (vm.DrawerShowsReadyDot, vm.HasDrawerNotice));
        Assert.Contains("已连接", vm.DrawerSubtitle, StringComparison.Ordinal);
        Assert.Contains(nameof(vm.DrawerNotice), changed);
        Assert.Contains(nameof(vm.HasDrawerNotice), changed);

        // Done: the notice goes, and the line says what was done.
        quick.Refuse = false;
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Maximum, CancellationToken.None);
        Assert.False(vm.HasDrawerNotice);

        // Another page has a header of its own.
        quick.Refuse = true;
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Quiet, CancellationToken.None);
        Assert.True(vm.HasDrawerNotice);
        vm.OpenSettings();
        Assert.False(vm.HasDrawerNotice);
        Assert.False(vm.DrawerShowsReadyDot);
    }

    [Fact]
    public void FanCurveMark_FollowsTheTemperatureOfTheShownFansDevice()
    {
        var vm = CreateViewModel(OneClickChoiceTests.QuickControls.Create(), new GpuOutput(), new Display());
        Assert.Null(vm.FanCurveTemperature);
        vm.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
        [
            new DeviceTelemetry(DeviceKind.Cpu, "Core Ultra 9 275HX", 34, 63, 45, 3292),
            new DeviceTelemetry(DeviceKind.DiscreteGpu, "GeForce RTX 5090 Laptop GPU", 24, 57, 73, 1957)
        ]));
        Assert.Equal(63, vm.FanCurveTemperature);
        vm.SelectFanChannel(false);
        Assert.Equal(57, vm.FanCurveTemperature);
    }

    [Theory]
    [InlineData(AppTheme.Light, "SurfaceBrush", "office")]
    [InlineData(AppTheme.Light, "SurfaceBrush", "balanced")]
    [InlineData(AppTheme.Dark, "RaisedBrush", "turbo")]
    [InlineData(AppTheme.Dark, "RaisedBrush", "custom")]
    public void TrayMenu_FillsTheProfileInUseInTheWindowsColors(string theme, string background, string profile) => RunOnSta(() =>
    {
        // Drawn to a picture: no icon is put in the real tray and nothing opens.
        using var menu = new Forms.ContextMenuStrip { Renderer = new TrayMenuRenderer(theme, profile) };
        var current = new Forms.ToolStripMenuItem(profile) { Checked = true };
        var other = new Forms.ToolStripMenuItem("办公模式");
        menu.Items.AddRange(new Forms.ToolStripItem[] { other, current });
        menu.CreateControl();
        menu.PerformLayout();
        menu.Size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        using var picture = new System.Drawing.Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(picture, new System.Drawing.Rectangle(System.Drawing.Point.Empty, menu.Size));
        // Just before the end of each row, where no text is.
        System.Drawing.Color At(Forms.ToolStripItem item) => picture.GetPixel(item.Bounds.Right - 12, item.Bounds.Top + item.Bounds.Height / 2);
        System.Drawing.Color Shade(string key) => System.Drawing.ColorTranslator.FromHtml(AppTheme.ColorOf(key, theme, profile));
        Assert.Equal(Shade(background).ToArgb(), At(other).ToArgb());
        Assert.Equal(Shade("AccentSoftBrush").ToArgb(), At(current).ToArgb());
        // Still a checked item, which is what a screen reader reads.
        Assert.True(current.Checked);
        Assert.True(current.AccessibilityObject.State.HasFlag(Forms.AccessibleStates.Checked));
    });

    private static string[] States(MainWindowViewModel vm) =>
        [vm.HomeGpuOutputState, vm.HomeLightingState, vm.HomeLiquidCoolingState, vm.HomeKeyboardState, vm.HomeBatteryState, vm.HomeDisplayState, vm.HomeOtherState];

    private static MainWindowViewModel CreateViewModel(OneClickChoiceTests.QuickControls quick, IGpuOutputModeController gpu, IDisplayController display) =>
        new(HomeDashboardFactory.Create(new MachineIdentity("MECHREVO", "offline", "offline", "Core Ultra 9 275HX", ""), ["NVIDIA GeForce RTX 5090 Laptop GPU"]),
            new ApplicationSettings(), new MemorySettings(), new NoStartup(),
            gpuOutputModeController: gpu, quickControlsController: (IQuickControlsController)(object)quick, displayController: display,
            verificationDelay: (_, _) => Task.CompletedTask);

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Offline text check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class GpuOutput : IGpuOutputModeController
    {
        public GpuOutputModeState State { get; set; } = new(GpuOutputMode.Hybrid, new(true, true, true), false);
        public ValueTask<GpuOutputModeState?> ReadStateAsync(CancellationToken cancellationToken) => ValueTask.FromResult<GpuOutputModeState?>(State);
        public ValueTask<ControlResult> SetModeAsync(GpuOutputMode mode, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No GPU output changes in this test.");
    }

    private sealed class Display : IDisplayController
    {
        public ValueTask<DisplaySnapshot> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new DisplaySnapshot("DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240]));
        public ValueTask<ControlResult> SetRefreshRateAsync(int refreshRateHz, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Reading the home page never changes the refresh rate.");
        public ValueTask<ControlResult> SetTemporaryRefreshRateAsync(int refreshRateHz, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Reading the home page never changes the refresh rate.");
        public ValueTask<ControlResult> RestoreTemporaryRefreshRateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "nothing held"));
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in this test.");
    }
}
