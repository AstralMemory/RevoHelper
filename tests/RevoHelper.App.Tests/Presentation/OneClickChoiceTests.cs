using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Control.ExperimentalCharge;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// V1.1.1 S5: a refresh rate, a cooling strength, a charge limit and a device tile act on the click itself. WPF marks
// what was clicked at once, so after a refusal the mark has to go back to the state that is really in effect. These run
// on the real window behind a hidden handle that is never shown, with memory-only controllers.
[Collection("Display language")]
public sealed class OneClickChoiceTests
{
    [Fact]
    public void RefreshRate_OnlyAConfirmedClickMovesTheMark() => RunOnSta(() =>
    {
        var display = new Display { Refuse = true };
        var vm = CreateViewModel(display: display);
        var window = Open(vm, () => vm.OpenDisplayAsync(CancellationToken.None));
        try
        {
            var rates = Assert.IsType<ItemsControl>(window.FindName("DisplayRefreshRateChoices"));
            RadioButton Choice(int rate) => Descendants(rates).OfType<RadioButton>().Single(choice => (int)choice.DataContext == rate);
            int Marked() => (int)Assert.Single(Descendants(rates).OfType<RadioButton>(), choice => choice.IsChecked == true).DataContext;
            Assert.Equal(240, Marked());

            Click(Choice(60));
            Assert.Equal(1, display.Writes);
            Assert.Equal(240, Marked());
            Assert.Equal("显示驱动拒绝了这个刷新率", vm.DrawerNotice);

            display.Refuse = false;
            Click(Choice(60));
            Assert.Equal(2, display.Writes);
            Assert.Equal(60, Marked());
            Assert.False(vm.HasDrawerNotice);

            // The rate in effect again: saved as the Windows default once more, since it may have been a temporary one.
            Click(Choice(60));
            Assert.Equal(3, display.Writes);
            Assert.Equal(60, Marked());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CoolingStrength_OnlyAConfirmedClickMovesTheMark() => RunOnSta(() =>
    {
        var quick = QuickControls.Create();
        quick.Refuse = true;
        var vm = CreateViewModel(quick: quick);
        var window = Open(vm, () => vm.OpenLiquidCoolingAsync(CancellationToken.None));
        try
        {
            var strengths = Assert.IsType<UniformGrid>(window.FindName("LiquidCoolingStrategySection"));
            string Marked() => (string)Assert.Single(strengths.Children.OfType<RadioButton>(), choice => choice.IsChecked == true).Tag;
            Assert.True(strengths.IsEnabled);
            Assert.Equal("Balanced", Marked());

            var maximum = Assert.IsType<RadioButton>(window.FindName("LiquidCoolingMaximumChoice"));
            Click(maximum);
            Assert.Equal([LiquidCoolingFanMode.Maximum], quick.Strengths);
            Assert.Equal("Balanced", Marked());
            Assert.True(vm.HasDrawerNotice);

            quick.Refuse = false;
            Click(maximum);
            Assert.Equal([LiquidCoolingFanMode.Maximum, LiquidCoolingFanMode.Maximum], quick.Strengths);
            Assert.Equal("Maximum", Marked());
            Assert.False(vm.HasDrawerNotice);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DeviceTile_OnlyAConfirmedClickStaysOn() => RunOnSta(() =>
    {
        var quick = QuickControls.Create();
        quick.Refuse = true;
        var vm = CreateViewModel(quick: quick);
        var window = Open(vm, () => vm.OpenKeyboardControlsAsync(CancellationToken.None));
        try
        {
            var tile = Assert.IsType<CheckBox>(window.FindName("BluetoothControlTile"));
            var state = Assert.IsType<TextBlock>(tile.Template.FindName("StateText", tile));
            Assert.False(tile.IsChecked);
            Assert.Equal("已关闭", state.Text);

            Click(tile);
            Assert.Equal([(SystemToggleControl.Bluetooth, true)], quick.Toggles);
            Assert.False(tile.IsChecked);
            Assert.Equal("已关闭", state.Text);

            quick.Refuse = false;
            Click(tile);
            Assert.Equal(2, quick.Toggles.Count);
            Assert.True(tile.IsChecked);
            Assert.Equal("已开启", state.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ChargeLimit_AClickAppliesOnlyWhileLimitingIsOnAndIsNotTakenWhileRestoring() => RunOnSta(() =>
    {
        var charge = new Charge();
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var vm = CreateViewModel(experiments: experiments);
        var window = Open(vm, () => vm.OpenBatteryAsync(CancellationToken.None));
        try
        {
            var choices = new[] { "ChargeLimitSixty", "ChargeLimitEighty", "ChargeLimitHundred" }
                .Select(name => Assert.IsType<RadioButton>(window.FindName(name))).ToArray();
            string Marked() => Assert.Single(choices, choice => choice.IsChecked == true).Name;
            Assert.Equal("ChargeLimitEighty", Marked());

            // Off: the click only chooses the limit for later.
            Click(choices[0]);
            Assert.Equal("ChargeLimitSixty", Marked());
            Assert.Empty(charge.Enabled);

            // On: a click on another limit changes it.
            Wait(experiments.Charge.SetEnabledAsync(true));
            Assert.Equal([60], charge.Enabled);
            Click(choices[1]);
            Assert.Equal([60, 80], charge.Enabled);
            Assert.Equal("ChargeLimitEighty", Marked());

            // An unfinished restore: the choice is not taken, and the mark shows that.
            charge.Report(new(RecoveryPending: true));
            PumpFor(TimeSpan.FromMilliseconds(60));
            Click(choices[2]);
            Assert.Equal("ChargeLimitEighty", Marked());
            Assert.Equal([60, 80], charge.Enabled);
        }
        finally { window.Close(); }
    });

    private static MainWindowViewModel CreateViewModel(IDisplayController? display = null, QuickControls? quick = null,
        ExperimentalControlsViewModel? experiments = null) =>
        new(HomeDashboardFactory.Create(new MachineIdentity("MECHREVO", "offline", "offline", "CPU", ""), []),
            new ApplicationSettings(), new MemorySettings(), new NoStartup(),
            quickControlsController: quick is null ? null : (IQuickControlsController)(object)quick,
            displayController: display, experiments: experiments, verificationDelay: (_, _) => Task.CompletedTask);

    private static MainWindow Open(MainWindowViewModel vm, Func<Task> page)
    {
        Wait(page());
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        // A handle made without showing the window has no root yet. Giving it the window as its root loads it as Show
        // would, still hidden.
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())
            ?? throw new InvalidOperationException("No hidden window source.");
        source.RootVisual ??= window;
        for (var waited = 0; !window.IsLoaded && waited < 2000; waited += 20) PumpFor(TimeSpan.FromMilliseconds(20));
        Assert.True(window.IsLoaded, "The hidden window never loaded.");
        Assert.False(window.IsVisible);
        // The choices of a list and the parts of a template exist only once they are laid out.
        var content = (UIElement)window.Content;
        content.Measure(new Size(940, WindowScaleGeometry.LogicalHeight));
        content.Arrange(new Rect(0, 0, 940, WindowScaleGeometry.LogicalHeight));
        content.UpdateLayout();
        PumpFor(TimeSpan.FromMilliseconds(60));
        return window;
    }

    // V1.1.1 S6: choosing the column layout makes the preview taller, and the rows below it move under the pointer. The
    // second half of a double click must not flip the switch that arrives there.
    [Fact]
    public void MonitorPage_TheSecondHalfOfADoubleClickOnlyCountsForTheSameControl() => RunOnSta(() =>
    {
        var vm = CreateViewModel();
        var window = Open(vm, () => { vm.OpenPerformanceMonitor(); return Task.CompletedTask; });
        try
        {
            bool Taken(UIElement target, int clicks)
            {
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(press, clicks);
                target.RaiseEvent(press);
                return !press.Handled;
            }
            var column = Assert.IsType<RadioButton>(window.FindName("MonitorVerticalLayout"));
            var toggle = Assert.IsType<CheckBox>(window.FindName("MonitorTopmostToggle"));
            Assert.True(Taken(column, 1));
            Assert.False(Taken(toggle, 2));
            // Two quick clicks on one switch are both meant.
            Assert.True(Taken(toggle, 1));
            Assert.True(Taken(toggle, 2));
        }
        finally { window.Close(); }
    });

    // V1.1.1 S6: an entry shows its icon and title; what its page is set to appears under the pointer. The captions of the
    // mode cards were hidden the same way for one snapshot; the user found the cards empty, so they always show again.
    [Fact]
    public void EntryStates_AppearOnlyWhileThePointerIsOnTheEntry() => RunOnSta(() =>
    {
        var vm = CreateViewModel();
        var window = Open(vm, () => Task.CompletedTask);
        try
        {
            var office = Assert.IsType<RadioButton>(window.FindName("OfficeProfileRadio"));
            Assert.Equal(0.94, Assert.IsType<TextBlock>(office.Template.FindName("ProfileDescription", office)).Opacity, 3);

            var entry = Assert.IsType<Button>(window.FindName("DisplayColorQuickEntry"));
            var line = Assert.IsType<TextBlock>(window.FindName("DisplayColorQuickSubtitle"));
            var icon = Assert.IsType<Border>(window.FindName("DisplayQuickIconTile"));
            Rect Place(FrameworkElement element) => element.TransformToAncestor(entry).TransformBounds(new Rect(element.RenderSize));
            Assert.Equal(0, line.Opacity);
            var rest = Place(icon).Top;

            PointAt(entry, true);
            Assert.Equal(1, line.Opacity, 3);
            Assert.Equal(-4, Place(icon).Top - rest, 1);
            // The lower entry still holds all three with a little room at both edges.
            Assert.True(Place(icon).Top >= 4 && Place(line).Bottom <= entry.ActualHeight - 3,
                $"Icon from {Place(icon).Top:0.0}, state to {Place(line).Bottom:0.0} of {entry.ActualHeight:0}.");

            PointAt(entry, false);
            Assert.Equal(0, line.Opacity, 3);
            Assert.Equal(rest, Place(icon).Top, 1);
        }
        finally { window.Close(); }
    });

    // What a mouse click or the space bar runs: it marks the button and then raises Click.
    private static void Click(ButtonBase button)
    {
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, null);
        PumpFor(TimeSpan.FromMilliseconds(250));
    }

    // Marks the pointer as on or off an element, then lets the short fade finish.
    private static void PointAt(UIElement element, bool over)
    {
        var key = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        element.SetValue(key, over);
        PumpFor(TimeSpan.FromMilliseconds(400));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Wait(Task task)
    {
        for (var waited = 0; !task.IsCompleted && waited < 5000; waited += 20) PumpFor(TimeSpan.FromMilliseconds(20));
        task.GetAwaiter().GetResult();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Continuations come back to this thread, as they do on the app's own.
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            catch (Exception exception) { failure = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The hidden-window click test timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class Display : IDisplayController
    {
        private DisplaySnapshot snapshot = new("DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240, 300]);
        public bool Refuse { get; set; }
        public int Writes { get; private set; }

        public ValueTask<DisplaySnapshot> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(snapshot);

        public ValueTask<ControlResult> SetRefreshRateAsync(int refreshRateHz, CancellationToken cancellationToken)
        {
            Writes++;
            if (Refuse) return ValueTask.FromResult(ControlResult.Rejected("显示驱动拒绝了这个刷新率"));
            snapshot = snapshot with { CurrentRefreshRateHz = refreshRateHz };
            return ValueTask.FromResult(new ControlResult(true, "刷新率已回读"));
        }

        public ValueTask<ControlResult> SetTemporaryRefreshRateAsync(int refreshRateHz, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No automatic refresh rate in this test.");

        public ValueTask<ControlResult> RestoreTemporaryRefreshRateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "nothing held"));
    }

    /// <summary>Answers only what these pages read and send; any other write fails the test.</summary>
    public class QuickControls : DispatchProxy
    {
        private LiquidCoolingFanMode strength = LiquidCoolingFanMode.Balanced;
        private bool bluetooth;
        public bool Refuse { get; set; }
        public KeyboardLightingState? KeyboardLighting { get; set; }
        public List<LiquidCoolingFanMode> Strengths { get; } = [];
        public List<(SystemToggleControl Control, bool Enabled)> Toggles { get; } = [];

        public static QuickControls Create() => (QuickControls)(object)Create<IQuickControlsController, QuickControls>();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IQuickControlsController.ReadLiquidCoolingAsync):
                    return ValueTask.FromResult<LiquidCoolingState?>(new(true, "Connected", strength, LiquidCoolingPumpMode.Maximum, 60, 90,
                        [new LiquidCoolingDevice("LCT22002")], "LCT22002", "v2.0.0.4", true, false, true));
                case nameof(IQuickControlsController.ReadLiquidCoolingLinkAsync):
                    return Task.FromResult<bool?>(true);
                case nameof(IQuickControlsController.SetLiquidCoolingFanAsync):
                    Strengths.Add((LiquidCoolingFanMode)args![0]!);
                    if (!Refuse) strength = (LiquidCoolingFanMode)args[0]!;
                    return ValueTask.FromResult(Answer());
                case nameof(IQuickControlsController.ReadSystemTogglesAsync):
                    return ValueTask.FromResult<SystemToggleState?>(new(true, bluetooth, true, true, true));
                case nameof(IQuickControlsController.SetSystemToggleAsync):
                    Toggles.Add(((SystemToggleControl)args![0]!, (bool)args[1]!));
                    if (!Refuse) bluetooth = (bool)args[1]!;
                    return ValueTask.FromResult(Answer());
                case nameof(IQuickControlsController.ReadShortcutsAsync):
                    return ValueTask.FromResult<ShortcutState?>(new(true, true, true));
                case nameof(IQuickControlsController.ReadKeyboardLightingAsync):
                    return ValueTask.FromResult(KeyboardLighting);
                case nameof(IQuickControlsController.ReadPowerSettingsAsync):
                    return ValueTask.FromResult<PowerSettingsState?>(new(false, false, null, true, false, 30, 80));
                case nameof(IQuickControlsController.ReadBatteryProtectionAsync):
                    return ValueTask.FromResult<BatteryProtectionState?>(new(BatteryProtectionMode.Performance, 98));
                default:
                    throw new InvalidOperationException($"Unexpected {method.Name}.");
            }
        }

        private ControlResult Answer() => Refuse ? ControlResult.Rejected("写入后未得到目标状态回读") : new ControlResult(true, "已回读确认");
    }

    internal sealed class Charge : IExperimentalChargeController
    {
        public List<int> Enabled { get; } = [];
        public ExperimentalChargeStatus Status { get; private set; } = new();
        public event EventHandler? StatusChanged;

        public void Report(ExperimentalChargeStatus status)
        {
            Status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task EnableAsync(int limitPercent, CancellationToken cancellationToken = default)
        {
            Enabled.Add(limitPercent);
            Report(new(Enabled: true, LimitPercent: limitPercent));
            return Task.CompletedTask;
        }

        public Task StopAsync(string reason, CancellationToken cancellationToken = default)
        {
            Report(new());
            return Task.CompletedTask;
        }

        public Task RecoverAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RequestStop(string reason) { }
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
