using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Presentation;

// V1.1.1 S7: Office mode once nobody has touched the mouse or keyboard for five minutes and the machine is idle.
// Everything here is simulated: the samples, the input, the clock and the mode controller.
public sealed partial class MainWindowViewModelTests
{
    private sealed class Absence
    {
        public static readonly DateTimeOffset Start = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
        public RecordingPlatformModeController Platform { get; }
        public RecordingSettingsStore Store { get; } = new();
        public MainWindowViewModel Vm { get; }
        public RecordingBoostController Boost { get; } = new(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        public bool ScreenFilled { get; set; }
        /// <summary>The second the mouse was last moved.</summary>
        public double LastInput { get; set; }
        public double Now { get; private set; }

        /// <param name="schedule">With the processor's controls too, as on a real machine: a switch then goes through the
        /// scheduler, which reads everything before it writes.</param>
        public Absence(PlatformMode mode, bool on = true, bool reject = false, bool schedule = false)
        {
            Platform = new(new(mode, mode is PlatformMode.Custom ? 2 : 0)) { RejectApply = reject };
            Vm = new(CreateDashboard(), new ApplicationSettings { OfficeWhenIdle = on }, Store, new RecordingStartupRegistration(),
                platformModeController: Platform, verificationDelay: (_, _) => Task.CompletedTask,
                cpuPolicyController: schedule ? new RecordingCpuPolicyController(new(45, 45, null)) : null,
                boostController: schedule ? Boost : null,
                frequencyLimitController: schedule ? new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)) : null,
                utcNow: () => Start.AddSeconds(Now), clickClock: () => (long)(Now * 1000),
                sinceLastInput: () => TimeSpan.FromSeconds(Now - LastInput), isScreenFilled: () => ScreenFilled);
        }

        /// <summary>Lets time pass with a sample every second, as the telemetry pump does. Returns the seconds at which
        /// a switch was due and asked for.</summary>
        public async Task<List<double>> PassAsync(int seconds, double cpuPercent = 5)
        {
            var due = new List<double>();
            for (var end = Now + seconds; Now < end;)
            {
                if (!Sample(cpuPercent)) continue;
                due.Add(Now);
                await Vm.SwitchToOfficeWhenIdleAsync();
            }
            return due;
        }

        /// <summary>One second and its sample. True when a switch is due.</summary>
        public bool Sample(double cpuPercent = 5)
        {
            Now++;
            return Vm.IsOfficeDue(new HardwareTelemetrySnapshot(Start.AddSeconds(Now),
                [new(DeviceKind.Cpu, "CPU", cpuPercent, 45, 14, 2600), new(DeviceKind.DiscreteGpu, "GPU", 31, 43, 18, 442)]));
        }

