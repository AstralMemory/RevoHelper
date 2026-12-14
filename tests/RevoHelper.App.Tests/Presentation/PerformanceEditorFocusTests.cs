using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// The performance drawer's own event chain on a real MainWindow: a hidden handle that is never shown, and
// memory-only controllers, so nothing reaches the hardware or the screen.
[Collection("Display language")]
public sealed class PerformanceEditorFocusTests
{
    [Fact]
    public void LeavingAnUnchangedEditorForTheFrequencySwitch_WritesNothing_ButAnEditedOneApplies() => RunOnSta(() =>
    {
        var cpu = new Cpu();
        var frequency = new Frequency();
        var vm = CreateViewModel(cpu, frequency);
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            Load(window);
            var editor = Assert.IsType<TextBox>(window.FindName("PerformancePl1Editor"));
            var toggle = Assert.IsType<CheckBox>(window.FindName("ProcessorFrequencyLimitToggle"));
            Assert.True(vm.IsPerformanceApplyEnabled);
            Assert.Equal("45", editor.Text);
            Assert.False(vm.IsProcessorFrequencyLimitEnabled);
            Assert.Equal("不限", vm.ProcessorFrequencyLimitEditorText);

            // Into PL1, then a click on the frequency switch: the editor loses focus unchanged first, and the click
            // turns the switch on at "不限", which promises to write nothing.
            GiveFocus(editor, from: null);
            TakeFocus(editor, to: toggle);
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
            PumpFor(TimeSpan.FromMilliseconds(400));

            Assert.True(vm.IsProcessorFrequencyLimitEnabled);
            Assert.Contains("未写入任何设置", vm.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(0, cpu.Writes);
            Assert.Equal(0, frequency.Writes);
            Assert.Equal(0, frequency.Releases);

            // An editor left after a real edit still applies.
            GiveFocus(editor, from: toggle);
            editor.Text = "50";
            TakeFocus(editor, to: toggle);
            PumpFor(TimeSpan.FromMilliseconds(400));

            Assert.Equal(new CpuPolicy(50, 65, null), cpu.LastApplied);
            Assert.Equal(0, frequency.Writes);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AValueTheAppRefreshesWhileTheEditorHasFocus_IsNoEdit() => RunOnSta(() =>
    {
        var cpu = new Cpu();
        var frequency = new Frequency();
        var vm = CreateViewModel(cpu, frequency);
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            Load(window);
            var editor = Assert.IsType<TextBox>(window.FindName("PerformancePl1Editor"));
            var toggle = Assert.IsType<CheckBox>(window.FindName("ProcessorFrequencyLimitToggle"));
            GiveFocus(editor, from: null);

            // While PL1 has focus, a fresh read brings Custom 1's live PL in. The editor shows it; nobody typed.
            cpu.SetLive(new(60, 80, null));
            Wait(vm.InitializePerformancePolicyAsync(CancellationToken.None));
            Assert.Equal("60", editor.Text);

            // Then a click on the frequency switch, which turns it on at "不限".
            TakeFocus(editor, to: toggle);
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
            PumpFor(TimeSpan.FromMilliseconds(400));

            Assert.Contains("未写入任何设置", vm.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(0, cpu.Writes);
            Assert.Equal(0, frequency.Writes);
            Assert.Equal(0, frequency.Releases);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void EnterInTheFrequencyEditor_AppliesTheTypedValueOnce() => RunOnSta(() =>
    {
        var cpu = new Cpu();
        var frequency = new Frequency();
        var vm = CreateViewModel(cpu, frequency);
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            Load(window);
            vm.IsProcessorFrequencyLimitEnabled = true;
            var editor = Assert.IsType<TextBox>(window.FindName("ProcessorFrequencyLimitEditor"));

            // This editor hands its text over on focus loss, and clearing keyboard focus is not one: Enter does it.
            GiveFocus(editor, from: null);
            editor.Text = "3600";
            var source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("No window source.");
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            TakeFocus(editor, to: null);
            PumpFor(TimeSpan.FromMilliseconds(400));

            Assert.Equal(3600, vm.SelectedMaximumProcessorFrequencyMhz);
            Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.Current);
            // Applied by Enter alone: the focus loss after it had nothing new.
            Assert.Equal(1, frequency.Writes);
        }
        finally { window.Close(); }
    });

    private static MainWindowViewModel CreateViewModel(Cpu cpu, Frequency frequency)
    {
        var vm = new MainWindowViewModel(
            HomeDashboardFactory.Create(new MachineIdentity("MECHREVO", "offline", "offline", "CPU", ""), []),
            new ApplicationSettings(), new MemorySettings(), new NoStartup(),
            cpuPolicyController: cpu,
            boostController: new Boost(),
            platformModeController: new Platform(),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        Wait(vm.InitializePlatformModeAsync(CancellationToken.None));
        Wait(vm.InitializePerformancePolicyAsync(CancellationToken.None));
        return vm;
    }

    // The focus events WPF raises on a click elsewhere, without moving real keyboard focus on this machine.
    private static void GiveFocus(TextBox editor, IInputElement? from) =>
        editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, from, editor)
        {
            RoutedEvent = Keyboard.GotKeyboardFocusEvent
        });

    private static void TakeFocus(TextBox editor, IInputElement? to) =>
        editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, editor, to)
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent
        });

