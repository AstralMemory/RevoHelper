using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.PowerPolicy;

namespace RevoHelper.App.Tests.Presentation;

// Each profile keeps its own frequency cap: the switch, the numbers and the P/E choice, also while the cap is off.
// Only Office has a first-use value; every other profile starts at "不限", which sets no cap at all.
public sealed partial class MainWindowViewModelTests
{
    private static readonly ProcessorCoreClasses HybridCores = new(PerformanceClass: 1, PerformanceCores: 8, EfficiencyCores: 16);

    [Fact]
    public async Task FirstUse_OnlyOfficeShowsAValue_EveryOtherProfileShowsNoLimit()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);

        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(4500, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal("4500", viewModel.ProcessorFrequencyLimitEditorText);
        Assert.Equal("MHz", viewModel.ProcessorFrequencyLimitUnitText);

        foreach (var show in new Action[]
        {
            () => viewModel.SelectProfile("balanced"),
            () => viewModel.SelectTurboStrategy(TurboStrategy.Quiet),
            () => viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency),
            () => viewModel.SelectCustomProfile(1),
            () => viewModel.SelectCustomProfile(2),
            () => viewModel.SelectCustomProfile(3)
        })
        {
            show();
            Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
            Assert.Equal(MainWindowViewModel.UnlimitedFrequencyPosition, viewModel.SelectedMaximumProcessorFrequencyMhz);
            Assert.Equal(MainWindowViewModel.UnlimitedFrequencyPosition, viewModel.ProcessorFrequencySliderMaximum);
            Assert.Equal("不限", viewModel.ProcessorFrequencyLimitEditorText);
            Assert.Equal("", viewModel.ProcessorFrequencyLimitUnitText);
            Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        }

        // The Office value is only shown: applying Office's PL and Boost leaves the cap alone.
        viewModel.SelectProfile("office");
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Null(frequency.LastApplied);
        Assert.True(frequency.Releases > 0);
        var office = Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["office:1"];
        Assert.False(office.MaximumProcessorFrequencyConfigured);
        Assert.Equal(0, office.MaximumProcessorFrequencyMhz);
        Assert.Null(office.FrequencyLimitEnabled);
        Assert.Null(office.FrequencyLimitDraftMhz);
    }

    [Fact]
    public async Task SwitchingOnAtNoLimit_WritesNothingAndTakesNoLease_EvenOverACapSetElsewhere()
    {
        var api = new MemoryFrequencyApi();
        var elsewhere = ProcessorFrequencyLimitPolicy.Uniform(2800);
        api.Set(elsewhere);
        var lease = new MemoryFrequencyLeaseStore();
        var windows = new WindowsProcessorFrequencyLimitController(api, lease);
        var store = new RecordingSettingsStore();
        var viewModel = await CreatePerProfileViewModelAsync(windows, store: store, mode: PlatformMode.Balanced);

        foreach (var (show, key) in new (Action Show, string Key)[]
        {
            (() => viewModel.SelectProfile("balanced"), "balanced:1"),
            (() => viewModel.SelectTurboStrategy(TurboStrategy.Quiet), "turbo:Quiet"),
            (() => viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency), "turbo:HighEfficiency"),
            (() => viewModel.SelectCustomProfile(1), "custom:1"),
            (() => viewModel.SelectCustomProfile(2), "custom:2"),
            (() => viewModel.SelectCustomProfile(3), "custom:3"),
            (() => viewModel.SelectCustomProfile(4), "custom:4"),
            (() => viewModel.SelectCustomProfile(5), "custom:5")
        })
        {
            show();
            // As a click does it: the binding turns the switch on, then the click handler runs.
            viewModel.IsProcessorFrequencyLimitEnabled = true;
            Assert.False(viewModel.CanToggleSeparateCoreFrequencyLimits);
            Assert.True(viewModel.SaveFrequencyLimitWithoutWriting());

            Assert.Contains("未写入任何设置", viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(0, api.Writes);
            Assert.Null(await lease.LoadAsync(CancellationToken.None));
            Assert.Equal(elsewhere, await windows.ReadAsync(CancellationToken.None));
            var saved = Assert.IsType<ApplicationSettings>(store.LastSaved);
            // Only the choice is kept, apart from PL and Boost: none were ever saved for this profile, and a
            // placeholder saved with it would later stand in for the real ones.
            Assert.False(saved.PerformanceProfiles?.ContainsKey(key) == true);
            var choice = saved.FrequencyOnlyProfiles![key];
            Assert.True(choice.FrequencyLimitEnabled);
            Assert.Equal(0, choice.FrequencyLimitDraftMhz);
            Assert.False(choice.SeparateCoreFrequencyLimits);
        }

        // Back on Balanced the switch is still on at "不限", and a resync leaves the cap set elsewhere alone.
        viewModel.SelectProfile("balanced");
        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal("不限", viewModel.ProcessorFrequencyLimitEditorText);
        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));
        Assert.Equal(0, api.Writes);
        Assert.Null(await lease.LoadAsync(CancellationToken.None));
        Assert.Equal("频率回读 · 2800 MHz", viewModel.ProcessorFrequencyLimitStatusText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaved6000_StaysA6000Cap(bool savedByThisBuild)
    {
        var balanced = savedByThisBuild
            ? new PerformanceProfileSettings(45, 65, ProcessorBoostMode.Aggressive, 6000, true,
                FrequencyLimitEnabled: true, FrequencyLimitDraftMhz: 6000, SeparateCoreFrequencyLimits: false)
            : new PerformanceProfileSettings(45, 65, ProcessorBoostMode.Aggressive, 6000, true);
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreatePerProfileViewModelAsync(frequency,
            new ApplicationSettings(PerformanceProfiles:
                new Dictionary<string, PerformanceProfileSettings> { ["balanced:1"] = balanced }),
            mode: PlatformMode.Balanced);

        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(6000, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal("6000", viewModel.ProcessorFrequencyLimitEditorText);
        Assert.Equal("MHz", viewModel.ProcessorFrequencyLimitUnitText);

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(6000), frequency.LastApplied);
    }

    [Fact]
    public async Task TurningTheCapOffAndOnAgain_BringsBackTheProfilesOwnPAndE()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3800;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 2400;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        var capped = ProcessorFrequencyLimitPolicy.ForCoreTypes(3800, 2400, performanceClass: 1);
        Assert.Equal(capped, frequency.LastApplied);

        viewModel.IsProcessorFrequencyLimitEnabled = false;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None, userRequestedFrequencyDisable: true);

        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
        Assert.Equal(3800, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.True(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(2400, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
        Assert.False(viewModel.CanToggleSeparateCoreFrequencyLimits);
        var off = Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["office:1"];
        // An older build reads only these: configured and 0, which it applies as no cap, never as 3800.
        Assert.True(off.MaximumProcessorFrequencyConfigured);
        Assert.Equal(0, off.MaximumProcessorFrequencyMhz);
        Assert.Equal(0, off.EfficiencyCoreMaximumFrequencyMhz);
        // This build keeps the rest.
        Assert.False(off.FrequencyLimitEnabled);
        Assert.Equal(3800, off.FrequencyLimitDraftMhz);
        Assert.True(off.SeparateCoreFrequencyLimits);
        Assert.Equal(2400, off.EfficiencyCoreFrequencyLimitDraftMhz);

        viewModel.IsProcessorFrequencyLimitEnabled = true;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(capped, frequency.LastApplied);
        var on = Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["office:1"];
        Assert.Equal(3800, on.MaximumProcessorFrequencyMhz);
        Assert.Equal(2400, on.EfficiencyCoreMaximumFrequencyMhz);
    }

    [Fact]
    public async Task TwoProfilesTurnedOffOnAndSplit_ComeBackAfterASettingsReload()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);

        // Office: split into P and E, then turned off.
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3600;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 2000;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        viewModel.IsProcessorFrequencyLimitEnabled = false;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None, userRequestedFrequencyDisable: true);

        // Balanced: turned on with one cap, then split.
        Assert.True(await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None), viewModel.StatusMessage);
        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 4200;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4200), frequency.LastApplied);
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 3000;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(ProcessorFrequencyLimitPolicy.ForCoreTypes(4200, 3000, performanceClass: 1), frequency.LastApplied);

        var reloaded = await CreatePerProfileViewModelAsync(
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            Assert.IsType<ApplicationSettings>(store.LastSaved));

        Assert.False(reloaded.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(3600, reloaded.SelectedMaximumProcessorFrequencyMhz);
        Assert.True(reloaded.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(2000, reloaded.SelectedMaximumEfficiencyCoreFrequencyMhz);

        reloaded.SelectProfile("balanced");
        Assert.True(reloaded.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(4200, reloaded.SelectedMaximumProcessorFrequencyMhz);
        Assert.True(reloaded.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(3000, reloaded.SelectedMaximumEfficiencyCoreFrequencyMhz);

        // A profile never touched keeps its first-use state.
        reloaded.SelectCustomProfile(1);
        Assert.False(reloaded.IsProcessorFrequencyLimitEnabled);
        Assert.Equal("不限", reloaded.ProcessorFrequencyLimitEditorText);
    }

    [Fact]
    public async Task SettingsFromAnOlderBuild_LoadAsTheyApplied()
    {
        var viewModel = await CreatePerProfileViewModelAsync(
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            new ApplicationSettings(PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
            {
                // A cap in effect.
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, MaximumProcessorFrequencyConfigured: true),
                // Switched off: older builds kept no number.
                ["balanced:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 0, MaximumProcessorFrequencyConfigured: true),
                // Switched off, with an E-core value left over.
                ["custom:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 0, MaximumProcessorFrequencyConfigured: true,
                    EfficiencyCoreMaximumFrequencyMhz: 2200)
            }));

        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(3400, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);

        viewModel.SelectProfile("balanced");
        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal("不限", viewModel.ProcessorFrequencyLimitEditorText);

        viewModel.SelectCustomProfile(1);
        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal("不限", viewModel.ProcessorFrequencyLimitEditorText);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        // Its E-core value comes back once the cap has a P-core value to split.
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3500;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        Assert.Equal(2200, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public async Task SwitchingToAProfileWithoutItsOwnCap_TakesBackOnlyTheCapThisAppSet()
    {
        var api = new MemoryFrequencyApi();
        var elsewhere = ProcessorFrequencyLimitPolicy.Uniform(2800);
        api.Set(elsewhere);
        var lease = new MemoryFrequencyLeaseStore();
        var windows = new WindowsProcessorFrequencyLimitController(api, lease);
        var viewModel = await CreatePerProfileViewModelAsync(windows, OfficeCapOf3400());
        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), await windows.ReadAsync(CancellationToken.None));
        Assert.NotNull(await lease.LoadAsync(CancellationToken.None));

        // Balanced was never given a cap: switching to it removes the 3400 this app set, and 2800 is back.
        Assert.True(await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None), viewModel.StatusMessage);
        Assert.Equal(elsewhere, await windows.ReadAsync(CancellationToken.None));
        Assert.Null(await lease.LoadAsync(CancellationToken.None));

        // Nothing of this app's is left: the next switch writes nothing, and a cap set elsewhere meanwhile stays.
        var later = ProcessorFrequencyLimitPolicy.Uniform(2500);
        api.Set(later);
        var writes = api.Writes;
        Assert.True(await viewModel.ApplyTurboStrategyAsync(TurboStrategy.Quiet, CancellationToken.None), viewModel.StatusMessage);
        Assert.Equal(later, await windows.ReadAsync(CancellationToken.None));
        Assert.Equal(writes, api.Writes);
        Assert.Equal("频率回读 · 2500 MHz", viewModel.ProcessorFrequencyLimitStatusText);
    }

    [Fact]
    public async Task MovingTheSliderOntoNoLimit_TakesBackOnlyTheCapThisAppSet()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(2800));
        var viewModel = await CreatePerProfileViewModelAsync(frequency, store: store);
        // Office's first-use 4500 applies once the user switches the cap on, through the usual apply.
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        Assert.False(viewModel.SaveFrequencyLimitWithoutWriting());
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4500), frequency.Current);

        viewModel.SelectedMaximumProcessorFrequencyMhz = MainWindowViewModel.UnlimitedFrequencyPosition;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        // Back to what Windows had before this app wrote, with nothing new applied.
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(2800), frequency.Current);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4500), Assert.Single(frequency.AppliedPolicies));
        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["office:1"];
        Assert.True(saved.FrequencyLimitEnabled);
        Assert.Equal(0, saved.FrequencyLimitDraftMhz);
        Assert.Equal(0, saved.MaximumProcessorFrequencyMhz);
    }

    [Fact]
    public async Task NoLimit_IsOneCapForEveryCore()
    {
        var viewModel = await CreateHybridPerformanceViewModelAsync(new RecordingSettingsStore(),
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)));
        viewModel.SelectProfile("balanced");
        viewModel.IsProcessorFrequencyLimitEnabled = true;

        // At "不限" there is no P-core value to split.
        Assert.False(viewModel.CanToggleSeparateCoreFrequencyLimits);
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);

        viewModel.SelectedMaximumProcessorFrequencyMhz = 4000;
        Assert.True(viewModel.CanToggleSeparateCoreFrequencyLimits);
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        Assert.True(viewModel.IsSeparateCoreFrequencyLimitEnabled);

        // With separate caps the notch is gone, and the P-core cap stays a number.
        Assert.Equal(MainWindowViewModel.MaximumFrequencyCapMhz, viewModel.ProcessorFrequencySliderMaximum);
        viewModel.SelectedMaximumProcessorFrequencyMhz = MainWindowViewModel.UnlimitedFrequencyPosition;
        Assert.Equal(6000, viewModel.SelectedMaximumProcessorFrequencyMhz);
        viewModel.ProcessorFrequencyLimitEditorText = "0";
        Assert.Equal("6000", viewModel.ProcessorFrequencyLimitEditorText);

        // One cap again: the notch is back, and choosing it leaves nothing to split.
        viewModel.IsSeparateCoreFrequencyLimitEnabled = false;
        Assert.Equal(MainWindowViewModel.UnlimitedFrequencyPosition, viewModel.ProcessorFrequencySliderMaximum);
        viewModel.SelectedMaximumProcessorFrequencyMhz = MainWindowViewModel.UnlimitedFrequencyPosition;
        Assert.Equal("不限", viewModel.ProcessorFrequencyLimitEditorText);
        Assert.False(viewModel.CanToggleSeparateCoreFrequencyLimits);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("不限", null)]
    [InlineData(" 3500 ", 3500)]
    [InlineData("999", 1000)]
    [InlineData("7000", 6000)]
    [InlineData("abc", 4500)]
    public async Task FrequencyEditor_TakesANumberOrNoLimit(string typed, int? expected)
    {
        var viewModel = await CreateHybridPerformanceViewModelAsync(new RecordingSettingsStore(),
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)));

        viewModel.ProcessorFrequencyLimitEditorText = typed;

        // 0 is Windows' own "no limit": typed, it never becomes a cap at the 1000 MHz floor.
        Assert.Equal(expected ?? MainWindowViewModel.UnlimitedFrequencyPosition, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal(expected?.ToString() ?? "不限", viewModel.ProcessorFrequencyLimitEditorText);
    }

    [Fact]
    public void NoLimit_HasItsEnglishText()
    {
        Assert.Equal("No limit", UiTextCatalog.Translate("不限", "en-US"));
        Assert.Equal("Frequency readback · updating", UiTextCatalog.Translate("频率回读 · 正在更新", "en-US"));
        Assert.Equal("Frequency readback · unconfirmed", UiTextCatalog.Translate("频率回读 · 未确认", "en-US"));
        Assert.DoesNotContain(
            UiTextCatalog.Translate("已打开频率限制，当前为“不限”，未写入任何设置；选择数值后才会生效。", "en-US"),
            character => character is >= '一' and <= '鿿');
    }

    [Theory]
    [InlineData(false, "频率回读 · 2800 MHz")]
    [InlineData(true, "频率回读 · 未确认")]
    public async Task FrequencyReadback_SaysUpdatingUntilTheNewProfileHasBeenRead(bool readFails, string expected)
    {
        var frequency = new ScriptedFrequency(ProcessorFrequencyLimitPolicy.Uniform(2800));
        // Balanced takes the mode-only route, and neither profile has a cap: the switch reads no frequency itself.
        var viewModel = await CreatePerProfileViewModelAsync(frequency, onlyOfficeTakesTheSchedule: true);
        Assert.Equal("频率回读 · 2800 MHz", viewModel.ProcessorFrequencyLimitStatusText);
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ProcessorFrequencyLimitStatusText))
                shown.Add(viewModel.ProcessorFrequencyLimitStatusText);
        };
        frequency.FailReads = readFails;

        Assert.True(await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None), viewModel.StatusMessage);

        // The value read for Office never stands for Balanced.
        Assert.Equal(new[] { "频率回读 · 正在更新", expected }, shown);
        Assert.Equal(0, frequency.Writes);
    }

    [Fact]
    public async Task FrequencySyncAfterAnOutsideSwitch_LogsOneLineOnAChange()
    {
        var lines = new List<string>();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var viewModel = await CreatePerProfileViewModelAsync(frequency, OfficeCapOf3400(), platform: platform,
            diagnostic: (area, message) => { if (area == "frequency-sync") lock (lines) lines.Add(message); });

        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));

        var reapplied = Assert.Single(lines);
        Assert.Contains("trigger=resync previous=Office:0 actual=Office:0 ", reapplied, StringComparison.Ordinal);
        Assert.Contains("target=(AC=3400,DC=3400,AC1=3400,DC1=3400,AC2=3400,DC2=3400) result=reapplied",
            reapplied, StringComparison.Ordinal);

        // The official app switches to Balanced, which sets no cap: only the 3400 this app set goes.
        platform.SetExternal(new(PlatformMode.Balanced));
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.Current);
        Assert.Equal(2, lines.Count);
        Assert.Contains("trigger=report previous=Office:0 actual=Balanced:0 target=(release-own) result=released",
            lines[1], StringComparison.Ordinal);

        // An echo, or a check with nothing to change, leaves no line.
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public async Task AFailedFrequencySync_LogsTheReason()
    {
        var lines = new List<string>();
        var frequency = new ScriptedFrequency(ProcessorFrequencyLimitPolicy.Uniform(0)) { RejectWrites = "simulated refusal" };
        var viewModel = await CreatePerProfileViewModelAsync(frequency, OfficeCapOf3400(),
            diagnostic: (area, message) => { if (area == "frequency-sync") lock (lines) lines.Add(message); });

        Assert.False(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));

        var failed = Assert.Single(lines);
        Assert.Contains("trigger=resync ", failed, StringComparison.Ordinal);
        Assert.Contains("result=failed detail=simulated refusal", failed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SwitchingOnAtNoLimit_LeavesPlAndBoostToTheFirstRealRead()
    {
        var store = new RecordingSettingsStore();
        var viewModel = await CreatePerProfileViewModelAsync(
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)), store: store);

        // Custom 1 is only on screen: its PL and Boost have never been read.
        viewModel.SelectCustomProfile(1);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        Assert.True(viewModel.SaveFrequencyLimitWithoutWriting());
        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved);

        // The next start is in Custom 1, whose PL is 60/80. That is what it shows and applies, with the switch
        // still on at "不限".
        var cpu = new RecordingCpuPolicyController(new(60, 80, null));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var restarted = await CreatePerProfileViewModelAsync(frequency, saved,
            platform: new RecordingPlatformModeController(new(PlatformMode.Custom, 1)), cpu: cpu);

        Assert.Equal(60, restarted.SelectedPl1Watts);
        Assert.Equal(80, restarted.SelectedPl2Watts);
        Assert.True(restarted.IsProcessorFrequencyLimitEnabled);
        Assert.Equal("不限", restarted.ProcessorFrequencyLimitEditorText);

        await restarted.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(60, 80, null), cpu.LastApplied);
        Assert.Null(frequency.LastApplied);
    }

    [Fact]
    public async Task SwitchingOnAtNoLimit_WhenTheSettingsCannotBeSaved_SaysItIsNotKept()
    {
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreatePerProfileViewModelAsync(frequency,
            store: new RecordingSettingsStore { ThrowOnSave = true }, mode: PlatformMode.Balanced);
        viewModel.IsProcessorFrequencyLimitEnabled = true;

        Assert.True(viewModel.SaveFrequencyLimitWithoutWriting());

        Assert.Equal("已打开频率限制，当前为“不限”，未写入任何设置；但设置保存失败，重启后不会保留。", viewModel.StatusMessage);
        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Null(frequency.LastApplied);
        Assert.Equal(0, frequency.Releases);
    }

    [Fact]
    public async Task AModeOnlySwitch_StillGivesBackACapWhoseReleaseFailedBefore()
    {
        var api = new MemoryFrequencyApi();
        var lease = new MemoryFrequencyLeaseStore();
        var windows = new WindowsProcessorFrequencyLimitController(api, lease);
        var viewModel = await CreatePerProfileViewModelAsync(windows, OfficeCapOf3400(), onlyOfficeTakesTheSchedule: true);
        // Office's own cap, written by this app over Windows' "no limit".
        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), await windows.ReadAsync(CancellationToken.None));

        // Balanced sets no cap, and giving 3400 back fails this once: the cap stays.
        api.FailNextAcWrite = true;
        await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), await windows.ReadAsync(CancellationToken.None));

        // Turbo sets no cap either, and nor did Balanced, which this app left: the switch still gives it back.
        Assert.True(await viewModel.ApplyTurboStrategyAsync(TurboStrategy.Quiet, CancellationToken.None), viewModel.StatusMessage);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), await windows.ReadAsync(CancellationToken.None));
        Assert.Null(await lease.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ApplyingAProfileWithoutACap_WhenGivingBackTheCapFails_KeepsTheRestAndChecksAgain()
    {
        // 3400 is a cap this app set over Windows' "no limit"; Balanced has none of its own.
        var frequency = new ScriptedFrequency(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            Original = ProcessorFrequencyLimitPolicy.Uniform(0),
            RejectReleases = "simulated release failure"
        };
        var store = new RecordingSettingsStore();
        var viewModel = await CreatePerProfileViewModelAsync(frequency, store: store, mode: PlatformMode.Balanced);

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal("其余设置已应用并回读，但撤销本程序设置的频率上限失败：simulated release failure", viewModel.StatusMessage);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.Current);
        // Boost was applied and confirmed, so the profile is kept as applied. Balanced has no OEM file or saved PL
        // here, so its 45/65 is only a placeholder: not written, and saved marked as such.
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["balanced:1"].PowerLimitsPlaceholder);

        // The check stays owed: the next report of Balanced, even an echo, tries the release again.
        frequency.RejectReleases = null;
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.Current);
    }

    [Theory]
    [InlineData(1, true, "频率回读 · 不限")]
    [InlineData(2, false, "频率回读 · 未确认")]
    public async Task SwitchingToAProfileWithoutACap_WhenTheFirstReleaseFails_NeverShowsTheCapBefore(
        int failedReleases, bool switched, string expected)
    {
        // 3400 is Office's cap, which this app set over Windows' "no limit"; Balanced has none of its own.
        var frequency = new ScriptedFrequency(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            Original = ProcessorFrequencyLimitPolicy.Uniform(0),
            RejectReleases = "simulated release failure",
            RejectReleaseTimes = failedReleases
        };
        var viewModel = await CreatePerProfileViewModelAsync(frequency, OfficeCapOf3400());
        Assert.Equal("频率回读 · 3400 MHz", viewModel.ProcessorFrequencyLimitStatusText);
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ProcessorFrequencyLimitStatusText))
                shown.Add(viewModel.ProcessorFrequencyLimitStatusText);
        };

        // The schedule's own release fails; the recheck after it releases again, or fails again.
        Assert.Equal(switched, await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None));

        Assert.Equal(new[] { "频率回读 · 正在更新", expected }, shown);
    }

    [Theory]
    [InlineData(false, "频率回读 · 4200 MHz")]
    [InlineData(true, "频率回读 · 未确认")]
    public async Task AfterAnOutsideSwitch_TheReadbackNeverShowsTheCapAboutToBeReplaced(bool rewriteFails, string expected)
    {
        var frequency = new ScriptedFrequency(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            RejectWrites = rewriteFails ? "simulated refusal" : null
        };
        var settings = new ApplicationSettings(PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
        {
            ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, MaximumProcessorFrequencyConfigured: true),
            ["balanced:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 4200, MaximumProcessorFrequencyConfigured: true)
        });
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var viewModel = await CreatePerProfileViewModelAsync(frequency, settings, platform: platform);
        Assert.Equal("频率回读 · 3400 MHz", viewModel.ProcessorFrequencyLimitStatusText);
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ProcessorFrequencyLimitStatusText))
                shown.Add(viewModel.ProcessorFrequencyLimitStatusText);
        };

        // The official app switches to Balanced. Office's 3400 is still in place until Balanced's 4200 replaces it,
        // and it is never shown as Balanced's.
        platform.SetExternal(new(PlatformMode.Balanced));
        await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);

        Assert.Equal(new[] { "频率回读 · 正在更新", expected }, shown);
    }

    // S13: the official console has five custom slots. Slots 4 and 5 used to fall back to slot 3's key, so switching
    // to either put slot 3's cap in place. Each now shows as itself and keeps its own cap, and can be picked here too.
    [Theory]
    [InlineData(4, 3600)]
    [InlineData(5, 2800)]
    public async Task CustomSlotsFourAndFive_ShowAsThemselves_AndKeepTheirOwnCap(int slot, int cap)
    {
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var settings = new ApplicationSettings(PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
        {
            ["custom:3"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 4000, MaximumProcessorFrequencyConfigured: true),
            ["custom:4"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3600, MaximumProcessorFrequencyConfigured: true),
            ["custom:5"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 2800, MaximumProcessorFrequencyConfigured: true)
        });
        var viewModel = await CreatePerProfileViewModelAsync(frequency, settings, platform: platform);

        // The official console switches to the slot.
        platform.SetExternal(new(PlatformMode.Custom, slot));
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Custom, slot), CancellationToken.None));

        Assert.Equal("custom", viewModel.SelectedProfileId);
        Assert.Equal(slot, viewModel.SelectedCustomProfileIndex);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform((uint)cap), frequency.Current);

        // And this app's own slot button asks for the slot itself.
        platform.SetExternal(new(PlatformMode.Office));
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.True(await viewModel.ApplyCustomProfileAsync(slot, CancellationToken.None));
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, slot), platform.LastApplied);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform((uint)cap), frequency.Current);
    }

    private static ApplicationSettings OfficeCapOf3400() => new(PerformanceProfiles:
        new Dictionary<string, PerformanceProfileSettings>
        {
            ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, MaximumProcessorFrequencyConfigured: true)
        });

    private static async Task<MainWindowViewModel> CreatePerProfileViewModelAsync(
        IProcessorFrequencyLimitController frequency,
        ApplicationSettings? settings = null,
        RecordingSettingsStore? store = null,
        PlatformMode mode = PlatformMode.Office,
        RecordingPlatformModeController? platform = null,
        Action<string, string>? diagnostic = null,
        bool onlyOfficeTakesTheSchedule = false,
        RecordingCpuPolicyController? cpu = null)
    {
        var viewModel = CreateViewModel(store ?? new RecordingSettingsStore(),
            cpuPolicyController: cpu ?? new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform ?? new RecordingPlatformModeController(new(mode)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings,
            diagnostic: diagnostic,
            processorCoreClasses: HybridCores);
        if (onlyOfficeTakesTheSchedule)
        {
            viewModel.ApplyRuntimeCapabilities(new(viewModel.Dashboard.Identity,
                new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
                new HashSet<PlatformMode> { PlatformMode.Office }, []));
        }
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        return viewModel;
    }

    private sealed class ScriptedFrequency(ProcessorFrequencyLimitPolicy current) : IProcessorFrequencyLimitController
    {
        public ProcessorFrequencyLimitPolicy Current { get; private set; } = current;
        public bool FailReads { get; set; }
        public string? RejectWrites { get; init; }
        public string? RejectReleases { get; set; }
        // How many releases RejectReleases refuses before they go through again.
        public int RejectReleaseTimes { get; set; } = int.MaxValue;
        // What Windows held before this app wrote; a release puts it back. Null when this app holds nothing.
        public ProcessorFrequencyLimitPolicy? Original { get; set; }
        public int Writes { get; private set; }

        public ValueTask<ProcessorFrequencyLimitPolicy> ReadAsync(CancellationToken cancellationToken) =>
            FailReads ? throw new InvalidOperationException("simulated read failure") : ValueTask.FromResult(Current);

        public ValueTask<ControlResult> ApplyAsync(ProcessorFrequencyLimitPolicy policy, CancellationToken cancellationToken)
        {
            if (RejectWrites is { } reason) return ValueTask.FromResult(ControlResult.Rejected(reason));
            Writes++;
            Original ??= Current;
            Current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }

        public ValueTask<ControlResult> ReleaseOwnedAsync(CancellationToken cancellationToken)
        {
            if (RejectReleases is { } reason && RejectReleaseTimes > 0)
            {
                RejectReleaseTimes--;
                return ValueTask.FromResult(ControlResult.Rejected(reason));
            }
            if (Original is { } original)
            {
                Writes++;
                Current = original;
                Original = null;
            }
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }
}