        /// <summary>Time without a sample, as after a sensor failure.</summary>
        public void Wait(double seconds) => Now += seconds;
    }

    /// <summary>A switch that is due and held at a read of the mode, before anything was sent: at its own read, the
    /// first, or at the scheduler's, the third and last before the first command.</summary>
    private static async Task<(Absence Absence, Task Switch, TaskCompletionSource<PlatformModeSelection?> Read)> HeldSwitchAsync(int heldRead = 1)
    {
        var absence = new Absence(PlatformMode.Balanced, schedule: heldRead > 1);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        for (var second = 0; second < 300; second++) Assert.False(absence.Sample());
        Assert.True(absence.Sample());
        var read = new TaskCompletionSource<PlatformModeSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        absence.Platform.ReadOverride = _ => ++reads == heldRead ? read.Task : Task.FromResult(absence.Platform.Current);
        var switching = absence.Vm.SwitchToOfficeWhenIdleAsync();
        Assert.True(SpinWait.SpinUntil(() => reads == heldRead, TimeSpan.FromSeconds(10)));
        Assert.False(switching.IsCompleted);
        Assert.Equal(0, absence.Platform.ApplyCalls);
        return (absence, switching, read);
    }

    private static async Task ReleaseAsync(Absence absence, Task switching, TaskCompletionSource<PlatformModeSelection?> read)
    {
        absence.Platform.ReadOverride = null;
        read.SetResult(absence.Platform.Current);
        await switching.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("mouse", 1)]
    [InlineData("mouse", 3)]
    [InlineData("switched off", 1)]
    [InlineData("switched off", 3)]
    [InlineData("busy", 1)]
    [InlineData("busy", 3)]
    [InlineData("full screen", 1)]
    [InlineData("full screen", 3)]
    [InlineData("no samples", 1)]
    [InlineData("no samples", 3)]
    public async Task OfficeWhenIdle_IsWithdrawnWhenItsReasonEndsBeforeTheFirstCommand(string end, int heldRead)
    {
        var before = new Absence(PlatformMode.Balanced).Vm.StatusMessage;
        var (absence, switching, read) = await HeldSwitchAsync(heldRead);
        Assert.NotEqual(before, absence.Vm.StatusMessage);
        switch (end)
        {
            case "mouse": absence.LastInput = absence.Now; break;
            case "switched off": absence.Vm.OfficeWhenIdle = false; break;
            case "busy": Assert.False(absence.Sample(cpuPercent: 98)); break;
            case "full screen": absence.ScreenFilled = true; Assert.False(absence.Sample()); break;
            case "no samples": absence.Wait(6); break;
        }
        await ReleaseAsync(absence, switching, read);

        Assert.Equal(0, absence.Platform.ApplyCalls);
        Assert.Equal("balanced", absence.Vm.SelectedProfileId);
        Assert.Empty(absence.Boost.AppliedPolicies);
        // Nothing happened, so nothing is reported either: the line says what it said before.
        Assert.False(absence.Vm.HasOfficeWhenIdleResult);
        Assert.Equal(before, absence.Vm.StatusMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task OfficeWhenIdle_StillSwitchesWhenNothingChangedDuringTheRead(int heldRead)
    {
        var (absence, switching, read) = await HeldSwitchAsync(heldRead);
        Assert.False(absence.Sample());   // The samples go on; the switch already under way is not asked for twice.
        await ReleaseAsync(absence, switching, read);

        Assert.Equal(1, absence.Platform.ApplyCalls);
        Assert.Equal("office", absence.Vm.SelectedProfileId);
        Assert.Contains("已自动切到办公模式，原来是平衡模式。", absence.Vm.OfficeWhenIdleResult);
    }

    [Theory]
    [InlineData(true, 1)]    // Its report came in while the switch was being prepared.
    [InlineData(true, 3)]
    [InlineData(false, 1)]   // Only the read shows it.
    [InlineData(false, 3)]
    public async Task OfficeWhenIdle_GivesWayToAModeChosenElsewhereMeanwhile(bool reported, int heldRead)
    {
        var (absence, switching, read) = await HeldSwitchAsync(heldRead);
        absence.Platform.SetExternal(new(PlatformMode.TurboHigh));
        if (reported) await absence.Vm.ObservePlatformModeAsync(new(PlatformMode.TurboHigh), CancellationToken.None);
        await ReleaseAsync(absence, switching, read);

        Assert.Equal(0, absence.Platform.ApplyCalls);
        Assert.Equal("turbo", absence.Vm.SelectedProfileId);
        // Somebody chose it, so this absence is over for the automatic switch.
        Assert.Empty(await absence.PassAsync(1200));
        Assert.Equal(0, absence.Platform.ApplyCalls);
    }

    [Fact]
    public async Task OfficeWhenIdle_AfterAWithdrawalAsksAgainOnceTheMachineIsStillIdle()
    {
        var (absence, switching, read) = await HeldSwitchAsync();
        Assert.False(absence.Sample(cpuPercent: 98));
        await ReleaseAsync(absence, switching, read);
        Assert.Equal(0, absence.Platform.ApplyCalls);
        var withdrawn = absence.Now;

        await absence.PassAsync(29);
        Assert.Equal(0, absence.Platform.ApplyCalls);   // Not every second: a service that does not answer would be asked without end.
        await absence.PassAsync(5);
        Assert.Equal(1, absence.Platform.ApplyCalls);
        Assert.InRange(absence.Now - withdrawn, 30, 34);
        Assert.Equal("office", absence.Vm.SelectedProfileId);
    }

    [Fact]
    public async Task OfficeWhenIdle_AClickMeanwhileDecides()
    {
        var (absence, switching, read) = await HeldSwitchAsync();
        absence.LastInput = absence.Now;
        var click = absence.Vm.ApplyPlatformProfileAsync("turbo", CancellationToken.None);
        await ReleaseAsync(absence, switching, read);
        Assert.True(await click.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal("turbo", absence.Vm.SelectedProfileId);
        Assert.NotEqual(PlatformMode.Office, absence.Platform.LastApplied?.Mode);
        Assert.False(absence.Vm.HasOfficeWhenIdleResult);
    }

    [Fact]
    public async Task OfficeWhenIdle_IsOffUntilTheUserTurnsItOn_AndIsSaved()
    {
        var absence = new Absence(PlatformMode.TurboHigh, on: false);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        Assert.False(new ApplicationSettings().OfficeWhenIdle);

        Assert.Empty(await absence.PassAsync(900));
        Assert.Equal(0, absence.Platform.ApplyCalls);

        absence.Vm.OfficeWhenIdle = true;
        Assert.True(absence.Store.LastSaved!.OfficeWhenIdle);
        // The five minutes of load samples start now, although the mouse has been still for longer.
        Assert.Equal([1201d], await absence.PassAsync(600));
        Assert.Equal(1, absence.Platform.ApplyCalls);
    }

    [Theory]
    [InlineData(PlatformMode.TurboHigh, "狂暴模式")]
    [InlineData(PlatformMode.Balanced, "平衡模式")]
    [InlineData(PlatformMode.Custom, "自定义模式 2")]
    public async Task OfficeWhenIdle_SwitchesOnceAfterFiveMinutes_AndSaysWhatItWas(PlatformMode mode, string before)
    {
        var absence = new Absence(mode);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);

        Assert.Equal([301d], await absence.PassAsync(1500));

        Assert.Equal(1, absence.Platform.ApplyCalls);
        Assert.Equal(new(PlatformMode.Office), absence.Platform.LastApplied);
        Assert.Equal("office", absence.Vm.SelectedProfileId);
        Assert.True(absence.Vm.HasOfficeWhenIdleResult);
        Assert.Equal($"{Absence.Start.AddSeconds(301).ToLocalTime():HH:mm} 已自动切到办公模式，原来是{before}。", absence.Vm.OfficeWhenIdleResult);
        Assert.Equal($"电脑空闲，已自动切到办公模式；原来是{before}。", absence.Vm.StatusMessage);
    }

    [Fact]
    public async Task OfficeWhenIdle_DoesNotSwitchBack_AndWorksAgainTheNextTimeTheMachineIsLeft()
    {
        var absence = new Absence(PlatformMode.TurboQuiet);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        await absence.PassAsync(400);
        Assert.Equal(1, absence.Platform.ApplyCalls);

        absence.LastInput = absence.Now;
        await absence.PassAsync(60);
        Assert.Equal(1, absence.Platform.ApplyCalls);

        // Back at work in another mode, then away again.
        Assert.True(await absence.Vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
        absence.LastInput = absence.Now;
        var due = Assert.Single(await absence.PassAsync(900));
        Assert.Equal(absence.LastInput + 300, due);
        Assert.Equal(new(PlatformMode.Office), absence.Platform.LastApplied);
    }

    [Fact]
    public async Task OfficeWhenIdle_WaitsForTheProcessorToFinish()
    {
        var absence = new Absence(PlatformMode.TurboHigh);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);

        Assert.Empty(await absence.PassAsync(3600, cpuPercent: 80));   // A render through the lunch break.
        var due = Assert.Single(await absence.PassAsync(600));

        Assert.InRange(due - 3600, 265, 275);
        Assert.Equal(1, absence.Platform.ApplyCalls);
    }

    [Fact]
    public async Task OfficeWhenIdle_LeavesAFullScreenProgramAndAMachineInOfficeAlone()
    {
        var film = new Absence(PlatformMode.Balanced) { ScreenFilled = true };
        await film.Vm.InitializePlatformModeAsync(CancellationToken.None);
        Assert.Empty(await film.PassAsync(900));
        film.ScreenFilled = false;
        Assert.Single(await film.PassAsync(10));

        var office = new Absence(PlatformMode.Office);
        await office.Vm.InitializePlatformModeAsync(CancellationToken.None);
        await office.PassAsync(900);
        Assert.Equal(0, office.Platform.ApplyCalls);
        Assert.False(office.Vm.HasOfficeWhenIdleResult);
    }

    [Fact]
    public async Task OfficeWhenIdle_ARefusedSwitchIsReported_AndNotRepeatedDuringTheSameAbsence()
    {
        var absence = new Absence(PlatformMode.TurboHigh, reject: true);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);

        await absence.PassAsync(1800);

        Assert.Equal(1, absence.Platform.ApplyCalls);
        Assert.Contains("自动切换没有成功：", absence.Vm.OfficeWhenIdleResult);
        Assert.Contains("simulated mode failure", absence.Vm.OfficeWhenIdleResult);
        Assert.Contains("simulated mode failure", absence.Vm.StatusMessage);
        Assert.NotEqual("office", absence.Vm.SelectedProfileId);
    }

    [Fact]
    public async Task OfficeWhenIdle_WithoutAKnownMode_AsksAgainInsteadOfGuessing()
    {
        var absence = new Absence(PlatformMode.TurboHigh);
        // The mode was never read, as while the official service is still starting.
        var due = await absence.PassAsync(320);
        Assert.True(due.Count > 10);
        Assert.Equal(0, absence.Platform.ApplyCalls);

        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        Assert.Single(await absence.PassAsync(20));
        Assert.Equal(1, absence.Platform.ApplyCalls);
    }

    [Fact]
    public async Task OfficeWhenIdle_AMouseMovedAtTheLastMoment_StopsTheSwitch()
    {
        var absence = new Absence(PlatformMode.TurboHigh);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        await absence.PassAsync(300);
        absence.LastInput = absence.Now;   // Between the sample and the window's turn.

        await absence.Vm.SwitchToOfficeWhenIdleAsync();

        Assert.Equal(0, absence.Platform.ApplyCalls);
    }

    [Fact]
    public async Task OfficeWhenIdle_ShowsWhatItHasSeen()
    {
        var absence = new Absence(PlatformMode.TurboHigh);
        await absence.Vm.InitializePlatformModeAsync(CancellationToken.None);
        Assert.Equal("刚开始观察（需要 5 分钟、90% 以上）", absence.Vm.OfficeWhenIdleProgress);

        await absence.PassAsync(150);
        Assert.Equal("已观察 2 分钟 · 空闲 100%（需要 5 分钟、90% 以上）", absence.Vm.OfficeWhenIdleProgress);
        await absence.PassAsync(150, cpuPercent: 40);
        Assert.Equal("已观察 4 分钟 · 空闲 50%（需要 5 分钟、90% 以上）", absence.Vm.OfficeWhenIdleProgress);
    }
}