    private static void Load(Window window)
    {
        // A handle made without showing the window has no root yet, so nothing would ever load. Giving it the window
        // as its root loads it as Show would, still hidden.
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())
            ?? throw new InvalidOperationException("No hidden window source.");
        source.RootVisual ??= window;
        for (var waited = 0; !window.IsLoaded && waited < 2000; waited += 20) PumpFor(TimeSpan.FromMilliseconds(20));
        Assert.True(window.IsLoaded, "The hidden window never loaded.");
        Assert.False(window.IsVisible);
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The hidden-window editor test timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class Cpu : ICpuPolicyController
    {
        public CpuPolicy Current { get; private set; } = new(45, 65, null);
        public CpuPolicy? LastApplied { get; private set; }
        public int Writes { get; private set; }

        // A value set by the OEM, not by this app.
        public void SetLive(CpuPolicy policy) => Current = policy;

        public ValueTask<CpuPolicy?> ReadCpuPolicyAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<CpuPolicy?>(Current);

        public ValueTask<ControlResult> ApplyCpuPolicyAsync(CpuPolicy policy, CancellationToken cancellationToken)
        {
            Writes++;
            LastApplied = policy;
            Current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class Boost : IProcessorBoostController
    {
        private ProcessorBoostPolicy current = new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled);

        public ValueTask<ProcessorBoostPolicy> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(current);

        public ValueTask<ControlResult> ApplyAsync(ProcessorBoostPolicy policy, CancellationToken cancellationToken)
        {
            current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    // Custom 1, whose PL the OEM interface sets: the editors are live there.
    private sealed class Platform : IPlatformModeController
    {
        private PlatformModeSelection current = new(PlatformMode.Custom, 1);

        public ValueTask<PlatformModeSelection?> ReadPlatformModeAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<PlatformModeSelection?>(current);

        public ValueTask<ControlResult> SetPlatformModeAsync(PlatformModeSelection selection, CancellationToken cancellationToken)
        {
            current = selection;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class Frequency : IProcessorFrequencyLimitController
    {
        public ProcessorFrequencyLimitPolicy Current { get; private set; } = ProcessorFrequencyLimitPolicy.Uniform(0);
        public int Writes { get; private set; }
        public int Releases { get; private set; }

        public ValueTask<ProcessorFrequencyLimitPolicy> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(Current);

        public ValueTask<ControlResult> ApplyAsync(ProcessorFrequencyLimitPolicy policy, CancellationToken cancellationToken)
        {
            Writes++;
            Current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }

        public ValueTask<ControlResult> ReleaseOwnedAsync(CancellationToken cancellationToken)
        {
            Releases++;
            return ValueTask.FromResult(new ControlResult(true, "nothing held"));
        }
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
