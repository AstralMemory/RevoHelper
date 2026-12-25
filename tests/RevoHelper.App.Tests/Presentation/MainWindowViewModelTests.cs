using RevoHelper.App.Presentation;
using RevoHelper.App.Charging;
using RevoHelper.App.Settings;
using RevoHelper.App.Lifecycle;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;
using RevoHelper.Core.Fans;
using RevoHelper.Core.Control;
using RevoHelper.Core.Control.DynamicPower;
using RevoHelper.Core.Control.ExperimentalCharge;
using RevoHelper.Hardware.Windows.OemStatus;

namespace RevoHelper.App.Tests.Presentation;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public void PartialModeEvidenceDoesNotHideOrRelabelManuallyAvailableBaseModes()
    {
        var vm = CreateViewModel(platformModeController: new RecordingPlatformModeController(new(PlatformMode.Balanced)));
        Assert.True(vm.ShowTurboMode);
        Assert.True(vm.ShowCustomMode);
        var two = new RuntimeCapabilitySnapshot(CreateDashboard().Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.Office, PlatformMode.Balanced }, []);
        vm.ApplyRuntimeCapabilities(two);
        Assert.Equal("办公模式", vm.OfficeModeTitle);
        Assert.Equal("平衡模式", vm.BalancedModeTitle);
        Assert.Equal(1, vm.PresetRowSpan);
        Assert.True(vm.ShowTurboMode);
        Assert.True(vm.ShowCustomMode);
        vm.ApplyRuntimeCapabilities(two with { SupportedPlatformModes = new HashSet<PlatformMode>() });
        Assert.False(vm.HasTwoPresetModes);
        Assert.True(vm.CanUseOfficeMode);
        vm.ApplyRuntimeCapabilities(two with { SupportedPlatformModes = Enum.GetValues<PlatformMode>().ToHashSet() });
        Assert.True(vm.ShowTurboMode);
        Assert.True(vm.ShowCustomMode);
        Assert.False(vm.HasTwoPresetModes);
        Assert.Equal("办公模式", vm.OfficeModeTitle);
    }

    [Theory]
    [InlineData("office", PlatformMode.Office)]
    [InlineData("balanced", PlatformMode.Balanced)]
    [InlineData("turbo", PlatformMode.TurboQuiet)]
    [InlineData("custom", PlatformMode.Custom)]
    public async Task MissingModeEvidenceDoesNotBlockExplicitTypedModeRequest(string profile, PlatformMode expected)
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(platformModeController: platform);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(), new HashSet<PlatformMode>(), []));

        Assert.Null(platform.LastApplied);
        Assert.True(vm.CanUseOfficeMode);
        Assert.True(vm.CanUseBalancedMode);
        Assert.True(vm.CanUseTurboQuietMode);
        Assert.True(vm.CanUseCustomMode);
        Assert.False(vm.CanUseTurboHighMode);
        Assert.True(await vm.ApplyPlatformProfileAsync(profile, default));
        Assert.Equal(expected, platform.LastApplied?.Mode);
        Assert.Equal(expected, vm.ConfirmedPlatformSelection?.Mode);
    }

    [Fact]
    public async Task MissingEvidenceAndReadOnlyInitializationNeverSelectModesAutomatically()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = CreateViewModel(platformModeController: platform);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(), new HashSet<PlatformMode>(), []));
        Assert.True(await vm.InitializePlatformModeAsync(default));
        await vm.SynchronizeControlSessionAsync(default);
        Assert.Null(platform.LastApplied);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownBaselineWithCompleteScheduleStillAllowsExplicitModeOnlySwitch(bool targetObserved)
    {
        var platform = new RecordingPlatformModeController(null);
        var cpu = new RecordingCpuPolicyController(new(45, 65, null));
        var boost = new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600));
        var vm = CreateViewModel(cpuPolicyController: cpu, boostController: boost,
            platformModeController: platform, frequencyLimitController: frequency);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            targetObserved ? new HashSet<PlatformMode> { PlatformMode.Office } : new HashSet<PlatformMode>(), []));

        Assert.True(await vm.ApplyPlatformProfileAsync("office", default));
        Assert.Equal(PlatformMode.Office, platform.LastApplied?.Mode);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Null(cpu.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
        Assert.Null(frequency.LastApplied);
        await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default);
        await vm.SynchronizeControlSessionAsync(default);
        Assert.Empty(frequency.AppliedPolicies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModeOnlySwitchDeferredByTheStartupRecovery_SyncsItsConfiguredCapOnceAfterwards(bool echoFirst)
    {
        // An unobserved target takes the mode-only route; its saved cap cannot be written while
        // the start-up frequency recovery overruns the gate's wait.
        var inner = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var startup = new TaskCompletionSource();
        var gate = new FrequencyWriteGate(inner, startup.Task, TimeSpan.FromMilliseconds(50));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var settings = new ApplicationSettings(PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
        {
            ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3200, MaximumProcessorFrequencyConfigured: true)
        });
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 65, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: gate,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.Balanced }, []));

        Assert.False(await vm.ApplyPlatformProfileAsync("office", default));
        Assert.Equal(PlatformMode.Office, platform.LastApplied?.Mode);
        Assert.Empty(inner.AppliedPolicies);

        // Still deferred: an echo tries, fails, and keeps the sync owed.
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));
        Assert.Empty(inner.AppliedPolicies);

        startup.SetResult();
        Assert.True(echoFirst
            ? await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default)
            : await vm.SynchronizeControlSessionAsync(default));
        Assert.Equal([ProcessorFrequencyLimitPolicy.Uniform(3200)], inner.AppliedPolicies);

        // Done once; later reports are echoes of the mode-only switch again.
        Assert.True(echoFirst
            ? await vm.SynchronizeControlSessionAsync(default)
            : await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));
        Assert.Single(inner.AppliedPolicies);
    }

    // Once the start-up recovery is over, a write refused for another reason gets one retry, not one per report.
    [Fact]
    public async Task ModeOnlySwitchDeferredByTheStartupRecovery_ThatThenFailsOtherwise_IsRetriedOnce()
    {
        var attempts = 0;
        var inner = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = _ =>
            {
                attempts++;
                return Task.FromException(new InvalidOperationException("denied"));
            }
        };
        var startup = new TaskCompletionSource();
        var gate = new FrequencyWriteGate(inner, startup.Task, TimeSpan.FromMilliseconds(50));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var settings = new ApplicationSettings(PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
        {
            ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3200, MaximumProcessorFrequencyConfigured: true)
        });
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 65, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: gate,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.Balanced }, []));
        Assert.False(await vm.ApplyPlatformProfileAsync("office", default));
        Assert.Equal(0, attempts);
        startup.SetResult();

        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task MissingTargetEvidenceDoesNotMakeModeSwitchDependOnUnrelatedWindowsPolicyReads()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var boost = new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive))
        { ThrowOnRead = true };
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 65, null)), boostController: boost);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.Balanced }, []));

        Assert.True(await vm.ApplyPlatformProfileAsync("office", default));
        Assert.Equal(PlatformMode.Office, platform.LastApplied?.Mode);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Empty(boost.AppliedPolicies);
    }

    [Fact]
    public async Task MissingEvidenceDoesNotTurnRejectedManualSwitchIntoConfirmedSuccess()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced)) { RejectApply = true };
        var vm = CreateViewModel(platformModeController: platform);
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(), new HashSet<PlatformMode>(), []));
        Assert.False(await vm.ApplyPlatformProfileAsync("office", default));
        Assert.Equal(PlatformMode.Office, platform.LastApplied?.Mode);
        Assert.NotEqual(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal("balanced", vm.SelectedProfileId);
        Assert.Contains("simulated mode failure", vm.StatusMessage);
    }

    [Fact]
    public async Task PlatformSwitchSerializesHardwareAndKeepsTheLatestClickDuringDynamicRestore()
    {
        var controller = new DynamicTestController { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var experiments = new ExperimentalControlsViewModel(controller, null);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        var first = vm.ApplyPlatformProfileAsync("office", default);
        var second = vm.ApplyPlatformProfileAsync("turbo", default);
        try
        {
            Assert.Equal("balanced", vm.SelectedProfileId);
            Assert.False(vm.IsPlatformSwitchPending);
            Assert.False(second.IsCompleted);
            Assert.Null(platform.LastApplied);
        }
        finally { controller.Hold.SetResult(); await Task.WhenAll(first, second); }
        Assert.False(await first);
        Assert.True(await second);
        Assert.Equal(2, controller.Preparations);
        Assert.Equal(new PlatformModeSelection(PlatformMode.TurboQuiet), platform.LastApplied);
    }

    [Theory]
    [InlineData("office", PlatformMode.Office)]
    [InlineData("balanced", PlatformMode.Balanced)]
    [InlineData("quiet", PlatformMode.TurboQuiet)]
    public async Task Snapshot3_ManualModeRequestRecoversPendingSessionBeforeSendingMode(
        string target, PlatformMode expected)
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(RecoveryPending: true, Message: "old session needs verification"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);
        Assert.Equal(0, charge.Recoveries); // Construction and observation must remain read-only.

        var succeeded = target == "quiet"
            ? await vm.ApplyTurboStrategyAsync(TurboStrategy.Quiet, default)
            : await vm.ApplyPlatformProfileAsync(target, default);

        Assert.True(succeeded, vm.StatusMessage);
        Assert.Equal(1, charge.Recoveries);
        Assert.Equal(0, charge.Enables);
        Assert.Equal(expected, platform.LastApplied?.Mode);
        Assert.Equal(expected, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(experiments.Charge.RecoveryPending);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    [Theory]
    [InlineData("office", PlatformMode.Office)]
    [InlineData("balanced", PlatformMode.Balanced)]
    [InlineData("quiet", PlatformMode.TurboQuiet)]
    public async Task Snapshot3_CacheOnlyRecoveryMismatchAllowsManualModeAfterFreshLiveConfirmation(
        string target, PlatformMode expected)
    {
        var outcome = new ChargeRecoveryResult(true, true, false, []);
        var charge = new Snapshot3ChargeController { RecoveryOutcome = outcome };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);
        // Old persisted success bits alone do not authorize a new command.
        Assert.True(experiments.Charge.RecoveryPending);
        Assert.Equal(0, charge.Recoveries);
        Assert.Null(platform.LastApplied);

        var succeeded = target == "quiet"
            ? await vm.ApplyTurboStrategyAsync(TurboStrategy.Quiet, default)
            : await vm.ApplyPlatformProfileAsync(target, default);

        Assert.True(succeeded, vm.StatusMessage);
        Assert.Equal(1, charge.Recoveries);
        Assert.Equal(0, charge.Enables);
        Assert.Equal(expected, platform.LastApplied?.Mode);
        Assert.Equal(expected, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(experiments.Charge.RecoveryPending);
        Assert.Contains("缓存尚未确认一致", charge.Status.Message);
        Assert.Same(outcome, charge.RecoveryWire?.Recovery);
        Assert.False(charge.RecoveryWire!.Recovery!.CacheMatchesOriginal);
    }

    [Fact]
    public async Task Snapshot3_PendingRecoveryDoesNotDisplayAnUnsentModeAsSelected()
    {
        var charge = new Snapshot3ChargeController
        {
            RecoveryHold = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);
        var switching = vm.ApplyPlatformProfileAsync("balanced", default);
        try
        {
            await charge.RecoveryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("turbo", vm.SelectedProfileId);
            Assert.Equal(PlatformMode.TurboHigh, vm.ConfirmedPlatformSelection?.Mode);
            Assert.False(vm.IsPlatformSwitchPending);
            Assert.Null(platform.LastApplied);
        }
        finally { charge.RecoveryHold.TrySetResult(); await switching; }
        Assert.True(await switching, vm.StatusMessage);
        Assert.Equal("balanced", vm.SelectedProfileId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Snapshot3_UnconfirmedRecoveryDoesNotSendOrConfirmMode(bool throws)
    {
        var charge = new Snapshot3ChargeController
        {
            RecoveryError = throws ? new InvalidOperationException("simulated recovery fault") : null,
            RecoveryStillPending = !throws
        };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboQuiet));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(1, charge.Recoveries);
        Assert.Null(platform.LastApplied);
        Assert.Equal("turbo", vm.SelectedProfileId);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.True(experiments.Charge.RecoveryPending);
        Assert.False(vm.IsPlatformSwitchPending);
        Assert.Contains(throws ? "simulated recovery fault" : "原值仍未确认", vm.StatusMessage);
    }

    [Fact]
    public async Task Snapshot3_NormalActiveChargeIsNotStoppedByManualModeRequest()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Enabled: true, LimitPercent: 80));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboQuiet));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(0, charge.Recoveries);
        Assert.Equal(0, charge.Stops);
        Assert.Equal(0, charge.StopRequests);
        Assert.True(charge.Status.Enabled);
    }

    [Fact]
    public async Task Snapshot3_LatestModeClickWaitsForSingleRecoveryAndSkipsOldTarget()
    {
        var charge = new Snapshot3ChargeController
        {
            RecoveryHold = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboQuiet));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);
        var first = vm.ApplyPlatformProfileAsync("office", default);
        await charge.RecoveryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var latest = vm.ApplyPlatformProfileAsync("balanced", default);
        try
        {
            Assert.Equal("turbo", vm.SelectedProfileId);
            Assert.Null(platform.LastApplied);
            Assert.False(vm.IsPlatformSwitchPending);
        }
        finally { charge.RecoveryHold.TrySetResult(); await Task.WhenAll(first, latest); }

        Assert.False(await first);
        Assert.True(await latest, vm.StatusMessage);
        Assert.Equal(1, charge.Recoveries);
        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Balanced, platform.LastApplied?.Mode);
    }

    [Fact]
    public async Task Snapshot3_CancellationDuringRecoveryDoesNotSendModeOrErasePendingEvidence()
    {
        var charge = new Snapshot3ChargeController
        {
            RecoveryHold = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboQuiet));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        await vm.InitializePlatformModeAsync(default);
        using var cancellation = new CancellationTokenSource();
        var switching = vm.ApplyPlatformProfileAsync("balanced", cancellation.Token);
        await charge.RecoveryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => switching);

        Assert.Null(platform.LastApplied);
        Assert.Equal("turbo", vm.SelectedProfileId);
        Assert.True(experiments.Charge.RecoveryPending);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    [Fact]
    public async Task OpeningPerformanceDrawerDoesNotTouchDynamicPowerState()
    {
        var controller = new DynamicTestController { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var experiments = new ExperimentalControlsViewModel(controller, null);
        var vm = CreateViewModel(experiments: experiments);
        var opening = vm.OpenPerformanceAsync(CancellationToken.None);
        try
        {
            await opening.WaitAsync(TimeSpan.FromMilliseconds(250));
            Assert.Equal(HomeDrawer.Performance, vm.ActiveDrawer);
            Assert.Equal(0, controller.Pauses);
        }
        finally { controller.Hold.TrySetResult(); }
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("performance")]
    [InlineData("custom")]
    public async Task ManualPerformanceActionsRejectWritesWhenDynamicRecoveryIsPending(string action)
    {
        var controller = new DynamicTestController { FailRestore = true };
        using var experiments = new ExperimentalControlsViewModel(controller, null);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);
        switch (action)
        {
            case "profile": Assert.False(await vm.ApplyPlatformProfileAsync("office", default)); break;
            case "performance": await vm.ApplyPerformancePolicyAsync(default); break;
            case "custom": await vm.ApplyCustomPerformanceAsync(default); break;
        }
        Assert.Equal(1, controller.Preparations);
        Assert.Null(platform.LastApplied);
        Assert.Contains("恢复未完成", vm.StatusMessage);
    }

    [Theory]
    [InlineData("office")]
    [InlineData("balanced")]
    [InlineData("turbo")]
    public async Task DynamicSavingRemainsEnabledAcrossOemProfileChanges(string profile)
    {
        var controller = new DynamicTestController();
        using var experiments = new ExperimentalControlsViewModel(controller, null);
        await experiments.SetDynamicEnabledAsync(true);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments);

        Assert.True(await vm.ApplyPlatformProfileAsync(profile, default));

        Assert.True(experiments.IsDynamicEnabled);
        Assert.Equal(1, controller.Preparations);
    }

    private sealed class DynamicTestController : IDynamicPowerController
    {
        public bool FailRestore; public int Pauses; public int Preparations; public TaskCompletionSource? Hold;
        public DynamicPowerStatus Status { get; private set; } = new(false, "off", 0, false, false);
        public Task SetEnabledAsync(bool enabled, CancellationToken token)
        { Status = Status with { Enabled = enabled }; return Task.CompletedTask; }
        public Task ObserveAsync(HardwareTelemetrySnapshot sample, CancellationToken token) => Task.CompletedTask;
        public Task RecoverAsync(CancellationToken token) => PauseAsync("recover", token);
        public async Task PrepareForExternalChangeAsync(string reason, CancellationToken token)
        {
            Preparations++; if (Hold is not null) await Hold.Task;
            Status = new(Status.Enabled, reason, 0, false, FailRestore);
        }
        public async Task PauseAsync(string reason, CancellationToken token)
        {
            Pauses++; if (Hold is not null) await Hold.Task;
            Status = new(false, reason, 0, FailRestore, FailRestore);
        }
    }

    [Fact]
    public async Task KeyboardMasterPower_UpdatesEditorAndAppliesOfflineColorOnReenable()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        await viewModel.SetKeyboardLightingAsync(false, CancellationToken.None);
        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
        viewModel.SetLightingColor("#5267FF");
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        Assert.Empty(controls.AppliedLightingConfigurations);

        await viewModel.SetKeyboardLightingAsync(true, CancellationToken.None);

        Assert.True(viewModel.IsSelectedLightingZoneEnabled);
        Assert.True(viewModel.IsKeyboardLightingEnabled);
        Assert.Equal("#5267FF", Assert.Single(controls.AppliedLightingConfigurations).Color.Hex);
    }

    [Fact]
    public async Task LightingFeedback_TabChangeShowsThatZonesDraftNotAnotherZonesAcknowledgement()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.CoastLightbar, LightingZone.Logo]);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.LightingColorHex = "#5267FF";
        Assert.Contains("#5267FF", viewModel.LightingStatusText, StringComparison.Ordinal);
        viewModel.SelectLightingZone(LightingZone.Logo);
        Assert.DoesNotContain("海岸", viewModel.LightingStatusText, StringComparison.Ordinal);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        Assert.Contains("#5267FF", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LightingCapturedRequest_AfterTabSwitchWritesOriginalZoneAndColor()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.CoastLightbar, LightingZone.Logo]);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = true;
        viewModel.LightingColorHex = "#5267FF";
        var snapshot = viewModel.CaptureLightingEditor();
        Assert.Equal(LightingZone.CoastLightbar, snapshot!.Zone);
        viewModel.SelectLightingZone(LightingZone.Logo);
        viewModel.LightingColorHex = "#24D66A";

        await viewModel.ApplyLightingConfigurationAsync(snapshot!, CancellationToken.None);

        Assert.Equal(snapshot, Assert.Single(controls.AppliedLightingConfigurations));
        Assert.Equal("#24D66A", viewModel.LightingColorHex);
        Assert.DoesNotContain("海岸", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfficialConsoleDetection_ExplainsCoexistenceWithoutStoppingOemServices()
    {
        var viewModel = CreateViewModel(officialConsoleRunningProbe: () => true);

        await viewModel.RefreshConflictServicesAsync(CancellationToken.None);

        Assert.True(viewModel.IsOfficialConsoleRunning);
        Assert.Equal("RevoHelper可以与官方控制台共存，不会停用或禁用它们", viewModel.OfficialConsoleInstructionText);
        Assert.DoesNotContain("请关闭官方前台", viewModel.OfficialConsoleInstructionText, StringComparison.Ordinal);
    }

    // A user opened the official console after RevoHelper had started; settings kept saying
    // it was not running because the status was only read once at startup.
    [Fact]
    public async Task OpeningSettings_ChecksTheOfficialConsoleAgain()
    {
        var running = false;
        var viewModel = CreateViewModel(officialConsoleRunningProbe: () => running);
        await viewModel.RefreshConflictServicesAsync(CancellationToken.None);
        Assert.False(viewModel.IsOfficialConsoleRunning);

        running = true;
        viewModel.OpenSettings();
        Assert.True(viewModel.IsOfficialConsoleRunning);
        Assert.Equal("正在运行", viewModel.OfficialConsoleStatusText);

        running = false;
        viewModel.CloseDrawer();
        viewModel.OpenSettings();
        Assert.False(viewModel.IsOfficialConsoleRunning);
    }

    // V1.0.8 Snapshot 7: the exit closes the official window and tray once; the long-term switch
    // stays as it was. V1.1.1: the row says what runs, and its button is there only while there is something to exit.
    [Fact]
    public async Task ExitButton_ClosesTheOfficialWindowAndTrayOnce()
    {
        var store = new RecordingSettingsStore();
        var tray = new OfficialFrontendProcess(20336, "SystrayComponent");
        var frontends = new FakeOfficialFrontends(tray);
        var viewModel = CreateViewModel(store: store,
            officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));
        viewModel.OpenSettings();
        Assert.True(viewModel.IsOfficialFrontendRunning);
        Assert.Equal("正在运行", viewModel.OfficialConsoleExitStateText);
        Assert.Equal("退出", viewModel.OfficialConsoleExitButtonText);
        Assert.True(viewModel.CanExitOfficialConsoleNow);
        Assert.True(viewModel.IsOfficialConsoleRunning);

        await viewModel.ExitOfficialConsoleNowAsync();

        Assert.Equal(new[] { tray }, frontends.Closed);
        Assert.False(viewModel.IsOfficialFrontendRunning);
        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
        Assert.False(viewModel.CanExitOfficialConsoleNow);
        Assert.False(viewModel.IsOfficialConsoleRunning);
        Assert.Equal("已退出官方控制台，后台服务保留", viewModel.StatusMessage);
        Assert.False(viewModel.ExitOfficialConsole);
        Assert.NotEqual(true, store.LastSaved?.ExitOfficialConsole);
    }

    [Fact]
    public async Task ExitButton_SaysExitingAndCannotBeClickedAgainMeanwhile()
    {
        using var gate = new ManualResetEventSlim();
        var frontends = new FakeOfficialFrontends(new OfficialFrontendProcess(20336, "SystrayComponent")) { CloseGate = gate };
        var viewModel = CreateViewModel(
            officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));
        viewModel.OpenSettings();

        var exiting = viewModel.ExitOfficialConsoleNowAsync();
        Assert.Equal("正在退出…", viewModel.OfficialConsoleExitStateText);
        Assert.False(viewModel.CanExitOfficialConsoleNow);
        gate.Set();
        await exiting.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
    }

    [Fact]
    public async Task ExitButton_WhenStatusIsUnknown_RechecksBeforeClosingAnyProcess()
    {
        var tray = new OfficialFrontendProcess(7, "SystrayComponent");
        var frontends = new FakeOfficialFrontends { HasUnknown = true };
        var viewModel = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends));
        viewModel.OpenSettings();
        Assert.Equal("状态未知", viewModel.OfficialConsoleExitStateText);
        Assert.Equal("重查", viewModel.OfficialConsoleExitButtonText);
        Assert.True(viewModel.CanExitOfficialConsoleNow);
        Assert.Null(viewModel.IsOfficialConsoleRunning);

        frontends.HasUnknown = false;
        frontends.Start(tray);
        await viewModel.ExitOfficialConsoleNowAsync();

        Assert.Empty(frontends.Closed);
        Assert.Equal("正在运行", viewModel.OfficialConsoleExitStateText);
        Assert.Equal("退出", viewModel.OfficialConsoleExitButtonText);
        Assert.True(viewModel.CanExitOfficialConsoleNow);
        await viewModel.ExitOfficialConsoleNowAsync();
        Assert.Equal(new[] { tray }, frontends.Closed);
        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
    }

    [Fact]
    public async Task ExitButton_WhenWindowsRefuses_LeavesTheRunningConsoleAvailableForRetry()
    {
        var tray = new OfficialFrontendProcess(7, "SystrayComponent");
        var frontends = new FakeOfficialFrontends(tray) { RefuseClose = true };
        var viewModel = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends));
        viewModel.OpenSettings();
        await viewModel.ExitOfficialConsoleNowAsync();
        Assert.Equal("没能退出官方控制台，可以再试一次", viewModel.StatusMessage);
        Assert.True(viewModel.IsOfficialFrontendRunning);
        Assert.True(viewModel.CanExitOfficialConsoleNow);
        frontends.RefuseClose = false;
        await viewModel.ExitOfficialConsoleNowAsync();
        Assert.Equal(new[] { tray }, frontends.Closed);
        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
    }

    [Fact]
    public void OpeningSettings_UsesOneSnapshotForLegacyStatusAndKeepsExitDisabled()
    {
        var frontends = new FakeOfficialFrontends { LegacyRunning = true };
        var fallbackProbes = 0;
        var viewModel = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends),
            officialConsoleRunningProbe: () => { fallbackProbes++; return false; });
        var finds = frontends.Finds;
        var probes = fallbackProbes;

        viewModel.OpenSettings();

        Assert.Equal(finds + 1, frontends.Finds);
        Assert.Equal(probes, fallbackProbes);
        Assert.True(viewModel.IsOfficialConsoleRunning);
        Assert.False(viewModel.CanExitOfficialConsoleNow);
        Assert.Empty(frontends.Closed);
    }

    // Snapshot 8: someone who opens the official console while settings are open finds the exit
    // button there on coming back to the window. With settings closed nothing is checked.
    [Fact]
    public void ComingBackToTheWindow_ChecksTheOfficialConsoleOnlyWhileSettingsAreOpen()
    {
        var frontends = new FakeOfficialFrontends();
        var viewModel = CreateViewModel(
            officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));
        viewModel.OpenSettings();
        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
        Assert.False(viewModel.CanExitOfficialConsoleNow);

        frontends.Start(new OfficialFrontendProcess(7, "SystrayComponent"));
        viewModel.RefreshOfficialConsoleStatusIfSettingsOpen();
        Assert.Equal("正在运行", viewModel.OfficialConsoleExitStateText);
        Assert.True(viewModel.CanExitOfficialConsoleNow);

        viewModel.CloseDrawer();
        var finds = frontends.Finds;
        viewModel.RefreshOfficialConsoleStatusIfSettingsOpen();
        Assert.Equal(finds, frontends.Finds);
    }

    [Fact]
    public async Task ExitButton_SaysWhenTheOfficialConsoleIsNotRunning()
    {
        var viewModel = CreateViewModel(
            officialFrontendExit: new OfficialFrontendExit(new FakeOfficialFrontends(), (_, _) => Task.CompletedTask));

        await viewModel.ExitOfficialConsoleNowAsync();

        Assert.Equal("官方控制台没有在运行", viewModel.StatusMessage);
        Assert.Equal("已退出", viewModel.OfficialConsoleExitStateText);
    }

    [Fact]
    public void TurningOnLongTermExit_SavesTheOptionAndExitsNow()
    {
        var store = new RecordingSettingsStore();
        var tray = new OfficialFrontendProcess(20336, "SystrayComponent");
        var frontends = new FakeOfficialFrontends(tray);
        var viewModel = CreateViewModel(store: store,
            officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));

        viewModel.ExitOfficialConsole = true;

        Assert.True(store.LastSaved?.ExitOfficialConsole);
        Assert.True(SpinWait.SpinUntil(() => viewModel.StatusMessage == "长期退出已打开，官方控制台已退出", TimeSpan.FromSeconds(10)));
        Assert.Equal(new[] { tray }, frontends.Closed);
        Assert.False(viewModel.IsOfficialFrontendRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingLongTermExit_DuringAnExit_HonorsTheLatestChoice(bool enableAgain)
    {
        using var gate = new ManualResetEventSlim();
        var tray = new OfficialFrontendProcess(7, "SystrayComponent");
        var frontends = new FakeOfficialFrontends(tray) { CloseGate = gate };
        var viewModel = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends));
        viewModel.OpenSettings();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        viewModel.ExitOfficialConsole = true;
        try
        {
            await frontends.CloseStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            viewModel.ExitOfficialConsole = false;
            if (enableAgain) viewModel.ExitOfficialConsole = true;
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(viewModel.OfficialConsoleExitStateText) &&
                    viewModel.OfficialConsoleExitStateText != "正在退出…")
                    finished.TrySetResult();
            };
        }
        finally
        {
            gate.Set();
        }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(enableAgain, viewModel.ExitOfficialConsole);
        if (enableAgain)
        {
            Assert.Equal(new[] { tray }, frontends.Closed);
            Assert.Equal("长期退出已打开，官方控制台已退出", viewModel.StatusMessage);
        }
        else
        {
            Assert.Empty(frontends.Closed);
            Assert.Equal("长期退出已关闭", viewModel.StatusMessage);
        }
    }

    // With long-term exit on and RevoHelper started with Windows, the official tray appears later.
    [Fact]
    public void StartOfficialConsoleWatch_ClosesATrayThatStartsAfterSignIn()
    {
        var frontends = new FakeOfficialFrontends();
        var delays = 0;
        var exit = new OfficialFrontendExit(frontends, (_, _) =>
        {
            if (Interlocked.Increment(ref delays) == 2) frontends.Start(new OfficialFrontendProcess(7, "SystrayComponent"));
            return Task.CompletedTask;
        });
        var viewModel = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true), officialFrontendExit: exit);

        viewModel.StartOfficialConsoleWatch();

        Assert.True(SpinWait.SpinUntil(() => frontends.Closed.Count == 1, TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurningOffLongTermExit_OrBeginningShutdown_StopsTheStartupWatch(bool beginShutdown)
    {
        var store = new RecordingSettingsStore();
        var frontends = new FakeOfficialFrontends();
        var waiting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exit = new OfficialFrontendExit(frontends, async (_, token) =>
        {
            waiting.TrySetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        var viewModel = CreateViewModel(store: store, settings: new ApplicationSettings(ExitOfficialConsole: true),
            officialFrontendExit: exit);
        viewModel.StartOfficialConsoleWatch();
        var watchToken = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        frontends.Start(new OfficialFrontendProcess(9, "SystrayComponent"));
        if (beginShutdown)
            viewModel.BeginShutdown();
        else
            viewModel.ExitOfficialConsole = false;

        Assert.True(watchToken.IsCancellationRequested);
        if (beginShutdown)
            Assert.True(viewModel.ExitOfficialConsole);
        else
        {
            Assert.False(store.LastSaved?.ExitOfficialConsole);
            Assert.Equal("长期退出已关闭", viewModel.StatusMessage);
        }
        Assert.Empty(frontends.Closed);
    }

    // After a wake or a restart the official service opens its tray again by itself.
    [Fact]
    public void WatchOfficialTrayAgain_ClosesTheTrayTheServiceOpens_AndLeavesTheWindow()
    {
        var window = new OfficialFrontendProcess(3, "CCUWinUI");
        var frontends = new FakeOfficialFrontends(window);
        var delays = 0;
        var exit = new OfficialFrontendExit(frontends, (_, _) =>
        {
            if (Interlocked.Increment(ref delays) == 2) frontends.Start(new OfficialFrontendProcess(7, "SystrayComponent"));
            return Task.CompletedTask;
        });
        var viewModel = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true), officialFrontendExit: exit);

        Assert.True(viewModel.WatchOfficialTrayAgain());

        Assert.True(SpinWait.SpinUntil(() => frontends.Closed.Count == 1, TimeSpan.FromSeconds(10)));
        Assert.Equal("SystrayComponent", frontends.Closed[0].Name);
        Assert.Contains(window, frontends.Find().Targets);
    }

    [Theory]
    [InlineData("GCU reconnected")]
    [InlineData("display on")]
    [InlineData("unlock")]
    public async Task DesktopReturnChecksOnlyTheTrayWhenLongTermExitIsEnabled(string source)
    {
        var tray = new OfficialFrontendProcess(1, "SystrayComponent");
        var window = new OfficialFrontendProcess(2, "CCUWinUI");
        var processes = new FakeOfficialFrontends(window, tray);
        var exit = new OfficialFrontendExit(processes, (_, token) => Task.Delay(Timeout.Infinite, token));
        var off = CreateViewModel(officialFrontendExit: exit);
        await off.OnDesktopReturnAsync(source);
        Assert.Equal(0, processes.Finds);

        var on = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true), officialFrontendExit: exit);
        await on.OnDesktopReturnAsync(source);
        Assert.True(SpinWait.SpinUntil(() => processes.Closed.Count == 1, TimeSpan.FromSeconds(10)));
        on.BeginShutdown();
        Assert.Equal(tray, Assert.Single(processes.Closed));
    }

    // A wake while a watch runs gives that watch more time for the tray; no second watch starts.
    [Fact]
    public async Task WatchOfficialTrayAgain_GivesAWatchAlreadyRunningMoreTime_AndNeedsLongTermExit()
    {
        var frontends = new FakeOfficialFrontends(new OfficialFrontendProcess(1, "SystrayComponent"));
        var off = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));
        Assert.False(off.WatchOfficialTrayAgain());
        Assert.Empty(frontends.Closed);

        var waits = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watched = new FakeOfficialFrontends();
        var exit = new OfficialFrontendExit(watched, async (_, token) =>
        {
            Interlocked.Increment(ref waits);
            waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        var on = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true), officialFrontendExit: exit);
        on.StartOfficialConsoleWatch();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(on.WatchOfficialTrayAgain());
        Assert.True(on.WatchOfficialTrayAgain());
        await Task.Delay(200);
        Assert.Equal(1, Volatile.Read(ref waits));
        Assert.Equal(1, watched.Finds);
        on.BeginShutdown();
        Assert.False(on.WatchOfficialTrayAgain());
    }

    // A watch that has ended is not given more time: a new one looks for the tray.
    [Fact]
    public void WatchOfficialTrayAgain_AfterAWatchHasEnded_StartsANewOne()
    {
        var frontends = new FakeOfficialFrontends();
        var viewModel = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true),
            officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));
        viewModel.StartOfficialConsoleWatch();
        Assert.True(SpinWait.SpinUntil(() => frontends.Finds == 19, TimeSpan.FromSeconds(10)));

        frontends.Start(new OfficialFrontendProcess(7, "SystrayComponent"));
        Assert.True(viewModel.WatchOfficialTrayAgain());

        Assert.True(SpinWait.SpinUntil(() => frontends.Closed.Count == 1, TimeSpan.FromSeconds(10)));
    }

    // A reconnect of the same service after a watch has ended continues that watch's close budget, so a tray that
    // keeps coming back is not fought again. A return to the desktop gives it a few closes of its own.
    [Fact]
    public void WatchOfficialTrayAgain_SameServiceAfterAWatchEnded_ContinuesItsCloseBudget()
    {
        var clock = new SettableClock();
        var frontends = new FakeOfficialFrontends();
        int trays = 0, waits = 0;
        var exit = new OfficialFrontendExit(frontends, (_, _) =>
        {
            // Between rounds: the service opens its tray again after every close.
            if (frontends.Closed.Count == Volatile.Read(ref trays))
                frontends.Start(new OfficialFrontendProcess(100 + Interlocked.Increment(ref trays), "SystrayComponent"));
            Interlocked.Increment(ref waits);
            return Task.CompletedTask;
        }, timeProvider: clock);
        var viewModel = CreateViewModel(settings: new ApplicationSettings(ExitOfficialConsole: true), officialFrontendExit: exit);

        // Three closes, and the round of the third has ended: the fourth tray is up.
        Assert.True(viewModel.WatchOfficialTrayAgain("display on"));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref trays) == 4, TimeSpan.FromSeconds(10)));
        Assert.Equal(OfficialFrontendExit.MaximumClosesPerName, frontends.Closed.Count);

        // Past that watch's time, the same service reconnects: the rounds that follow close nothing more.
        clock.Advance(TimeSpan.FromMinutes(4));
        var before = Volatile.Read(ref waits);
        Assert.True(viewModel.WatchOfficialTrayAgain("GCU reconnected", renewBudget: false));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref waits) >= before + 3, TimeSpan.FromSeconds(10)));
        Assert.Equal(OfficialFrontendExit.MaximumClosesPerName, frontends.Closed.Count);

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.True(viewModel.WatchOfficialTrayAgain("display on"));
        Assert.True(SpinWait.SpinUntil(() => frontends.Closed.Count == 2 * OfficialFrontendExit.MaximumClosesPerName,
            TimeSpan.FromSeconds(10)));
        viewModel.BeginShutdown();
    }

    private sealed class SettableClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UnixEpoch.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }

    [Fact]
    public void StartOfficialConsoleWatch_LeavesTheOfficialConsoleAloneWhileLongTermExitIsOff()
    {
        var frontends = new FakeOfficialFrontends(new OfficialFrontendProcess(1, "SystrayComponent"));
        var viewModel = CreateViewModel(officialFrontendExit: new OfficialFrontendExit(frontends, (_, _) => Task.CompletedTask));

        viewModel.StartOfficialConsoleWatch();

        Assert.False(viewModel.ExitOfficialConsole);
        Assert.Empty(frontends.Closed);
    }

    [Fact]
    public void UpdateConflictServices_ReplacesPreviousDetectionSnapshot()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.UpdateConflictServices(
        [
            new("XtuService", "Intel XTU Service", true, true, "正在运行")
        ]);
        viewModel.UpdateConflictServices(
        [
            new("XtuService", "Intel XTU Service", false, true, "已停止"),
            new("dptftcs", "Intel Dynamic Tuning", true, true, "正在运行")
        ]);

        Assert.Equal(2, viewModel.ConflictServices.Count);
        Assert.False(viewModel.ConflictServices[0].IsRunning);
        Assert.True(viewModel.ConflictServices[1].IsRunning);
    }

    [Fact]
    public async Task StopSelectedConflictServices_StopsOnlySelectedRunningServicesAndRefreshesStatus()
    {
        var manager = new RecordingConflictServiceManager
        {
            DetectionResult =
            [
                new("XtuService", "Intel XTU Service", false, true, "已停止"),
                new("dptftcs", "Intel Dynamic Tuning", false, true, "已停止")
            ]
        };
        var viewModel = CreateViewModel(conflictServiceManager: manager);
        viewModel.UpdateConflictServices(
        [
            new("XtuService", "Intel XTU Service", true, true, "正在运行"),
            new("dptftcs", "Intel Dynamic Tuning", false, true, "已停止")
        ]);
        viewModel.ConflictServices[0].IsSelected = true;
        viewModel.ConflictServices[1].IsSelected = true;

        Assert.True(viewModel.CanStopSelectedConflictServices);
        Assert.True(viewModel.CanRestoreSelectedConflictServices);
        await viewModel.StopSelectedConflictServicesAsync(CancellationToken.None);

        Assert.Equal(["XtuService"], manager.StoppedServices);
        Assert.All(viewModel.ConflictServices, service => Assert.False(service.IsRunning));
        Assert.Contains("停止", viewModel.ConflictServiceOperationStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreSelectedConflictServices_StartsOnlySelectedStoppedServices()
    {
        var manager = new RecordingConflictServiceManager
        {
            DetectionResult =
            [
                new("ipfsvc", "Intel Innovation Platform Framework", true, true, "正在运行")
            ]
        };
        var viewModel = CreateViewModel(conflictServiceManager: manager);
        viewModel.UpdateConflictServices(
        [
            new("ipfsvc", "Intel Innovation Platform Framework", false, true, "已停止")
        ]);
        viewModel.ConflictServices[0].IsSelected = true;

        await viewModel.RestoreSelectedConflictServicesAsync(CancellationToken.None);

        Assert.Equal(["ipfsvc"], manager.RestoredServices);
        Assert.True(viewModel.ConflictServices[0].IsRunning);
        Assert.Contains("恢复", viewModel.ConflictServiceOperationStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopSelectedConflictServices_WhenOperationFails_ShowsFailureAndReenablesAction()
    {
        var manager = new RecordingConflictServiceManager
        {
            OperationException = new InvalidOperationException("access denied"),
            DetectionResult = [new("XtuService", "Intel XTU Service", true, true, "正在运行")]
        };
        var viewModel = CreateViewModel(conflictServiceManager: manager);
        viewModel.UpdateConflictServices(
        [
            new("XtuService", "Intel XTU Service", true, true, "正在运行")
        ]);
        viewModel.ConflictServices[0].IsSelected = true;

        await viewModel.StopSelectedConflictServicesAsync(CancellationToken.None);

        Assert.Contains("access denied", viewModel.ConflictServiceOperationStatusText, StringComparison.Ordinal);
        Assert.True(viewModel.CanStopSelectedConflictServices);
    }

    [Fact]
    public async Task Snapshot4_ServiceCommandSuccessWithoutTargetStateDoesNotClaimStopped()
    {
        var manager = new RecordingConflictServiceManager
        {
            DetectionResult = [new("XtuService", "Intel XTU Service", true, true, "正在运行")]
        };
        var vm = CreateViewModel(conflictServiceManager: manager);
        vm.UpdateConflictServices(manager.DetectionResult);
        vm.ConflictServices[0].IsSelected = true;

        await vm.StopSelectedConflictServicesAsync(default);

        Assert.True(vm.ConflictServices[0].IsRunning);
        Assert.DoesNotContain("所选服务已停止", vm.ConflictServiceOperationStatusText);
        Assert.Contains("XtuService", vm.ConflictServiceOperationStatusText);
    }

    [Fact]
    public async Task Snapshot4_ServiceDetectionFailureIsNotOverwrittenBySuccess()
    {
        var manager = new RecordingConflictServiceManager
        {
            DetectionException = new InvalidOperationException("simulated snapshot failure")
        };
        var vm = CreateViewModel(conflictServiceManager: manager);
        vm.UpdateConflictServices([new("XtuService", "Intel XTU Service", true, true, "正在运行")]);
        vm.ConflictServices[0].IsSelected = true;

        await vm.StopSelectedConflictServicesAsync(default);

        Assert.DoesNotContain("所选服务已停止", vm.ConflictServiceOperationStatusText);
        Assert.Contains("simulated snapshot failure", vm.ConflictServiceOperationStatusText);
    }

    [Fact]
    public async Task Snapshot4_PartialServiceFailureRefreshesActualStatesAndPreservesError()
    {
        var manager = new RecordingConflictServiceManager
        {
            OperationException = new InvalidOperationException("ipfsvc access denied"),
            DetectionResult = [
                new("XtuService", "Intel XTU Service", false, true, "已停止"),
                new("ipfsvc", "Intel Innovation Platform Framework", true, true, "正在运行")]
        };
        var vm = CreateViewModel(conflictServiceManager: manager);
        vm.UpdateConflictServices([
            new("XtuService", "Intel XTU Service", true, true, "正在运行"),
            new("ipfsvc", "Intel Innovation Platform Framework", true, true, "正在运行")]);
        foreach (var service in vm.ConflictServices) service.IsSelected = true;

        await vm.StopSelectedConflictServicesAsync(default);

        Assert.False(vm.ConflictServices[0].IsRunning);
        Assert.True(vm.ConflictServices[1].IsRunning);
        Assert.All(vm.ConflictServices, service => Assert.True(service.IsSelected));
        Assert.Contains("ipfsvc access denied", vm.ConflictServiceOperationStatusText);
    }

    [Fact]
    public async Task Snapshot4_ModeDiagnosticsIdentifyDirectFailureAndActualPresentation()
    {
        var logs = new List<string>();
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh)) { RejectApply = true };
        var vm = CreateViewModel(platformModeController: platform,
            diagnostic: (area, message) => logs.Add($"{area}: {message}"));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Contains(logs, line => line.Contains("request=1") && line.Contains("target=Balanced"));
        Assert.Contains(logs, line => line.Contains("route=mode-only"));
        Assert.Contains(logs, line => line.Contains("simulated mode failure"));
        Assert.Contains(logs, line => line.Contains("confirmed=TurboHigh"));
    }

    [Fact]
    public async Task Snapshot4_ModeDiagnosticsRecordPreparationBlockWithoutModeWrite()
    {
        var logs = new List<string>();
        var charge = new Snapshot3ChargeController { RecoveryStillPending = true };
        charge.Set(new(RecoveryPending: true));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh));
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            diagnostic: (area, message) => logs.Add($"{area}: {message}"));

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Contains(logs, line => line.Contains("prepare-blocked") && line.Contains("限充恢复未完成"));
        Assert.DoesNotContain(logs, line => line.Contains("route="));
    }

    [Fact]
    public async Task Snapshot4_ThrowingDiagnosticsCannotPreventModeChange()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.TurboHigh));
        var vm = CreateViewModel(platformModeController: platform,
            diagnostic: (_, _) => throw new IOException("simulated diagnostics failure"));

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
    }

    [Fact]
    public void ApplyRuntimeCapabilities_ExposesOnlyConfirmedHardwareFeatures()
    {
        var viewModel = CreateViewModel(platformModeController: new RecordingPlatformModeController(new(PlatformMode.Balanced)));
        var identity = CreateDashboard().Identity;
        var features = Enum.GetValues<HardwareFeature>().ToDictionary(
            feature => feature,
            feature => new HardwareFeatureCapability(
                feature,
                feature is HardwareFeature.OemPlatformModes or
                    HardwareFeature.OemFanCurves or
                    HardwareFeature.WindowsProcessorPolicy
                    ? CapabilityAvailability.Available
                    : CapabilityAvailability.Unverified,
                "test"));
        var snapshot = new RuntimeCapabilitySnapshot(
            identity,
            features,
            new HashSet<PlatformMode> { PlatformMode.Office, PlatformMode.Custom },
            []);

        viewModel.ApplyRuntimeCapabilities(snapshot);

        Assert.True(viewModel.CanUseOfficeMode);
        Assert.True(viewModel.CanUseBalancedMode);
        Assert.True(viewModel.CanUseCustomMode);
        Assert.True(viewModel.CanOpenFanAdjustment);
        Assert.True(viewModel.CanOpenPerformanceAdjustment);
        Assert.False(viewModel.CanOpenGpuOutput);
        Assert.False(viewModel.CanOpenLighting);
        Assert.False(viewModel.CanOpenLiquidCooling);
        Assert.Equal("test", viewModel.GpuOutputAvailabilityReason);
    }

    [Fact]
    public void GpuOutputDrawer_RemainsOpenableWhenControllerIsWiredBeforeRuntimeEvidenceArrives()
    {
        var controller = new RecordingGpuOutputModeController(new(
            GpuOutputMode.Hybrid,
            new(true, true, true)));
        var viewModel = CreateViewModel(gpuOutputModeController: controller);

        Assert.True(viewModel.CanOpenGpuOutput);
    }

    [Fact]
    public void OemPowerLimitEditing_IsExposedOnlyForConfirmedCustomMode()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var features = Enum.GetValues<HardwareFeature>().ToDictionary(
            feature => feature,
            feature => new HardwareFeatureCapability(
                feature,
                feature is HardwareFeature.OemPlatformModes or
                    HardwareFeature.OemCpuPowerLimits or
                    HardwareFeature.WindowsProcessorPolicy
                    ? CapabilityAvailability.Available
                    : CapabilityAvailability.Unverified,
                "test"));
        viewModel.ApplyRuntimeCapabilities(new(
            CreateDashboard().Identity,
            features,
            new HashSet<PlatformMode> { PlatformMode.Office, PlatformMode.Balanced, PlatformMode.Custom },
            []));

        Assert.False(viewModel.CanEditOemPowerLimits);
        Assert.Contains("官方预设", viewModel.OemPowerLimitAvailabilityReason, StringComparison.Ordinal);

        viewModel.SelectProfile("custom");

        Assert.True(viewModel.CanEditOemPowerLimits);
    }

    [Fact]
    public void AppVersionText_UsesV105Identity()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        Assert.Equal("V1.1.1", viewModel.ReleaseVersionText);
        Assert.Equal("V1.1.1", viewModel.ReleaseBadgeText);
        Assert.Equal("RevoHelper V1.1.1 · 免费使用", viewModel.AppVersionText);
    }

    [Fact]
    public void UiLanguage_WhenEnglishIsSelected_PersistsAndUpdatesPrimaryCopy()
    {
        var store = new RecordingSettingsStore();
        var viewModel = CreateViewModel(store: store);

        Assert.Equal("笔记本性能模式调度", viewModel.UiCopy.HomeTitle);

        viewModel.SelectedUiLanguageCode = "en-US";
        viewModel.OpenPerformance();

        Assert.Equal("en-US", store.LastSaved?.UiLanguageCode);
        Assert.Equal("Laptop performance profiles", viewModel.UiCopy.HomeTitle);
        Assert.Equal("Performance", viewModel.DrawerTitle);
        Assert.Equal("Tuning", viewModel.UiCopy.PerformanceEntryTitle);   // the home button is too narrow for "Performance"
        Assert.Equal("RevoHelper V1.1.1 · Free to use", viewModel.AppVersionText);
    }

    [Fact]
    public void ApplyTelemetry_IdenticalVisibleValuesKeepRowAndChangedValuesStillUpdate()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        var sample = new HardwareTelemetrySnapshot(DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 20, 60, 30, 3000)]);
        viewModel.ApplyTelemetry(sample);
        var row = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        var changes = 0;
        viewModel.Devices.CollectionChanged += (_, _) => changes++;
        viewModel.ApplyTelemetry(sample with { CapturedAt = sample.CapturedAt.AddSeconds(1) });
        Assert.Same(row, viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu));
        Assert.Equal(0, changes);
        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(sample.CapturedAt.AddSeconds(2),
            [new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 40, 60, 30, 3000)]));
        Assert.Equal(1, changes);
        Assert.Equal("40%", viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu).Usage);
    }

    [Fact]
    public void ApplyTelemetry_UpdatesMatchingRowsAndKeepsIdentityText()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var originalCpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            new DateTimeOffset(2026, 8, 9, 3, 4, 5, TimeSpan.FromHours(8)),
            [new DeviceTelemetry(DeviceKind.Cpu, originalCpu.Model, 31.5, 61.8, 37.6, 3899.6)]));

        var updatedCpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        Assert.Equal(originalCpu.Model, updatedCpu.Model);
        Assert.Equal(originalCpu.Details, updatedCpu.Details);
        Assert.Equal("32%", updatedCpu.Usage);
        Assert.Equal("62°C", updatedCpu.Temperature);
        Assert.Equal("38 W", updatedCpu.Power);
        Assert.Equal("3900 MHz", updatedCpu.Frequency);
        Assert.Contains("03:04:05", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyTelemetry_OnlyFallsBackToKindWhenThereIsOneCandidate()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        var gpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.DiscreteGpu);
        var secondGpu = gpu with { Model = "Second GPU" };
        viewModel.Devices.Add(secondGpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.Cpu, "Different CPU label", 22, 60, 30, 3000),
             new DeviceTelemetry(DeviceKind.DiscreteGpu, "Unknown GPU label", 99, 70, 100, 1500)]));

        Assert.Equal("22%", viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu).Usage);
        Assert.Same(gpu, viewModel.Devices.Single(device => device.Model == gpu.Model));
        Assert.Same(secondGpu, viewModel.Devices.Single(device => device.Model == secondGpu.Model));

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.DiscreteGpu, "SECOND GPU", 33, 60, 50, 1200)]));

        Assert.Equal("33%", viewModel.Devices.Single(device => device.Model == secondGpu.Model).Usage);
        Assert.Same(gpu, viewModel.Devices.Single(device => device.Model == gpu.Model));
        Assert.Equal(cpu.Model, viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu).Model);
    }

    [Theory]
    [InlineData("AMD Radeon(TM) 610M")]
    [InlineData("AMD Radeon 780M Graphics")]
    public void ApplyTelemetry_AmdIntegratedRadeonReceivesItsReadings(string windowsName)
    {
        // A user's Radeon 610M row stayed N/A: Windows' name made it UnknownGpu while
        // LibreHardwareMonitor reported it as integrated, so the readings never matched.
        var viewModel = new MainWindowViewModel(HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "Test", "Test", "AMD Ryzen 9 9955HX 16-Core Processor", "test", 16, 32),
            [windowsName, "NVIDIA GeForce RTX 5070 Ti Laptop GPU"]));

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
        [
            new DeviceTelemetry(DeviceKind.Cpu, "AMD Ryzen 9 9955HX 16-Core Processor", 18, 63, 40, 4200),
            new DeviceTelemetry(DeviceKind.IntegratedGpu, windowsName, 12, null, null, null),
            new DeviceTelemetry(DeviceKind.DiscreteGpu, "NVIDIA GeForce RTX 5070 Ti Laptop GPU", 30, 50, 60, 1500)
        ]));

        var integrated = viewModel.Devices.Single(device => device.Model.Contains("Radeon", StringComparison.Ordinal));
        Assert.Equal(DeviceKind.IntegratedGpu, integrated.Kind);
        Assert.Equal("12%", integrated.Usage);
        Assert.Equal("63°C", integrated.Temperature); // Shares the CPU package temperature, as Intel iGPUs do.
        Assert.Equal("30%", viewModel.Devices.Single(device => device.Kind is DeviceKind.DiscreteGpu).Usage);
    }

    [Fact]
    public async Task ObservePlatformMode_BasicTurboShowsNeitherStrategyUntilOneIsOn()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        await viewModel.ObservePlatformModeAsync(new PlatformModeSelection(PlatformMode.TurboQuiet) { IsBasicTurbo = true }, default);

        Assert.Equal("turbo", viewModel.SelectedProfileId);
        Assert.True(viewModel.IsBasicTurboActive);
        Assert.Equal("当前：狂暴模式", viewModel.CurrentFanProfileLabel);
        // Switching still treats basic Turbo as quiet, exactly as before.
        Assert.Equal(new PlatformModeSelection(PlatformMode.TurboQuiet), viewModel.ConfirmedPlatformSelection);
        Assert.Equal(TurboStrategy.Quiet, viewModel.SelectedTurboStrategy);

        await viewModel.ObservePlatformModeAsync(new PlatformModeSelection(PlatformMode.TurboQuiet), default);
        Assert.False(viewModel.IsBasicTurboActive);

        await viewModel.ObservePlatformModeAsync(new PlatformModeSelection(PlatformMode.TurboQuiet) { IsBasicTurbo = true }, default);
        await viewModel.ObservePlatformModeAsync(new PlatformModeSelection(PlatformMode.TurboHigh), default);
        Assert.False(viewModel.IsBasicTurboActive);
        Assert.Equal(TurboStrategy.HighEfficiency, viewModel.SelectedTurboStrategy);
    }

    [Fact]
    public void ApplyTelemetry_SameAdapterNameWinsWhenTheKindsWereGuessedDifferently()
    {
        var viewModel = new MainWindowViewModel(HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "Test", "Test", "Intel(R) Core(TM) Ultra 9 275HX", "test", 24, 24),
            ["Example Graphics 9000"]));
        Assert.Equal(DeviceKind.UnknownGpu, viewModel.Devices[1].Kind);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.IntegratedGpu, "Example(TM) Graphics 9000", 7, null, null, null)]));

        Assert.Equal("7%", viewModel.Devices[1].Usage);
    }

    [Fact]
    public void ReportTelemetryUnavailable_PreservesLastGoodReadings()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 20, 60, 30, 3000)]));

        viewModel.ReportTelemetryUnavailable("sensor offline");

        var unchanged = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        Assert.Equal("20%", unchanged.Usage);
        Assert.Equal("60°C", unchanged.Temperature);
        Assert.Contains("暂不可用", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyTelemetry_ShowsHighestPerformanceAndEfficiencyClocksSeparately()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [new DeviceTelemetry(
                DeviceKind.Cpu,
                cpu.Model,
                19,
                61,
                40,
                null,
                PerformanceCoreFrequencyMhz: 5187,
                EfficiencyCoreFrequencyMhz: 1995)]));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        Assert.Equal("P 5187 MHz\nE 1995 MHz", updated.Frequency);
    }

    [Fact]
    public void ApplyTelemetry_IntegratedGpuWithoutOwnTemperature_SharesCpuPackageTemperature()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        var integratedGpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.IntegratedGpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [
                new DeviceTelemetry(DeviceKind.IntegratedGpu, integratedGpu.Model, 46, null, 1, 1400),
                new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 18, 63, 24, null)
            ]));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.IntegratedGpu);
        Assert.Equal("63°C", updated.Temperature);
        Assert.Equal(string.Empty, updated.Details);
    }

    [Fact]
    public void ApplyTelemetry_IntegratedGpuWithOwnTemperature_KeepsIndependentReading()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        var integratedGpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.IntegratedGpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [
                new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 18, 63, 24, null),
                new DeviceTelemetry(DeviceKind.IntegratedGpu, integratedGpu.Model, 46, 51, 1, 1400)
            ]));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.IntegratedGpu);
        Assert.Equal("51°C", updated.Temperature);
        Assert.Equal(string.Empty, updated.Details);
    }

    [Fact]
    public void ApplyTelemetry_DiscreteGpuWithDedicatedMemory_ShowsPhysicalVramCapacity()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var discreteGpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.DiscreteGpu);

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [new DeviceTelemetry(
                DeviceKind.DiscreteGpu,
                discreteGpu.Model,
                40,
                44,
                48,
                1050,
                DedicatedMemoryMegabytes: 24463)]));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.DiscreteGpu);
        Assert.Equal("24 GB 显存", updated.Details);
    }

    [Fact]
    public void ApplyOemCpuStatus_FillsMissingTemperatureWithoutErasingOtherTelemetry()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 20, null, null, 3000)]));

        viewModel.ApplyOemCpuStatus(new OemCpuStatus(57, 99, 9999));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        Assert.Equal("20%", updated.Usage);
        Assert.Equal("57°C", updated.Temperature);
        Assert.Equal("3000 MHz", updated.Frequency);
    }

    [Fact]
    public void ApplyTelemetry_MissingCpuTemperature_DoesNotEraseLastOemTemperature()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var cpu = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        viewModel.ApplyOemCpuStatus(new OemCpuStatus(57, 10, 2000));

        viewModel.ApplyTelemetry(new HardwareTelemetrySnapshot(
            DateTimeOffset.Now,
            [new DeviceTelemetry(DeviceKind.Cpu, cpu.Model, 20, null, null, null)]));

        var updated = viewModel.Devices.Single(device => device.Kind is DeviceKind.Cpu);
        Assert.Equal("57°C", updated.Temperature);
    }

    [Fact]
    public void ApplyFanTable_WithoutController_KeepsHardwareApplyDisabled()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.ApplyFanTable(CreateFanTable());

        Assert.Equal(16, viewModel.FanPoints.Count);
        Assert.True(viewModel.IsFanCurveValid);
        Assert.False(viewModel.IsFanApplyEnabled);
        Assert.Contains("已读取", viewModel.FanStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyFanCurveAsync_WithLiveController_WritesEditedCurveAndResponseSettings()
    {
        var fan = new RecordingFanController(CreateFanTable(), new(true, true, 18));
        var viewModel = CreateViewModel(fanController: fan);
        viewModel.SelectProfile("custom");
        await viewModel.OpenFanCurveAsync(CancellationToken.None);
        viewModel.FanPoints[0].DutyPercent += 3;
        viewModel.IsFanIndependentOutputEnabled = false;
        viewModel.IsFanTransitionSensitivityEnabled = true;
        viewModel.FanTransitionSensitivity = 24;

        await viewModel.ApplyFanCurveAsync(CancellationToken.None);

        Assert.True(viewModel.IsFanApplyEnabled);
        Assert.NotNull(fan.LastAppliedTable);
        Assert.Equal(viewModel.FanPoints[0].DutyPercent, fan.LastAppliedTable!.Cpu[0].DutyPercent);
        Assert.Equal(new FanResponseSettings(false, true, 24), fan.LastAppliedResponse);
        Assert.Contains("回读确认", viewModel.FanStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyFanCurveAsync_InOemPresetMode_DoesNotWriteFirmwareLockedCurve()
    {
        var fan = new RecordingFanController(CreateFanTable(), new(true, true, 18));
        var viewModel = CreateViewModel(fanController: fan);
        viewModel.SelectProfile("balanced");
        await viewModel.OpenFanCurveAsync(CancellationToken.None);

        await viewModel.ApplyFanCurveAsync(CancellationToken.None);

        Assert.Null(fan.LastAppliedTable);
        Assert.Null(fan.LastAppliedResponse);
        Assert.False(viewModel.IsFanApplyEnabled);
        Assert.Contains("自定义模式", viewModel.FanStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void FanTransitionSensitivity_DisplaysOemDelayValueInMilliseconds()
    {
        var viewModel = CreateViewModel();

        viewModel.FanTransitionSensitivity = 24;

        Assert.Equal("24 ms/0.5%", viewModel.FanTransitionSensitivityText);
    }

    [Fact]
    public async Task RestoreOemFanCurveAsync_ReplacesDraftWithConfirmedFactoryReadback()
    {
        var initial = CreateFanTable();
        var restored = initial with
        {
            Cpu = initial.Cpu.Select(point => point with { DutyPercent = Math.Max(point.DutyPercent, 40) }).ToArray()
        };
        var fan = new RecordingFanController(initial, new(true, true, 18)) { RestoredTable = restored };
        var viewModel = CreateViewModel(fanController: fan);
        viewModel.SelectProfile("custom");
        await viewModel.OpenFanCurveAsync(CancellationToken.None);

        await viewModel.RestoreOemFanCurveAsync(CancellationToken.None);

        Assert.Equal(restored.Cpu[0].DutyPercent, viewModel.FanPoints[0].DutyPercent);
        Assert.Contains("原厂默认", viewModel.FanStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreOemFanCurveAsync_InOemPresetMode_DoesNotSendRestoreCommand()
    {
        var fan = new RecordingFanController(CreateFanTable(), new(true, true, 18));
        var viewModel = CreateViewModel(fanController: fan);
        viewModel.SelectProfile("balanced");
        await viewModel.OpenFanCurveAsync(CancellationToken.None);

        await viewModel.RestoreOemFanCurveAsync(CancellationToken.None);

        Assert.Equal(0, fan.RestoreCallCount);
        Assert.Contains("自定义模式", viewModel.FanStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void FanCurveDrafts_RemainIndependentForEachPerformanceProfile()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyFanTable(CreateFanTable());
        var originalDuty = viewModel.FanPoints[0].DutyPercent;

        viewModel.FanPoints[0].DutyPercent = originalDuty + 3;
        viewModel.SelectProfile("office");
        Assert.Equal(originalDuty, viewModel.FanPoints[0].DutyPercent);

        viewModel.FanPoints[0].DutyPercent = originalDuty + 5;
        viewModel.SelectProfile("balanced");
        Assert.Equal(originalDuty + 3, viewModel.FanPoints[0].DutyPercent);

        viewModel.SelectProfile("office");
        Assert.Equal(originalDuty + 5, viewModel.FanPoints[0].DutyPercent);
    }

    [Fact]
    public void TurboFanCurveDrafts_RemainIndependentForQuietAndHighEfficiencyStrategies()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyFanTable(CreateFanTable());
        var originalDuty = viewModel.FanPoints[0].DutyPercent;

        viewModel.SelectTurboStrategy(TurboStrategy.Quiet);
        viewModel.FanPoints[0].DutyPercent = originalDuty + 3;
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        Assert.Equal(originalDuty, viewModel.FanPoints[0].DutyPercent);

        viewModel.FanPoints[0].DutyPercent = originalDuty + 5;
        viewModel.SelectTurboStrategy(TurboStrategy.Quiet);
        Assert.Equal(originalDuty + 3, viewModel.FanPoints[0].DutyPercent);
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        Assert.Equal(originalDuty + 5, viewModel.FanPoints[0].DutyPercent);
    }

    [Fact]
    public void FanCurveNumericInput_IsClampedBetweenAdjacentDutyPoints()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyFanTable(CreateFanTable());

        var edited = viewModel.FanPoints[6];
        var higherTemperatureDuty = viewModel.FanPoints[7].DutyPercent;
        edited.DutyPercent = 100;

        Assert.Equal(higherTemperatureDuty, edited.DutyPercent);
        Assert.True(viewModel.IsFanCurveValid);
    }

    [Fact]
    public void FanCurvePoint_UsesCelsiusUnitLabel()
    {
        var point = new FanCurvePointViewModel(1, 48, 46, 30, _ => { });

        Assert.Equal("48℃", point.TemperatureLabel);
    }

    [Fact]
    public void Constructor_DoesNotAdvertiseTheCompletedAppAsAReadOnlyPreview()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        Assert.DoesNotContain("只读预览", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("尚未接入", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Null(typeof(MainWindowViewModel).GetMethod("PreviewQuickAction"));
    }

    [Fact]
    public void Constructor_SelectsBalancedProfileByDefault()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        Assert.Equal("balanced", viewModel.SelectedProfileId);
        Assert.Equal("当前：平衡模式", viewModel.CurrentFanProfileLabel);
        Assert.Equal("#2185F4", viewModel.FanAccentColor);
        Assert.Equal("#DCEEFF", viewModel.FanAccentSurfaceColor);
    }

    [Fact]
    public void OemFanReferenceCurvesFollowProfileIntentWithoutPretendingToBeWritable()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.SelectProfile("office");
        var office = viewModel.FanPoints.Sum(point => point.DutyPercent);
        viewModel.SelectProfile("balanced");
        var balanced = viewModel.FanPoints.Sum(point => point.DutyPercent);
        viewModel.SelectTurboStrategy(TurboStrategy.Quiet);
        var turboQuiet = viewModel.FanPoints.Sum(point => point.DutyPercent);
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        var turboHigh = viewModel.FanPoints.Sum(point => point.DutyPercent);

        Assert.Equal(11, viewModel.FanPoints.Count);
        Assert.True(office < balanced);
        Assert.InRange(turboQuiet - balanced, 1, 15);
        Assert.True(turboHigh > turboQuiet);
        Assert.False(viewModel.CanEditFanSettings);
        Assert.Contains("参考", viewModel.FanEditingAvailabilityText, StringComparison.Ordinal);
    }

    [Fact]
    public void OemFanReferenceSurfaceIsClearlyMutedWhileCustomEditorRemainsOpaque()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        Assert.Equal(0.55d, viewModel.FanCurveSurfaceOpacity);
        viewModel.SelectProfile("office");
        Assert.Equal(0.55d, viewModel.FanCurveSurfaceOpacity);
        viewModel.SelectProfile("custom");
        Assert.Equal(1d, viewModel.FanCurveSurfaceOpacity);
    }

    [Theory]
    [InlineData("office", "当前：办公模式", "#22A967", "#DDF8E8")]
    [InlineData("balanced", "当前：平衡模式", "#2185F4", "#DCEEFF")]
    [InlineData("custom", "当前：自定义模式", "#C77F00", "#FFF0D8")]
    public void SelectProfile_UpdatesFanEditorModePresentation(
        string profileId,
        string expectedLabel,
        string expectedAccent,
        string expectedSurface)
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        viewModel.SelectProfile(profileId);

        Assert.Equal(expectedLabel, viewModel.CurrentFanProfileLabel);
        Assert.Equal(expectedAccent, viewModel.FanAccentColor);
        Assert.Equal(expectedSurface, viewModel.FanAccentSurfaceColor);
        if (profileId != "balanced")
        {
            Assert.Contains(nameof(MainWindowViewModel.CurrentFanProfileLabel), changes);
            Assert.Contains(nameof(MainWindowViewModel.FanAccentColor), changes);
            Assert.Contains(nameof(MainWindowViewModel.FanAccentSurfaceColor), changes);
        }
    }

    [Theory]
    [InlineData(TurboStrategy.Quiet, "当前：狂暴模式 · 静音")]
    [InlineData(TurboStrategy.HighEfficiency, "当前：狂暴模式 · 高能")]
    public void SelectTurboStrategy_UpdatesCurrentFanProfileLabel(
        TurboStrategy strategy,
        string expectedLabel)
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyRuntimeCapabilities(new(viewModel.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.TurboQuiet, PlatformMode.TurboHigh }, []));

        viewModel.SelectTurboStrategy(strategy);

        Assert.Equal(expectedLabel, viewModel.CurrentFanProfileLabel);
        Assert.Equal("#9339DB", viewModel.FanAccentColor);
        Assert.Equal("#EEDCFF", viewModel.FanAccentSurfaceColor);
    }

    [Fact]
    public void SelectProfile_ChangesLocalSelectionWithoutEnablingHardwareWrites()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.SelectProfile("office");

        Assert.Equal("office", viewModel.SelectedProfileId);
        Assert.Equal(new PerformanceTradeoff(50, 30, 15), viewModel.Tradeoff);
        Assert.True(viewModel.IsReadOnlyPreview);
    }

    [Fact]
    public async Task ApplyPlatformProfileAsync_KeepsRequestedSelectionAfterHardwareReadbackSucceeds()
    {
        var controller = new RecordingPlatformModeController(new(PlatformMode.Office));
        var viewModel = CreateViewModel(platformModeController: controller);
        viewModel.SelectProfile("office");

        var succeeded = await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.True(succeeded);
        Assert.Equal("balanced", viewModel.SelectedProfileId);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), controller.LastApplied);
    }

    [Fact]
    public async Task ApplyPlatformProfileAsync_AppliesLinkedOemPowerAndBoostSchedule()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(35, 55, null));
        var boost = new RecordingBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost, platformModeController: platform);
        viewModel.ApplyCpuPowerLimitProfiles([
            new("office:1", "Mode0_Profile1", "Office", 35, true, 55, true, true),
            new("balanced:1", "Mode1_Profile1", "Balanced", 45, true, 65, true, true)
        ]);

        var succeeded = await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Equal(ProcessorBoostMode.Aggressive, boost.AppliedPolicies.Last().AcMode);
    }

    [Fact]
    public async Task ObservePlatformModeAsync_UpdatesPresentationWithoutWritingAnyPolicy()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var cpu = new RecordingCpuPolicyController(new(35, 55, null));
        var boost = new RecordingBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost, platformModeController: platform);
        viewModel.ApplyCpuPowerLimitProfiles([
            new("office:1", "Mode0_Profile1", "Office", 35, true, 55, true, true),
            new("balanced:1", "Mode1_Profile1", "Balanced", 45, true, 65, true, true)
        ]);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        platform.SetExternal(new(PlatformMode.Office));

        var succeeded = await viewModel.ObservePlatformModeAsync(
            new(PlatformMode.Office), CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Null(platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
        Assert.Equal("office", viewModel.SelectedProfileId);
    }

    [Fact]
    public async Task ObservePlatformModeAsync_WhenBalancedIsObserved_ClearsStaleOfficeFrequencyLimitOnly()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var cpu = new RecordingCpuPolicyController(new(35, 55, null));
        var boost = new RecordingBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        // The Office cap this app applied, over Windows' own "no limit".
        var frequency = new RecordingFrequencyLimitController(
            ProcessorFrequencyLimitPolicy.Uniform(3900)) { Original = ProcessorFrequencyLimitPolicy.Uniform(0) };
        var settings = new ApplicationSettings(
            PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
            {
                ["office:1"] = new(35, 55, ProcessorBoostMode.EfficientEnabled, 3900, true),
                ["balanced:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 0, false)
            });
        var viewModel = CreateViewModel(
            cpuPolicyController: cpu,
            boostController: boost,
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings);

        var succeeded = await viewModel.ObservePlatformModeAsync(
            new(PlatformMode.Balanced), CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Equal("balanced", viewModel.SelectedProfileId);
        // Balanced never set a cap: the Office one is released, and no cap of Balanced's is written.
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.Current);
        Assert.Null(frequency.LastApplied);
        Assert.True(frequency.Releases > 0);
        Assert.Null(platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
    }

    // 12-01: a click in the seconds the charge limit needs to start used to be refused. It now waits for the
    // limit and then switches, and is dropped when the power source or the mode changes meanwhile.
    [Fact]
    public async Task ClickWhileTheChargeLimitStarts_WaitsForItAndThenSwitches()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        string? waiting = null;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 3)
                {
                    waiting = vm!.StatusMessage;
                    Assert.Null(platform.LastApplied);
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", default), vm.StatusMessage);

        Assert.Equal("限充正在启动或切换，完成后切换到平衡模式…", waiting);
        Assert.Equal(PlatformMode.Balanced, platform.LastApplied?.Mode);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    [Fact]
    public async Task ClickWhileTheChargeLimitStarts_IsDroppedWhenThePowerSourceChanges()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2) vm!.NotePowerSourceChanged();
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // The limit finishes in the same poll in which the power source changes: the click still must not run.
    [Fact]
    public async Task ClickWhileTheChargeLimitStarts_IsDroppedWhenItFinishesAsThePowerSourceChanges()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    vm!.NotePowerSourceChanged();
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // A power change while the click still queues behind other performance work cancels it as well.
    [Fact]
    public async Task ClickQueuedBehindOtherWork_IsDroppedWhenThePowerSourceChanges()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = policy =>
            {
                if (policy.AcMaximumMhz != 3600) return Task.CompletedTask;
                entered.TrySetResult();
                return blocked.Task;
            }
        };
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = CreateViewModel(platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        // An observed Office report holds the gate while it writes the Office cap.
        var observation = vm.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var switching = vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);
        vm.NotePowerSourceChanged();
        blocked.SetResult();

        Assert.False(await switching.WaitAsync(TimeSpan.FromSeconds(5)));
        await observation;

        Assert.Null(platform.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // The wait sends nothing, so it must not hold the gate: an exit meanwhile can still restore PL,
    // Boost and frequency, and the click then ends without writing.
    [Fact]
    public async Task ClickWaitingForTheChargeLimit_LeavesTheGateFreeForExitRecovery()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "stuck"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var poll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, token) => poll.Task.WaitAsync(token));
        await vm.InitializePlatformModeAsync(default);
        var switching = vm.ApplyPlatformProfileAsync("balanced", default);
        Assert.False(switching.IsCompleted);

        vm.BeginShutdown();
        Assert.True(vm.TryClaimForExitRecovery());
        poll.SetResult();

        Assert.False(await switching.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(platform.LastApplied);
    }

    // A mode switched elsewhere during the wait cancels the click. Its report was set aside meanwhile, so
    // it is then synced like any external change: its own frequency policy, and no manual mode write.
    [Fact]
    public async Task ClickWhileTheChargeLimitStarts_IsDroppedWhenTheModeChangesElsewhere()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    platform.SetExternal(new(PlatformMode.TurboQuiet));
                    Assert.False(vm!.ObservePlatformModeAsync(new(PlatformMode.TurboQuiet), default).GetAwaiter().GetResult());
                }
                if (polls == 3) charge.Set(new(Enabled: true, LimitPercent: 80));
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("档位已在别处切换，这次档位切换已取消。", vm.StatusMessage);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal("turbo", vm.SelectedProfileId);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // The power source changes while the last read of a click that waited is still out.
    [Fact]
    public async Task ClickThatWaited_IsDroppedWhenThePowerChangesDuringItsLastRead()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readRelease = new TaskCompletionSource<PlatformModeSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var polls = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    platform.ReadOverride = token =>
                    {
                        readEntered.TrySetResult();
                        return readRelease.Task.WaitAsync(token);
                    };
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        var switching = vm.ApplyPlatformProfileAsync("balanced", default);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.NotePowerSourceChanged();
        readRelease.SetResult(new(PlatformMode.Office));

        Assert.False(await switching.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(platform.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
    }

    // Without a mode to compare, a click that waited cannot tell whether it changed meanwhile, so it does not run.
    [Fact]
    public async Task ClickThatWaited_IsDroppedWhenItsLastReadFails()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    platform.ReadOverride = _ => Task.FromResult<PlatformModeSelection?>(null);
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("无法确认当前档位，这次档位切换已取消，请重新选择。", vm.StatusMessage);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // One deadline covers the whole click. Back from a long sleep the limit may have finished, but the click
    // is a minute old by then and does not run.
    [Fact]
    public async Task ClickThatWaitedPastItsDeadline_IsDroppedEvenWhenTheLimitFinishes()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            verificationDelay: (_, _) =>
            {
                if (++polls == 240) charge.Set(new(Enabled: true, LimitPercent: 80));
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("限充等待超过一分钟，这次档位切换已取消，请重新选择。", vm.StatusMessage);
    }

    // The limit finishes and the mode still reads as the one the click was made in, but Fn switches it while the
    // scheduler reads its baselines. The click gives way before its first write, and the mode switched elsewhere
    // is synced like any external change.
    [Fact]
    public async Task ClickThatWaited_GivesWayToASwitchTheSchedulerReads()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var polls = 0;
        var reads = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    // After the wait: the click's own read, the route's read, then the scheduler's baseline.
                    platform.ReadOverride = _ =>
                    {
                        if (++reads == 3) platform.SetExternal(new(PlatformMode.TurboQuiet));
                        return Task.FromResult(platform.Current);
                    };
                }
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal("档位已在别处切换，这次档位切换已取消。", vm.StatusMessage);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // Fn switches while the click's last read is out. The read still answers with the old mode, but the new
    // mode's report was set aside meanwhile: the click gives way to it before its first command.
    [Fact]
    public async Task ClickThatWaited_GivesWayToAReportSetAsideDuringItsLastRead()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    platform.ReadOverride = _ =>
                    {
                        platform.ReadOverride = null;
                        var before = platform.Current;
                        platform.SetExternal(new(PlatformMode.TurboQuiet));
                        Assert.False(vm!.ObservePlatformModeAsync(new(PlatformMode.TurboQuiet), default).GetAwaiter().GetResult());
                        return Task.FromResult(before);
                    };
                }
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Null(platform.LastApplied);
        Assert.Equal("档位已在别处切换，这次档位切换已取消。", vm.StatusMessage);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
    }

    // The click's minute still counts after its last read: it runs out while the scheduler reads its baselines,
    // and the click is dropped before its first write.
    [Fact]
    public async Task ClickThatWaited_IsDroppedWhenItsDeadlinePassesBeforeTheFirstWrite()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        long clock = 0;
        var polls = 0;
        var reads = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            clickClock: () => clock,
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    platform.ReadOverride = _ =>
                    {
                        if (++reads == 3) clock += 61_000;
                        return Task.FromResult(platform.Current);
                    };
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal("限充等待超过一分钟，这次档位切换已取消，请重新选择。", vm.StatusMessage);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
    }

    // A click dropped before its first command reads the mode once more when it ends. Fn switches meanwhile and
    // its report is observed while that read is out; the read itself still answers with the old mode. The newer
    // report decides: the old mode is not confirmed again, and its cap is not written.
    [Fact]
    public async Task ClickThatEndsWithAReadOvertakenByAReport_KeepsTheReportedMode()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 4500, true),
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        var reads = 0;
        platform.ReadOverride = async _ =>
        {
            // The route's read, the scheduler's baseline (the power source changes), then the read at the end.
            if (++reads == 2) vm.NotePowerSourceChanged();
            if (reads != 3) return platform.Current;
            var before = platform.Current;
            platform.SetExternal(new(PlatformMode.TurboQuiet));
            await vm.ObservePlatformModeAsync(new(PlatformMode.TurboQuiet), default);
            return before;
        };

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.True(reads >= 3);
        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(4500), frequency.AppliedPolicies);
    }

    // The read at the end finds Balanced but is slow, and Office, the confirmed mode, is reported again before it
    // returns. That echo is newer than the read: Balanced is not taken, and its cap is not written.
    [Fact]
    public async Task ClickThatEndsWithAReadOvertakenByAnEcho_KeepsTheConfirmedMode()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(65, 65, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        var reads = 0;
        platform.ReadOverride = async _ =>
        {
            // The route's read, the scheduler's baseline (the power source changes), then the read at the end.
            if (++reads == 2) vm.NotePowerSourceChanged();
            if (reads != 3) return platform.Current;
            Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Office), default));
            return new PlatformModeSelection(PlatformMode.Balanced);
        };

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.True(reads >= 3);
        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Office, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Null(frequency.LastApplied);
    }

    // The basic Turbo card sends its own command, outside the scheduler. A click on it that waited still gives way
    // to a switch its route's read finds, though no report of that switch arrived.
    [Fact]
    public async Task BasicTurboClickThatWaited_GivesWayToASwitchItsRouteReads()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var polls = 0;
        var reads = 0;
        var vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            verificationDelay: (_, _) =>
            {
                if (++polls == 2)
                {
                    charge.Set(new(Enabled: true, LimitPercent: 80));
                    // After the wait: the click's own read, then the route's.
                    platform.ReadOverride = _ =>
                    {
                        if (++reads == 2) platform.SetExternal(new(PlatformMode.Balanced));
                        return Task.FromResult(platform.Current);
                    };
                }
                return Task.CompletedTask;
            });
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("turbo", default));

        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal("档位已在别处切换，这次档位切换已取消。", vm.StatusMessage);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // A switch fails, and Fn switches while the read that restores the mode is out. That read still answers with
    // the old mode, but the report set aside meanwhile is newer: the old mode is not confirmed again, and the
    // reported one is read and synced once the click ends. When that read finds nothing, the report is synced.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSwitchWhoseRestoreReadIsOvertaken_KeepsTheReportedMode(bool nextReadFails)
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office)) { RejectApply = true };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = CreateViewModel(platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 4500, true),
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        platform.ReadOverride = async _ => await OvertakeTheRestoreReadAsync(platform, vm, nextReadFails);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(4500), frequency.AppliedPolicies);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // The same when the switch is cancelled: the click still ends by observing the reported mode, and only then
    // rethrows the cancellation.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledSwitchWhoseRestoreReadIsOvertaken_KeepsTheReportedMode(bool nextReadFails)
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = policy => policy == ProcessorFrequencyLimitPolicy.Uniform(3400)
                ? Task.FromException(new OperationCanceledException())
                : Task.CompletedTask
        };
        var vm = CreateViewModel(platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(65, 65, ProcessorBoostMode.Aggressive, 3400, true),
                ["turbo:Quiet"] = new(85, 85, ProcessorBoostMode.Aggressive, 3600, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        platform.ReadOverride = async _ => await OvertakeTheRestoreReadAsync(platform, vm, nextReadFails);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.ApplyPlatformProfileAsync("balanced", default));

        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
        Assert.False(vm.IsPlatformSwitchPending);
    }

    // The first read after the command: Fn switches to TurboQuiet while it is out, and its report is set aside.
    // The read still answers with the mode from before. Later reads find TurboQuiet, or the next one finds nothing.
    private static async Task<PlatformModeSelection?> OvertakeTheRestoreReadAsync(
        RecordingPlatformModeController platform, MainWindowViewModel vm, bool nextReadFails)
    {
        if (platform.ApplyCalls == 0) return platform.Current;
        platform.ReadOverride = nextReadFails
            ? _ =>
            {
                platform.ReadOverride = null;
                return Task.FromResult<PlatformModeSelection?>(null);
            }
            : null;
        var before = platform.Current;
        platform.SetExternal(new(PlatformMode.TurboQuiet));
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.TurboQuiet), default));
        return before;
    }

    // Balanced stays the actual mode throughout. Office is clicked during the delayed recheck of Balanced,
    // which it cuts short, and is then cancelled before sending anything. The recheck is not lost: it runs
    // then, and finds and repairs the cap that was reset meanwhile.
    [Fact]
    public async Task ClickThatInterruptsARecheckButSendsNothing_LeavesTheRecheckToBeDone()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        MainWindowViewModel? vm = null;
        Task<bool>? second = null;
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (delay, token) =>
            {
                if (second is null && platform.LastApplied?.Mode == PlatformMode.Balanced &&
                    delay == TimeSpan.FromSeconds(2))
                {
                    second = vm!.ApplyPlatformProfileAsync("office", CancellationToken.None);
                    vm.NotePowerSourceChanged();
                    return Task.Delay(Timeout.Infinite, token);
                }
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
        Assert.NotNull(second);
        Assert.False(await second!.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(PlatformMode.Balanced, platform.LastApplied?.Mode);
        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(2, frequency.AppliedPolicies.Count(policy => policy == ProcessorFrequencyLimitPolicy.Uniform(3400)));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
    }

    // Balanced confirms its switch while Office is clicked during the final readback, so Balanced skips its
    // recheck. Office is then cancelled before sending anything: the skipped recheck runs and repairs the cap.
    [Fact]
    public async Task SwitchSupersededDuringItsReadback_LeavesItsRecheckOwed()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        MainWindowViewModel? vm = null;
        Task<bool>? second = null;
        platform.ReadOverride = _ =>
        {
            // The scheduler's final readback is the first read after Balanced was written.
            if (second is null && platform.LastApplied?.Mode == PlatformMode.Balanced)
            {
                second = vm!.ApplyPlatformProfileAsync("office", CancellationToken.None);
                vm.NotePowerSourceChanged();
            }
            return Task.FromResult(platform.Current);
        };
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
        Assert.NotNull(second);
        Assert.False(await second!.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(2, frequency.AppliedPolicies.Count(policy => policy == ProcessorFrequencyLimitPolicy.Uniform(3400)));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.LastApplied);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
    }

    // Office is clicked during Balanced's delayed recheck, which it leaves owed. Office reaches the scheduler,
    // and the power source changes while the scheduler reads its baselines: Office is withdrawn before its
    // first write, and the owed recheck of Balanced runs.
    [Fact]
    public async Task ClickWithdrawnWhileTheSchedulerReads_WritesNothingAndRunsTheOwedRecheck()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        MainWindowViewModel? vm = null;
        Task<bool>? second = null;
        var readsAfterSecond = 0;
        platform.ReadOverride = _ =>
        {
            // After Office is clicked, the first read picks the route and the second is the scheduler's baseline.
            if (second is not null && ++readsAfterSecond == 2) vm!.NotePowerSourceChanged();
            return Task.FromResult(platform.Current);
        };
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (delay, token) =>
            {
                if (second is null && platform.LastApplied?.Mode == PlatformMode.Balanced &&
                    delay == TimeSpan.FromSeconds(2))
                {
                    second = vm!.ApplyPlatformProfileAsync("office", CancellationToken.None);
                    return Task.Delay(Timeout.Infinite, token);
                }
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.True(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
        Assert.NotNull(second);
        Assert.False(await second!.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(1, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal(2, frequency.AppliedPolicies.Count(policy => policy == ProcessorFrequencyLimitPolicy.Uniform(3400)));
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);
    }

    // An outside switch to Balanced starts its frequency check. A click arrives during the check's delay and is
    // cancelled by a power change, so it observes Balanced while the old check is still pending. That check
    // will not run: the click waits for it to end and then does the check itself, once.
    [Fact]
    public async Task ClickThatCutsAPendingCheckShort_DoesTheCheckAfterIt()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var firstCheckDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkDelays = 0;
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (delay, _) =>
            {
                if (delay == TimeSpan.FromSeconds(2) && ++checkDelays == 1) return firstCheckDelay.Task;
                if (delay == TimeSpan.FromMilliseconds(250) && ++polls == 2) vm!.NotePowerSourceChanged();
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        platform.SetExternal(new(PlatformMode.Balanced));

        var observed = vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
        var click = vm.ApplyPlatformProfileAsync("office", CancellationToken.None);
        Assert.False(click.IsCompleted);
        firstCheckDelay.SetResult();

        Assert.False(await click.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await observed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Equal([ProcessorFrequencyLimitPolicy.Uniform(3400)], frequency.AppliedPolicies);
        Assert.Equal("供电状态变了，这次档位切换已取消，请重新选择。", vm.StatusMessage);

        // Nothing is left owed: the next report of Balanced writes nothing.
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.Single(frequency.AppliedPolicies);
    }

    // As above, but while the click waits for the old check, the mode changes again to Turbo and that is
    // reported. The click's look at Balanced is out of date by then: it must not bring Balanced back or
    // write its cap.
    [Fact]
    public async Task ClickWaitingOnACutShortCheck_YieldsToANewerReport()
    {
        var charge = new Snapshot3ChargeController();
        charge.Set(new(Busy: true, Message: "starting"));
        using var experiments = new ExperimentalControlsViewModel(chargeController: charge);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var firstCheckDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkDelays = 0;
        var polls = 0;
        MainWindowViewModel? vm = null;
        vm = CreateViewModel(platformModeController: platform, experiments: experiments,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (delay, _) =>
            {
                if (delay == TimeSpan.FromSeconds(2) && ++checkDelays == 1) return firstCheckDelay.Task;
                if (delay == TimeSpan.FromMilliseconds(250) && ++polls == 2) vm!.NotePowerSourceChanged();
                return Task.CompletedTask;
            },
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);
        platform.SetExternal(new(PlatformMode.Balanced));

        var observed = vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
        var click = vm.ApplyPlatformProfileAsync("office", CancellationToken.None);
        Assert.False(click.IsCompleted);
        platform.SetExternal(new(PlatformMode.TurboQuiet));
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.TurboQuiet), CancellationToken.None));
        firstCheckDelay.SetResult();

        Assert.False(await click.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await observed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(PlatformMode.TurboQuiet, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Empty(frequency.AppliedPolicies);
    }

    // The switch is confirmed, but its delayed recheck cannot read the frequency. The check stays owed:
    // the next report of the mode does it, once.
    [Fact]
    public async Task SwitchWhoseDelayedRecheckThrows_LeavesTheCheckOwed()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0),
            ThrowOnReadAfterApply = 2
        };
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
        Assert.Equal(PlatformMode.Balanced, vm.ConfirmedPlatformSelection?.Mode);
        Assert.Contains("频率策略同步失败", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Single(frequency.AppliedPolicies);

        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.Equal(2, frequency.AppliedPolicies.Count(policy => policy == ProcessorFrequencyLimitPolicy.Uniform(3400)));
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.Equal(2, frequency.AppliedPolicies.Count);
    }

    // Balanced with its cap switched off, which is written as 0: these checks have something to write.
    private static ApplicationSettings BalancedCapOff() => new(PerformanceProfiles: new()
    {
        ["balanced:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 0, true)
    });

    // 12-01: opening Performance asks the OEM for its status, and the answer reports the mode already shown.
    // Such an echo starts no check and writes nothing; a real change or a resync still checks.
    [Fact]
    public async Task EchoOfAConfirmedMode_StartsNoCheckButAResyncStillDoes()
    {
        var delays = 0;
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600));
        var vm = CreateViewModel(frequencyLimitController: frequency, settings: BalancedCapOff(),
            verificationDelay: (_, _) => { delays++; return Task.CompletedTask; });
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
        var delaysAfterCheck = delays;
        var appliesAfterCheck = frequency.AppliedPolicies.Count;
        var message = vm.StatusMessage;

        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.Equal(delaysAfterCheck, delays);
        Assert.Equal(appliesAfterCheck, frequency.AppliedPolicies.Count);
        Assert.Equal(message, vm.StatusMessage);
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None, resynchronize: true));
        Assert.True(delays > delaysAfterCheck);
    }

    [Fact]
    public async Task EchoAfterAFailedCheck_ChecksAgain()
    {
        var delays = 0;
        var failing = true;
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600))
        {
            BeforeApply = _ => failing ? Task.FromException(new InvalidOperationException("denied")) : Task.CompletedTask
        };
        var vm = CreateViewModel(frequencyLimitController: frequency, settings: BalancedCapOff(),
            verificationDelay: (_, _) => { delays++; return Task.CompletedTask; });
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        var delaysAfterFailure = delays;
        failing = false;

        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.True(delays > delaysAfterFailure);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
    }

    // The owed check is retried once: a retry that fails again leaves later echoes alone.
    [Fact]
    public async Task EchoAfterAFailedRetry_StartsNoFurtherCheck()
    {
        var delays = 0;
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600))
        {
            BeforeApply = _ => Task.FromException(new InvalidOperationException("denied"))
        };
        var vm = CreateViewModel(frequencyLimitController: frequency, settings: BalancedCapOff(),
            verificationDelay: (_, _) => { delays++; return Task.CompletedTask; });
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        var delaysAfterFailure = delays;
        Assert.False(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));
        Assert.True(delays > delaysAfterFailure);
        var delaysAfterRetry = delays;

        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.Equal(delaysAfterRetry, delays);
    }

    // Right after start-up nothing has been checked yet, and Windows carries a cap set elsewhere while
    // Balanced has none of its own. Opening Performance and its echo must still write nothing.
    [Fact]
    public async Task EchoBeforeAnyCheck_WritesNothing()
    {
        var delays = 0;
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600));
        var vm = CreateViewModel(platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => { delays++; return Task.CompletedTask; });
        Assert.True(await vm.InitializePlatformModeAsync(default));
        var message = vm.StatusMessage;

        await vm.OpenPerformanceAsync(default);
        Assert.True(await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), default));

        Assert.Empty(frequency.AppliedPolicies);
        Assert.Equal(0, delays);
        Assert.Equal(message, vm.StatusMessage);
    }

    // Changing only Boost in the drawer still rewrites the profile's cap. When something overwrites that cap
    // after the readback, the next report of the mode checks it again, and once it holds, echoes stay quiet.
    [Fact]
    public async Task ApplyPerformancePolicy_OverwrittenAfterABoostOnlyChange_IsCheckedByTheNextReport()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        var viewModel = CreateViewModel(
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, true)
            }));
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Aggressive;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Contains("写入后被覆盖", viewModel.StatusMessage, StringComparison.Ordinal);
        var writes = frequency.AppliedPolicies.Count;

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));

        Assert.Equal(writes + 1, frequency.AppliedPolicies.Count);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.LastApplied);
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Equal(writes + 1, frequency.AppliedPolicies.Count);
    }

    // The drawer's own verification cannot read the frequency after applying. The mode is confirmed, so the
    // check stays owed like an overwrite: the next report of the mode does it, once.
    [Fact]
    public async Task ApplyPerformancePolicy_WhoseVerificationThrows_LeavesTheCheckOwed()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0),
            ThrowOnReadAfterApply = 2
        };
        var viewModel = CreateViewModel(
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, true)
            }));
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Aggressive;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Contains("性能策略应用异常", viewModel.StatusMessage, StringComparison.Ordinal);
        var writes = frequency.AppliedPolicies.Count;

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Equal(writes + 1, frequency.AppliedPolicies.Count);
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Equal(writes + 1, frequency.AppliedPolicies.Count);
    }

    [Fact]
    public async Task FrequencyTransition_RepeatedSameModeDoesNotPostponeReconciliation()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delays = 0;
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600));
        var vm = CreateViewModel(frequencyLimitController: frequency, settings: BalancedCapOff(),
            verificationDelay: (_, _) => { delays++; return waiting.Task; });
        var first = vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
        var duplicate = vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
        Assert.Equal(1, delays);
        waiting.SetResult();
        await Task.WhenAll(first, duplicate);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
    }

    [Fact]
    public async Task FrequencyTransition_InFlightObservationFinishesBeforeNewManualSelection()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = policy =>
            {
                if (policy.AcMaximumMhz != 3600) return Task.CompletedTask;
                entered.TrySetResult();
                return blocked.Task;
            }
        };
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency, verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 3600, true),
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 0, true)
            }));
        var observation = vm.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var switching = vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);
        Assert.Null(platform.LastApplied);
        blocked.SetResult();
        await Task.WhenAll(observation, switching);
        Assert.Equal("balanced", vm.SelectedProfileId);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
    }

    [Fact]
    public async Task FrequencyTransition_RepeatedOfficeBalancedSwitchesRestoreEachProfileAnd85W()
    {
        var cpu = new RecordingCpuPolicyController(new(45, 45, null));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = CreateViewModel(platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            cpuPolicyController: cpu,
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency, verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 3600, true),
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 0, true)
            }));
        vm.ApplyRuntimeCapabilities(new(vm.Dashboard.Identity,
            Enum.GetValues<HardwareFeature>().ToDictionary(feature => feature,
                feature => new HardwareFeatureCapability(feature, CapabilityAvailability.Available, "Offline evidence")),
            Enum.GetValues<PlatformMode>().ToHashSet(), []));
        for (var i = 0; i < 3; i++)
        {
            Assert.True(await vm.ApplyPlatformProfileAsync("office", CancellationToken.None));
            Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3600), frequency.LastApplied);
            Assert.True(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));
            Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
            Assert.False(vm.IsProcessorFrequencyLimitEnabled);
            Assert.Equal(new CpuPolicy(85, 85, null), cpu.LastApplied);
        }
    }

    [Fact]
    public async Task FrequencyTransition_OldEditorCannotApplyDuringBalancedSettlement()
    {
        var settling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3600));
        var vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (duration, _) => duration == TimeSpan.FromSeconds(2) ? settling.Task : Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 3600, true),
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 0, true)
            }));
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        var switching = vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);
        var oldEditor = vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal("balanced", vm.SelectedProfileId);
        settling.SetResult();
        await Task.WhenAll(switching, oldEditor);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), await platform.ReadPlatformModeAsync(CancellationToken.None));
        Assert.Equal("balanced", vm.SelectedProfileId);
        Assert.False(vm.IsProcessorFrequencyLimitEnabled);
        Assert.All(frequency.AppliedPolicies, policy => Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), policy));
    }

    [Fact]
    public async Task ObservePlatformModeAsync_RapidModeChange_DiscardsOlderDelayedFrequencyWrite()
    {
        var firstDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayCall = 0;
        Task Delay(TimeSpan ignoredDelay, CancellationToken ignoredToken) => Interlocked.Increment(ref delayCall) switch
        {
            1 => firstDelay.Task,
            2 => secondDelay.Task,
            _ => Task.CompletedTask
        };
        var frequency = new RecordingFrequencyLimitController(
            ProcessorFrequencyLimitPolicy.Uniform(4200));
        // Balanced's cap is switched off, which is written as 0.
        var settings = new ApplicationSettings(
            PerformanceProfiles: new Dictionary<string, PerformanceProfileSettings>
            {
                ["office:1"] = new(35, 55, ProcessorBoostMode.EfficientEnabled, 3900, true),
                ["balanced:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 0, true)
            });
        var viewModel = CreateViewModel(
            frequencyLimitController: frequency,
            verificationDelay: Delay,
            settings: settings);

        var officeObservation = viewModel.ObservePlatformModeAsync(
            new(PlatformMode.Office), CancellationToken.None);
        var balancedObservation = viewModel.ObservePlatformModeAsync(
            new(PlatformMode.Balanced), CancellationToken.None);

        firstDelay.SetResult();
        Assert.True(await officeObservation);
        Assert.Empty(frequency.AppliedPolicies);

        secondDelay.SetResult();
        Assert.True(await balancedObservation);
        Assert.Equal([ProcessorFrequencyLimitPolicy.Uniform(0)], frequency.AppliedPolicies);
        Assert.Equal("balanced", viewModel.SelectedProfileId);
    }

    [Fact]
    public async Task ObservePlatformModeAsync_WithoutRuntimeEvidence_ObservesButDoesNotWritePolicy()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(35, 55, null));
        var boost = new RecordingBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost, platformModeController: platform);
        var unavailable = Enum.GetValues<HardwareFeature>().ToDictionary(
            feature => feature,
            feature => new HardwareFeatureCapability(feature, CapabilityAvailability.Unverified, "not probed"));
        viewModel.ApplyRuntimeCapabilities(new(
            CreateDashboard().Identity,
            unavailable,
            new HashSet<PlatformMode>(),
            []));

        var succeeded = await viewModel.ObservePlatformModeAsync(
            new(PlatformMode.Office), CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Equal("office", viewModel.SelectedProfileId);
        Assert.Null(platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
    }

    [Fact]
    public async Task SynchronizeControlSessionAsync_ReadsCurrentModeWithoutWritingAnyPolicy()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(35, 55, null));
        var boost = new RecordingBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost, platformModeController: platform);
        viewModel.ApplyCpuPowerLimitProfiles([
            new("office:1", "Mode0_Profile1", "Office", 35, true, 55, true, true)
        ]);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        cpu.SetExternal(new(70, 80, null));

        var succeeded = await viewModel.SynchronizeControlSessionAsync(CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Null(cpu.LastApplied);
        Assert.Null(platform.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
    }

    [Fact]
    public async Task ApplyPlatformProfileAsync_WhenHardwareRejects_KeepsPriorSelection()
    {
        var controller = new RecordingPlatformModeController(new(PlatformMode.Office)) { RejectApply = true };
        var viewModel = CreateViewModel(platformModeController: controller);
        viewModel.SelectProfile("office");

        var succeeded = await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.False(succeeded);
        Assert.Equal("office", viewModel.SelectedProfileId);
        Assert.Contains("simulated mode failure", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TurboStrategy.Quiet, PlatformMode.TurboQuiet)]
    [InlineData(TurboStrategy.HighEfficiency, PlatformMode.TurboHigh)]
    public async Task ApplyTurboStrategyAsync_UsesMatchingHardwareSubMode(
        TurboStrategy strategy,
        PlatformMode expectedMode)
    {
        var controller = new RecordingPlatformModeController(new(PlatformMode.Office));
        var viewModel = CreateViewModel(platformModeController: controller);
        viewModel.ApplyRuntimeCapabilities(new(viewModel.Dashboard.Identity,
            new Dictionary<HardwareFeature, HardwareFeatureCapability>(),
            new HashSet<PlatformMode> { PlatformMode.TurboQuiet, PlatformMode.TurboHigh }, []));

        var succeeded = await viewModel.ApplyTurboStrategyAsync(strategy, CancellationToken.None);

        Assert.True(succeeded);
        Assert.Equal(new PlatformModeSelection(expectedMode), controller.LastApplied);
        Assert.Equal("turbo", viewModel.SelectedProfileId);
        Assert.Equal(strategy, viewModel.SelectedTurboStrategy);
    }

    [Fact]
    public async Task InitializePlatformModeAsync_UsesLiveOemModeInsteadOfBalancedDefault()
    {
        var controller = new RecordingPlatformModeController(new(PlatformMode.Office));
        var viewModel = CreateViewModel(platformModeController: controller);

        var succeeded = await viewModel.InitializePlatformModeAsync(CancellationToken.None);

        Assert.True(succeeded);
        Assert.Equal("office", viewModel.SelectedProfileId);
    }

    [Fact]
    public async Task InitializePlatformModeAsync_WhenReadFails_ReturnsFalseAndKeepsSelection()
    {
        var controller = new RecordingPlatformModeController(new(PlatformMode.Office)) { ThrowOnRead = true };
        var viewModel = CreateViewModel(platformModeController: controller);

        var succeeded = await viewModel.InitializePlatformModeAsync(CancellationToken.None);

        Assert.False(succeeded);
        Assert.Equal("balanced", viewModel.SelectedProfileId);
    }

    [Fact]
    public void SelectTurboStrategy_KeepsTurboAsOneProfileAndChangesItsReferenceShape()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);

        Assert.Equal("turbo", viewModel.SelectedProfileId);
        Assert.Equal(TurboStrategy.HighEfficiency, viewModel.SelectedTurboStrategy);
        Assert.Equal(new PerformanceTradeoff(100, 70, 80), viewModel.Tradeoff);
    }

    [Fact]
    public void CustomProfile_HidesTheReferenceShape()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.SelectProfile("custom");

        Assert.False(viewModel.IsTradeoffVisible);
    }

    [Fact]
    public void OpenFanCurve_ReportsThatItIsWaitingForReadback()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.OpenFanCurve();

        Assert.Contains("读取", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.True(viewModel.IsDrawerOpen);
        Assert.Equal(HomeDrawer.Fan, viewModel.ActiveDrawer);
        Assert.Equal("风扇调整", viewModel.DrawerTitle);
    }

    [Fact]
    public void ApplyCpuPowerLimitProfiles_LoadsOemReadbackButKeepsHardwareApplyLocked()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.ApplyCpuPowerLimitProfiles([
            new("balanced:1", "Mode1_Profile1", "Balanced", 75, false, 85, false, true)
        ]);

        Assert.Equal(75, viewModel.SelectedPl1Watts);
        Assert.Equal(85, viewModel.SelectedPl2Watts);
        Assert.Contains("OEM", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.Contains("未启用", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.True(viewModel.IsPerformanceDraftValid);
        Assert.False(viewModel.IsPerformanceApplyEnabled);
    }

    [Fact]
    public async Task InitializePerformancePolicy_ReadsLivePowerAndWindowsBoostMode()
    {
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(35, 55, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost);
        viewModel.SelectCustomProfile(1);

        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(35, viewModel.SelectedPl1Watts);
        Assert.Equal(55, viewModel.SelectedPl2Watts);
        Assert.Equal(ProcessorBoostMode.Aggressive, viewModel.SelectedProcessorBoostMode);
        Assert.True(viewModel.IsPerformanceApplyEnabled);
        Assert.Contains("GCU 配置回读", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializePerformancePolicy_OfficeKeepsModelProfilePowerAndHighEfficiencyDefault()
    {
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(70, 80, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost);
        viewModel.ApplyCpuPowerLimitProfiles([
            new("office:1", "Mode0_Profile1", "Office", 35, true, 55, true, true)
        ]);
        viewModel.SelectProfile("office");

        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(35, viewModel.SelectedPl1Watts);
        Assert.Equal(55, viewModel.SelectedPl2Watts);
        Assert.Equal(ProcessorBoostMode.EfficientEnabled, viewModel.SelectedProcessorBoostMode);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_AppliesBoostAndPowerThenReportsVerifiedReadback()
    {
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(35, 55, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost,
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Custom, 1)));
        viewModel.SelectCustomProfile(1);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedPl1Watts = 45;
        viewModel.SelectedPl2Watts = 65;
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(45, 65, null), cpu.LastApplied);
        Assert.Equal(
            new ProcessorBoostPolicy(ProcessorBoostMode.Disabled, ProcessorBoostMode.Disabled),
            boost.AppliedPolicies.Single());
        Assert.Contains("整套性能策略已应用", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_InFirmwarePreset_SkipsMisleadingOemPowerLimitWrite()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(75, 85, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var viewModel = CreateViewModel(
            cpuPolicyController: cpu,
            boostController: boost,
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(
                ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        viewModel.ApplyCpuPowerLimitProfiles([
            new("balanced:1", "Mode1_Profile1", "Balanced", 75, true, 85, true, true)
        ]);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.EfficientEnabled;

        Assert.True(viewModel.IsPerformanceApplyEnabled);

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Null(platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Contains("固件预设", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.Contains("非实际硬件 PL", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.Contains("已应用", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_InPresetWithVerifiedIntelRapl_WritesDirectPowerLimits()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(75, 85, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
        var viewModel = CreateViewModel(
            cpuPolicyController: cpu,
            boostController: boost,
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(
                ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        var features = Enum.GetValues<HardwareFeature>().ToDictionary(
            feature => feature,
            feature => new HardwareFeatureCapability(
                feature,
                feature is HardwareFeature.OemPlatformModes or
                    HardwareFeature.OemCpuPowerLimits or
                    HardwareFeature.WindowsProcessorPolicy or
                    HardwareFeature.IntelRapl
                    ? CapabilityAvailability.Available
                    : CapabilityAvailability.Unavailable,
                "test"));
        viewModel.ApplyRuntimeCapabilities(new(
            CreateDashboard().Identity,
            features,
            new HashSet<PlatformMode> { PlatformMode.Balanced, PlatformMode.Custom },
            [new(CpuControlBackend.IntelRapl, CapabilityAvailability.Available, "verified")]));
        viewModel.ApplyCpuPowerLimitProfiles([
            new("balanced:1", "Mode1_Profile1", "Balanced", 75, true, 85, true, true)
        ]);
        viewModel.SelectedPl1Watts = 55;
        viewModel.SelectedPl2Watts = 65;

        Assert.True(viewModel.CanEditDirectPowerLimits);
        Assert.True(viewModel.CanEditPowerLimits);
        Assert.True(viewModel.IsPerformanceApplyEnabled);

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(55, 65, null), cpu.LastApplied);
        Assert.Contains("PL1 55 W", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithUnifiedScheduler_UpdatesCurrentPolicyWithoutReloadingOemMode()
    {
        var store = new RecordingSettingsStore();
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(75, 85, null));
        var boost = new RecordingBoostController(
            new ProcessorBoostPolicy(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = CreateViewModel(store, cpuPolicyController: cpu, boostController: boost,
            platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectedPl2Watts = 35;
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3100;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 1), platform.LastApplied);
        Assert.Equal(new CpuPolicy(35, 35, null), cpu.LastApplied);
        Assert.Equal(
            new ProcessorBoostPolicy(ProcessorBoostMode.Disabled, ProcessorBoostMode.Disabled),
            boost.AppliedPolicies.Last());
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3100), frequency.LastApplied);
        Assert.Contains("PL1 35 W", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.Contains("PL2 35 W", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        Assert.Contains("Disabled", viewModel.PerformanceReadbackText, StringComparison.Ordinal);
        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved);
        Assert.Equal(new PerformanceProfileSettings(35, 35, ProcessorBoostMode.Disabled, 3100,
                MaximumProcessorFrequencyConfigured: true, FrequencyLimitEnabled: true, FrequencyLimitDraftMhz: 3100,
                SeparateCoreFrequencyLimits: false),
            saved.PerformanceProfiles!["custom:1"]);
        Assert.Contains("1 秒复查", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenFrequencyIsOverwrittenAfterInitialReadback_ReportsInterference()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        var viewModel = CreateViewModel(
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3100;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Contains("写入后被覆盖", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("C0 0", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    // Only PL was overwritten and the frequency held, so no frequency check is owed for the next report.
    [Fact]
    public async Task ApplyPerformancePolicy_WhenOnlyPowerLimitsAreOverwritten_OwesNoFrequencyCheck()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Custom, 1));
        var cpu = new RecordingCpuPolicyController(new(75, 85, null))
        {
            OverrideOnSecondReadAfterApply = new(75, 85, null)
        };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var delays = 0;
        var viewModel = CreateViewModel(
            cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => { delays++; return Task.CompletedTask; });
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectedPl2Watts = 45;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Contains("写入后被覆盖", viewModel.StatusMessage, StringComparison.Ordinal);
        var writes = frequency.AppliedPolicies.Count;
        var delaysBefore = delays;

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Custom, 1), CancellationToken.None));

        Assert.Equal(writes, frequency.AppliedPolicies.Count);
        Assert.Equal(delaysBefore, delays);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenPowerLimitsAreOverwrittenAfterInitialReadback_ReportsInterference()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(75, 85, null))
        {
            OverrideOnSecondReadAfterApply = new(75, 85, null)
        };
        var viewModel = CreateViewModel(
            cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(
                ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectedPl2Watts = 45;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Contains("写入后被覆盖", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("PL1 75 W", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("PL2 85 W", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProcessorBoostMode.Disabled, "Disabled")]
    [InlineData(ProcessorBoostMode.Enabled, "Enabled")]
    [InlineData(ProcessorBoostMode.Aggressive, "Aggressive")]
    [InlineData(ProcessorBoostMode.EfficientEnabled, "Efficient Enabled")]
    [InlineData(ProcessorBoostMode.EfficientAggressive, "Efficient Aggressive")]
    [InlineData(ProcessorBoostMode.AggressiveAtGuaranteed, "Aggressive At Guaranteed")]
    [InlineData(ProcessorBoostMode.EfficientAggressiveAtGuaranteed, "Efficient Aggressive At Guaranteed")]
    public void ProcessorBoostModes_UseWindowsEnglishNames(ProcessorBoostMode mode, string label)
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        Assert.Contains(viewModel.ProcessorBoostModes,
            option => option.Mode == mode && option.Label == label);
    }

    [Fact]
    public void UpdateDashboard_ReplacesStartupPlaceholderAfterWindowIsAlreadyAvailable()
    {
        var placeholder = HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "正在识别设备", string.Empty, "正在识别处理器", string.Empty),
            []);
        var viewModel = new MainWindowViewModel(placeholder);
        var detected = CreateDashboard();

        viewModel.UpdateDashboard(detected);

        Assert.Equal("YAOSHI Series", viewModel.MachineName);
        Assert.Equal(detected.Devices, viewModel.Devices);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenPowerFails_RestoresPreviousBoostPolicy()
    {
        var original = new ProcessorBoostPolicy(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive);
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(35, 55, null)) { RejectApply = true };
        var boost = new RecordingBoostController(original);
        var viewModel = CreateViewModel(cpuPolicyController: cpu, boostController: boost,
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Custom, 1)));
        viewModel.SelectCustomProfile(1);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        // A PL the user set, so it is written (and rejected). A placeholder would not be written at all.
        viewModel.SelectedPl1Watts = 30;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(2, boost.AppliedPolicies.Count);
        Assert.Equal(original, boost.AppliedPolicies[1]);
        Assert.Contains("调度失败", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcessorBoostDrafts_AreIndependentAcrossPerformanceProfiles()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.EfficientEnabled;

        viewModel.SelectProfile("office");
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.AggressiveAtGuaranteed;

        viewModel.SelectProfile("balanced");
        Assert.Equal(ProcessorBoostMode.EfficientEnabled, viewModel.SelectedProcessorBoostMode);
        viewModel.SelectProfile("office");
        Assert.Equal(ProcessorBoostMode.Disabled, viewModel.SelectedProcessorBoostMode);
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        Assert.Equal(ProcessorBoostMode.AggressiveAtGuaranteed, viewModel.SelectedProcessorBoostMode);
    }

    [Fact]
    public void PowerLimitDrafts_AreIndependentAcrossProfilesStrategiesAndCustomSlots()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyCpuPowerLimitProfiles([
            new("balanced:1", "Mode1_Profile1", "Balanced", 75, false, 85, false, true),
            new("office:1", "Mode2_Profile1", "Office", 45, false, 45, false, true),
            new("turbo:1", "Mode3_Profile1", "Turbo", 100, false, 120, false, true),
            new("custom:1", "Mode4_Profile1", "Custom 1", 70, true, 80, true, true),
            new("custom:2", "Mode4_Profile2", "Custom 2", 65, true, 90, true, true)
        ]);

        viewModel.SelectedPl1Watts = 72;
        viewModel.SelectProfile("office");
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectTurboStrategy(TurboStrategy.Quiet);
        viewModel.SelectedPl1Watts = 82;
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        viewModel.SelectedPl1Watts = 96;
        viewModel.SelectProfile("custom");
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedPl1Watts = 61;
        viewModel.SelectCustomProfile(2);
        viewModel.SelectedPl1Watts = 64;

        viewModel.SelectProfile("balanced");
        Assert.Equal(72, viewModel.SelectedPl1Watts);
        viewModel.SelectProfile("office");
        Assert.Equal(35, viewModel.SelectedPl1Watts);
        viewModel.SelectTurboStrategy(TurboStrategy.Quiet);
        Assert.Equal(82, viewModel.SelectedPl1Watts);
        viewModel.SelectTurboStrategy(TurboStrategy.HighEfficiency);
        Assert.Equal(96, viewModel.SelectedPl1Watts);
        viewModel.SelectProfile("custom");
        viewModel.SelectCustomProfile(1);
        Assert.Equal(61, viewModel.SelectedPl1Watts);
        viewModel.SelectCustomProfile(2);
        Assert.Equal(64, viewModel.SelectedPl1Watts);
    }

    [Fact]
    public void PowerLimitDraft_ClampsRangeAndKeepsPl1AtOrBelowPl2()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.ApplyCpuPowerLimitProfiles([
            new("balanced:1", "Mode1_Profile1", "Balanced", 75, true, 85, true, true)
        ]);

        viewModel.SelectedPl1Watts = 400;
        Assert.Equal(85, viewModel.SelectedPl1Watts);
        viewModel.SelectedPl2Watts = 3;
        Assert.Equal(85, viewModel.SelectedPl2Watts);
        Assert.True(viewModel.IsPerformanceDraftValid);
        Assert.False(viewModel.IsPerformanceApplyEnabled);
    }

    [Fact]
    public void OpenPerformance_UsesPerformanceDrawerAndCurrentAccent()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        viewModel.SelectProfile("office");

        viewModel.OpenPerformance();

        Assert.Equal(HomeDrawer.Performance, viewModel.ActiveDrawer);
        Assert.Equal("性能调整", viewModel.DrawerTitle);
        Assert.Equal(viewModel.FanAccentColor, viewModel.PerformanceAccentColor);
    }

    [Fact]
    public void SelectCustomProfile_WhenSlotIsAlreadySelected_StillEntersCustomMode()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());
        Assert.Equal("balanced", viewModel.SelectedProfileId);
        Assert.Equal(1, viewModel.SelectedCustomProfileIndex);

        viewModel.SelectCustomProfile(1);

        Assert.Equal("custom", viewModel.SelectedProfileId);
    }

    [Fact]
    public void OpenSettings_ThenCloseDrawer_UpdatesDrawerState()
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.OpenSettings();

        Assert.True(viewModel.IsDrawerOpen);
        Assert.Equal(HomeDrawer.Settings, viewModel.ActiveDrawer);
        Assert.Equal("设置", viewModel.DrawerTitle);

        viewModel.CloseDrawer();

        Assert.False(viewModel.IsDrawerOpen);
        Assert.Equal(HomeDrawer.None, viewModel.ActiveDrawer);
    }

    [Theory]
    [InlineData(GpuOutputMode.Discrete, false, true)]   // set to dGPU, panel still on the iGPU
    [InlineData(GpuOutputMode.Hybrid, true, true)]      // set to hybrid, panel still on the dGPU
    [InlineData(GpuOutputMode.Discrete, true, false)]
    [InlineData(GpuOutputMode.Hybrid, false, false)]
    [InlineData(GpuOutputMode.Discrete, null, false)]   // unknown panel: make no claim
    public async Task GpuOutput_SavedSettingThatIsNotLiveYetIsNotCalledCurrent(GpuOutputMode saved, bool? panelOnDiscrete, bool pending)
    {
        var gpu = new RecordingGpuOutputModeController(new(saved, new(true, true, true), panelOnDiscrete));
        var viewModel = CreateViewModel(gpuOutputModeController: gpu);

        await viewModel.OpenGpuOutputAsync(CancellationToken.None);

        Assert.Equal(saved, viewModel.SelectedGpuOutputMode);
        Assert.Equal(pending, viewModel.GpuOutputStatusText.Contains("尚未生效", StringComparison.Ordinal));
        Assert.Equal(!pending, viewModel.GpuOutputStatusText.StartsWith("当前：", StringComparison.Ordinal));
        Assert.DoesNotContain(UiTextCatalog.Translate(viewModel.GpuOutputStatusText, "en-US"), c => c is >= '\u4e00' and <= '\u9fff');
    }

    [Fact]
    public async Task OpenGpuOutput_InitializesReadbackAndUsesDedicatedDrawer()
    {
        var gpu = new RecordingGpuOutputModeController(new(
            GpuOutputMode.Hybrid,
            new(true, true, true)));
        var viewModel = CreateViewModel(gpuOutputModeController: gpu);

        await viewModel.OpenGpuOutputAsync(CancellationToken.None);

        Assert.Equal(HomeDrawer.GpuOutput, viewModel.ActiveDrawer);
        Assert.Equal(GpuOutputMode.Hybrid, viewModel.SelectedGpuOutputMode);
        Assert.True(viewModel.SupportsIntegratedGpuMode);
        Assert.Contains("混合输出", viewModel.GpuOutputStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyGpuOutputMode_UsesExplicitSelectionAndReportsRestartRequirement()
    {
        var gpu = new RecordingGpuOutputModeController(new(
            GpuOutputMode.Hybrid,
            new(true, true, true)));
        var viewModel = CreateViewModel(gpuOutputModeController: gpu);
        await viewModel.OpenGpuOutputAsync(CancellationToken.None);
        viewModel.SelectedGpuOutputMode = GpuOutputMode.Integrated;

        await viewModel.ApplyGpuOutputModeAsync(CancellationToken.None);

        Assert.Equal(GpuOutputMode.Integrated, gpu.LastApplied);
        Assert.Contains("重启", viewModel.GpuOutputStatusText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GpuOutputMode.Hybrid, GpuOutputMode.Integrated, false)]   // the panel is on the iGPU either way
    [InlineData(GpuOutputMode.Integrated, GpuOutputMode.Hybrid, false)]
    [InlineData(GpuOutputMode.Hybrid, GpuOutputMode.Discrete, false)]
    [InlineData(GpuOutputMode.Discrete, GpuOutputMode.Integrated, true)]
    [InlineData(GpuOutputMode.Discrete, GpuOutputMode.Hybrid, null)]      // unknown panel
    public async Task GpuOutput_AModeChosenHereIsNotCalledInUseBeforeTheRestart(GpuOutputMode running, GpuOutputMode chosen, bool? panelOnDiscrete)
    {
        var gpu = new RecordingGpuOutputModeController(new(running, new(true, true, true), panelOnDiscrete));
        var vm = CreateViewModel(gpuOutputModeController: gpu);
        string Tag(GpuOutputMode mode) => mode switch
        {
            GpuOutputMode.Hybrid => vm.HybridGpuModeTag,
            GpuOutputMode.Discrete => vm.DiscreteGpuModeTag,
            _ => vm.IntegratedGpuModeTag
        };
        async Task Choose(GpuOutputMode mode)
        {
            vm.SelectedGpuOutputMode = mode;
            await vm.ApplyGpuOutputModeAsync(CancellationToken.None);
            Assert.Equal(mode, gpu.LastApplied);
        }

        await vm.OpenGpuOutputAsync(CancellationToken.None);
        Assert.Equal("正在使用", Tag(running));

        await Choose(chosen);
        Assert.True(vm.HasDrawerNotice);
        Assert.Equal("重启后生效", Tag(chosen));
        Assert.Equal("重启后生效", vm.HomeGpuOutputState);

        // Reading the setting again, as when the page is opened again or the official service reconnects, changes nothing.
        await vm.OpenGpuOutputAsync(CancellationToken.None);
        Assert.Equal("重启后生效", Tag(chosen));
        Assert.Equal("重启后生效", vm.HomeGpuOutputState);
        Assert.Contains("尚未生效", vm.GpuOutputStatusText, StringComparison.Ordinal);
        Assert.StartsWith("重启后切换到", vm.DrawerSubtitle, StringComparison.Ordinal);

        // Back to the mode that never stopped running: nothing waits for a restart any more.
        await Choose(running);
        Assert.Equal("正在使用", Tag(running));
        Assert.Equal("", Tag(chosen));
        Assert.NotEqual("重启后生效", vm.HomeGpuOutputState);
        Assert.False(vm.HasDrawerNotice);
        Assert.StartsWith("当前：", vm.GpuOutputStatusText, StringComparison.Ordinal);
        Assert.Equal(vm.GpuOutputStatusText, vm.StatusMessage);
    }

    [Fact]
    public async Task GpuOutput_WithTwoSwitchesBeforeTheRestartOnlyTheRunningModeIsInUse()
    {
        // Set to hybrid by another program, still running on the discrete GPU.
        var gpu = new RecordingGpuOutputModeController(new(GpuOutputMode.Hybrid, new(true, true, true), PanelOnDiscreteGpu: true));
        var vm = CreateViewModel(gpuOutputModeController: gpu);
        await vm.OpenGpuOutputAsync(CancellationToken.None);

        vm.SelectedGpuOutputMode = GpuOutputMode.Integrated;
        await vm.ApplyGpuOutputModeAsync(CancellationToken.None);
        Assert.Equal(("", "正在使用", "重启后生效"), (vm.HybridGpuModeTag, vm.DiscreteGpuModeTag, vm.IntegratedGpuModeTag));

        vm.SelectedGpuOutputMode = GpuOutputMode.Discrete;
        await vm.ApplyGpuOutputModeAsync(CancellationToken.None);
        Assert.Equal(("", "正在使用", ""), (vm.HybridGpuModeTag, vm.DiscreteGpuModeTag, vm.IntegratedGpuModeTag));
    }

    [Fact]
    public void AlwaysOnTop_PersistsTheChangedPreference()
    {
        var store = new RecordingSettingsStore();
        var viewModel = CreateViewModel(store: store);

        viewModel.AlwaysOnTop = true;

        Assert.True(viewModel.AlwaysOnTop);
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).AlwaysOnTop);
    }

    [Fact]
    public void StartWithWindows_UpdatesRegistrationAndPersists()
    {
        var store = new RecordingSettingsStore();
        var startup = new RecordingStartupRegistration();
        var viewModel = CreateViewModel(store, startup);

        viewModel.StartWithWindows = true;

        Assert.True(startup.LastEnabled);
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).StartWithWindows);
    }

    [Fact]
    public void StartWithWindows_WhenPersistenceFails_RollsBackRegistrationAndKeepsState()
    {
        var store = new RecordingSettingsStore { ThrowOnSave = true };
        var startup = new RecordingStartupRegistration();
        var viewModel = CreateViewModel(store, startup);

        viewModel.StartWithWindows = true;

        Assert.False(viewModel.StartWithWindows);
        Assert.Equal([true, false], startup.SetRequests);
        Assert.Contains("已恢复", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void StartWithWindows_WhenWindowsDoesNotConfirmRegistration_DoesNotPersistOrChangeToggle()
    {
        var store = new RecordingSettingsStore();
        var startup = new RecordingStartupRegistration { ForcedReadState = false };
        var viewModel = CreateViewModel(store, startup);

        viewModel.StartWithWindows = true;

        Assert.False(viewModel.StartWithWindows);
        Assert.Null(store.LastSaved);
        Assert.Equal([true, false], startup.SetRequests);
        Assert.Contains("未确认", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void AlwaysOnTop_WhenPersistenceFails_DoesNotThrowOrChangeState()
    {
        var store = new RecordingSettingsStore { ThrowOnSave = true };
        var viewModel = CreateViewModel(store: store);

        var exception = Record.Exception(() => viewModel.AlwaysOnTop = true);

        Assert.Null(exception);
        Assert.False(viewModel.AlwaysOnTop);
        Assert.Contains("保存失败", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveWindowPosition_WhenPersistenceFails_DoesNotThrowOrReplaceCoordinates()
    {
        var store = new RecordingSettingsStore { ThrowOnSave = true };
        var viewModel = new MainWindowViewModel(
            CreateDashboard(),
            new ApplicationSettings(RememberWindowPosition: true, WindowLeft: 10, WindowTop: 20),
            store,
            new RecordingStartupRegistration());

        var exception = Record.Exception(() => viewModel.SaveWindowPosition(300, 400));

        Assert.Null(exception);
        Assert.Equal(10, viewModel.SavedWindowLeft);
        Assert.Equal(20, viewModel.SavedWindowTop);
    }

    [Fact]
    public void SaveWindowPosition_WhenEnabled_PersistsCoordinates()
    {
        var store = new RecordingSettingsStore();
        var viewModel = CreateViewModel(store: store);
        viewModel.RememberWindowPosition = true;

        viewModel.SaveWindowPosition(120.5, 240.25);

        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved);
        Assert.Equal(120.5, saved.WindowLeft);
        Assert.Equal(240.25, saved.WindowTop);
    }

    [Fact]
    public void SaveWindowPosition_WhenDisabled_DoesNotReplaceStoredCoordinates()
    {
        var store = new RecordingSettingsStore();
        var viewModel = new MainWindowViewModel(
            CreateDashboard(),
            new ApplicationSettings(WindowLeft: 10, WindowTop: 20),
            store,
            new RecordingStartupRegistration());

        viewModel.SaveWindowPosition(300, 400);

        Assert.Null(store.LastSaved);
        Assert.Equal(10, viewModel.SavedWindowLeft);
        Assert.Equal(20, viewModel.SavedWindowTop);
    }

    [Fact]
    public async Task InitializePerformancePolicyAsync_DoesNotAdoptLiveFrequencyLimitAsUserIntent()
    {
        var frequency = new RecordingFrequencyLimitController(
            new(3100, 2200, 3100, 2200, 3100, 2200));
        var viewModel = CreateViewModel(
            cpuPolicyController: new RecordingCpuPolicyController(new(35, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            frequencyLimitController: frequency);

        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);

        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Contains("C0 3100", viewModel.ProcessorFrequencyLimitStatusText, StringComparison.Ordinal);
        Assert.Contains("C1 3100", viewModel.ProcessorFrequencyLimitStatusText, StringComparison.Ordinal);
        Assert.Contains("C2 3100", viewModel.ProcessorFrequencyLimitStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPlatformProfileAsync_ReassertsFrequencyAfterDelayedOemOverwrite()
    {
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(4300))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(4300)
        };
        var viewModel = CreateViewModel(
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 65, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            platformModeController: platform,
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: BalancedCapOff());

        var succeeded = await viewModel.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.True(succeeded, viewModel.StatusMessage);
        Assert.Equal(2, frequency.AppliedPolicies.Count);
        Assert.All(frequency.AppliedPolicies, policy =>
            Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), policy));
        Assert.Contains("延迟覆盖", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(999, 1000)]
    [InlineData(1000, 1000)]
    [InlineData(6000, 6000)]
    [InlineData(6001, 6000)]
    public void SelectedMaximumProcessorFrequencyMhz_ClampsToSupportedRange(int requested, int expected)
    {
        var viewModel = new MainWindowViewModel(CreateDashboard());

        viewModel.SelectedMaximumProcessorFrequencyMhz = requested;

        Assert.Equal(expected, viewModel.SelectedMaximumProcessorFrequencyMhz);
    }

    [Fact]
    public async Task InitializePerformancePolicyAsync_PreservesSavedFrequencyDraftInsteadOfReplacingItWithLiveValue()
    {
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings>
            {
                ["balanced:1"] = new(45, 65, ProcessorBoostMode.Aggressive, 3100,
                    MaximumProcessorFrequencyConfigured: true)
            });
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(4200));
        var viewModel = new MainWindowViewModel(
            CreateDashboard(), settings, new RecordingSettingsStore(), new RecordingStartupRegistration(),
            new RecordingCpuPolicyController(new(45, 65, null)),
            new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency);

        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);

        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.Equal(3100, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Contains("C0 4200", viewModel.ProcessorFrequencyLimitStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenTheProfileWasSwitchedElsewhereFirst_FollowsItInsteadOfSwitchingBack()
    {
        // The official console switched to Balanced, and its report has not come yet.
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(45, 55, null));
        var viewModel = CreateViewModel(cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        platform.SetExternal(new(PlatformMode.Balanced));

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.NotEqual(new PlatformModeSelection(PlatformMode.Office), platform.LastApplied);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.Current);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), viewModel.ConfirmedPlatformSelection);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithoutAnOemFileOrSavedPl_NeverWritesThePlaceholder()
    {
        // No OEM file and nothing saved, so 45/65 only fills the editor.
        var store = new RecordingSettingsStore();
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var cpu = new RecordingCpuPolicyController(new(75, 85, null));
        var viewModel = CreateViewModel(store, cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 1), platform.LastApplied);
        Assert.Null(cpu.LastApplied);
        // Boost and the cap are kept; the PL is saved marked as a placeholder.
        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved);
        Assert.True(saved.PerformanceProfiles!["custom:1"].PowerLimitsPlaceholder);
        Assert.Equal(ProcessorBoostMode.Disabled, saved.PerformanceProfiles["custom:1"].BoostMode);

        // After a restart it is still not the profile's PL: the PL in effect stands in for it, and Boost is kept.
        var restartedCpu = new RecordingCpuPolicyController(new(75, 85, null));
        var restarted = await CreatePerProfileViewModelAsync(
            new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)), saved,
            platform: new RecordingPlatformModeController(new(PlatformMode.Custom, 1)), cpu: restartedCpu);
        Assert.Equal(75, restarted.SelectedPl1Watts);
        Assert.Equal(ProcessorBoostMode.Disabled, restarted.SelectedProcessorBoostMode);
        await restarted.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.NotEqual(new CpuPolicy(45, 65, null), restartedCpu.LastApplied);

        // A value the user sets is theirs: it is written and saved.
        viewModel.SelectedPl1Watts = 40;
        viewModel.SelectedPl2Watts = 50;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(40, 50, null), cpu.LastApplied);
        Assert.False(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:1"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenTheSettingsCannotBeSaved_SaysSo()
    {
        // The success message used to cover the failed save.
        var cpu = new RecordingCpuPolicyController(new(75, 85, null));
        var viewModel = CreateViewModel(new RecordingSettingsStore { ThrowOnSave = true }, cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectedPl2Watts = 45;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(35, 45, null), cpu.LastApplied);
        Assert.Equal("设置已应用，但保存失败，重启后不会保留；可以再试一次。", viewModel.StatusMessage);
    }

    private static ApplicationSettings ThreeCaps() => new(PerformanceProfiles: new()
    {
        ["office:1"] = new(45, 45, ProcessorBoostMode.Aggressive, 3600, true),
        ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 4200, true),
        ["custom:1"] = new(60, 60, ProcessorBoostMode.Aggressive, 3000, true)
    });

    [Fact]
    public async Task FrequencyTransition_AReportFromBeforeTheSwitchWasConfirmedIsNotFollowed()
    {
        // The switch itself reports another profile before it is confirmed, and only the read
        // after the gate fails. That report says nothing about the profile now.
        MainWindowViewModel vm = null!;
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var reported = false;
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = policy =>
            {
                if (!reported && policy == ProcessorFrequencyLimitPolicy.Uniform(4200))
                {
                    reported = true;
                    _ = vm.ObservePlatformModeAsync(new(PlatformMode.Custom, 1), CancellationToken.None);
                }
                return Task.CompletedTask;
            }
        };
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency, verificationDelay: (_, _) => Task.CompletedTask, settings: ThreeCaps());
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.StatusMessage) && vm.StatusMessage.Contains("正在复查", StringComparison.Ordinal))
                platform.ReadOverride = _ => Task.FromException<PlatformModeSelection?>(new InvalidOperationException("read failed"));
        };

        await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.True(reported);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), vm.ConfirmedPlatformSelection);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.Current);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(3000), frequency.AppliedPolicies);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4200), frequency.Current);
    }

    [Fact]
    public async Task FrequencyTransition_ASwitchElsewhereDuringTheRecheckIsFollowedEvenAfterAnEcho()
    {
        // Custom 1 is chosen elsewhere during the recheck, something else writes a cap, and a late
        // echo of Balanced comes last. Balanced's cap is not written over it again, and Custom 1 is followed.
        MainWindowViewModel vm = null!;
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var switchedElsewhere = false;
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: async (delay, _) =>
            {
                if (switchedElsewhere || delay != TimeSpan.FromSeconds(2) ||
                    vm.ConfirmedPlatformSelection != new PlatformModeSelection(PlatformMode.Balanced)) return;
                switchedElsewhere = true;
                platform.SetExternal(new(PlatformMode.Custom, 1));
                await frequency.ApplyAsync(ProcessorFrequencyLimitPolicy.Uniform(2800), CancellationToken.None);
                await vm.ObservePlatformModeAsync(new(PlatformMode.Custom, 1), CancellationToken.None);
                await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
            },
            settings: ThreeCaps());
        await vm.InitializePlatformModeAsync(CancellationToken.None);

        await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);

        Assert.True(switchedElsewhere);
        var afterwards = frequency.AppliedPolicies.SkipWhile(policy => policy != ProcessorFrequencyLimitPolicy.Uniform(2800)).Skip(1);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(4200), afterwards);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 1), vm.ConfirmedPlatformSelection);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3000), frequency.Current);
    }

    private static MainWindowViewModel RefusedEditViewModel(
        RecordingPlatformModeController platform, RecordingFrequencyLimitController frequency) =>
        CreateViewModel(cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.Aggressive, 3400, true),
                ["balanced:1"] = new(45, 55, ProcessorBoostMode.Aggressive, 0, true)
            }));

    [Fact]
    public async Task ApplyPerformancePolicy_WhenARefusedEditsLateReadIsOvertakenByAReport_KeepsTheConfirmedProfile()
    {
        // Office was read before the write. While the read after the gate was out, Balanced came
        // back and its echo arrived; the read then returned Office late.
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = RefusedEditViewModel(platform, frequency);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        platform.SetExternal(new(PlatformMode.Office));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(vm.StatusMessage) || vm.StatusMessage != "档位已在别处切换，这次修改未应用。" ||
                platform.ReadOverride is not null) return;
            platform.ReadOverride = async _ =>
            {
                platform.SetExternal(new(PlatformMode.Balanced));
                await vm.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None);
                return (PlatformModeSelection?)new PlatformModeSelection(PlatformMode.Office);
            };
        };

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.NotNull(platform.ReadOverride);
        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), vm.ConfirmedPlatformSelection);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.AppliedPolicies);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenARefusedEditCannotReadAgain_FollowsWhatItsOwnReadFound()
    {
        // No report comes and the read after the gate fails; the read before the write saw Office.
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = RefusedEditViewModel(platform, frequency);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        platform.SetExternal(new(PlatformMode.Office));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.StatusMessage) && vm.StatusMessage == "档位已在别处切换，这次修改未应用。")
                platform.ReadOverride = _ => Task.FromException<PlatformModeSelection?>(new InvalidOperationException("read failed"));
        };

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), vm.ConfirmedPlatformSelection);
        Assert.Equal("档位已在别处切换，这次修改未应用。", vm.StatusMessage);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_AReportFromBeforeItsFinalReadbackIsNotFollowed()
    {
        // Office is reported while the cap is written, and the final readback still finds Balanced. Only the read after
        // the gate fails: that older report is not followed, and Office's cap is not written.
        MainWindowViewModel vm = null!;
        var armed = false;
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            BeforeApply = policy =>
            {
                if (!armed) return Task.CompletedTask;
                armed = false;
                _ = vm.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None);
                return Task.CompletedTask;
            }
        };
        vm = CreateViewModel(platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency, verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.Aggressive, 3400, true),
                ["balanced:1"] = new(45, 55, ProcessorBoostMode.Aggressive, 4200, true)
            }));
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        var reads = 0;
        platform.ReadOverride = _ => Task.FromResult<PlatformModeSelection?>(
            ++reads <= 2 ? new PlatformModeSelection(PlatformMode.Balanced) : null);
        var writes = frequency.AppliedPolicies.Count;
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        armed = true;

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.False(armed);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), vm.ConfirmedPlatformSelection);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.AppliedPolicies.Skip(writes));
    }

    [Theory]
    [InlineData(PlatformMode.Balanced, PlatformMode.Office)]
    [InlineData(PlatformMode.Office, PlatformMode.Balanced)]
    public async Task ApplyPerformancePolicy_WhenARefusedEditsReadAndAReportDisagree_KeepsTheConfirmedProfile(
        PlatformMode reported, PlatformMode read)
    {
        // A report comes while the scheduler's read is out, the read names the other profile, and the read after the
        // gate fails. Which came last cannot be told: nothing is written, the confirmed Balanced stays with its check
        // owed, and Office's cap is not written on either word.
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var vm = RefusedEditViewModel(platform, frequency);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        var reads = 0;
        platform.ReadOverride = async _ =>
        {
            if (++reads > 1) return null;
            await vm.ObservePlatformModeAsync(new(reported), CancellationToken.None);
            return new PlatformModeSelection(read);
        };

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(2, reads);
        Assert.Equal(0, platform.ApplyCalls);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), vm.ConfirmedPlatformSelection);
        Assert.DoesNotContain(ProcessorFrequencyLimitPolicy.Uniform(3400), frequency.AppliedPolicies);
        Assert.Equal("档位已在别处切换，这次修改未应用。 · 收到其他档位报告，但实际档位暂时无法回读，已保留上次确认的档位。",
            vm.StatusMessage);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenARefusedEditBorrowedAnotherProfilesPl_KeepsNothingOfIt()
    {
        // Custom 5 has no OEM file and is in effect. Office (60/79) is chosen elsewhere before its report comes, and
        // only PL1 is set: the edit is refused, the 79 read then is never kept, and going back to custom 5 writes no PL.
        var store = new RecordingSettingsStore();
        var cpu = new RecordingCpuPolicyController(new(85, 115, null));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = CreateViewModel(store, cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform,
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(5);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);

        platform.SetExternal(new(PlatformMode.Office));
        cpu.SetExternal(new(60, 79, null));
        vm.SelectedPl1Watts = 55;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Null(cpu.LastApplied);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), vm.ConfirmedPlatformSelection);

        cpu.SetExternal(new(85, 115, null));
        Assert.True(await vm.ApplyPlatformProfileAsync("custom", CancellationToken.None));

        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);
        Assert.Null(cpu.LastApplied);
        Assert.Equal(55, vm.SelectedPl1Watts);
        Assert.NotEqual(79, vm.SelectedPl2Watts);
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:5"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task AmdTest_ABoostChangeDuringTheRecordingIsReported()
    {
        // Only Boost changes while samples are taken: the two recordings are not comparable, and the report says so.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var now = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        var vm = CreateViewModel(platformModeController: new RecordingPlatformModeController(new(PlatformMode.Balanced)),
            cpuPolicyController: new RecordingCpuPolicyController(new(64, 89, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (delay, token) =>
                delay == TimeSpan.FromSeconds(60) ? gate.Task.WaitAsync(token) : Task.CompletedTask,
            utcNow: () => now,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(64, 89, ProcessorBoostMode.Aggressive, 4200, true)
            }));
        vm.UpdateDashboard(HomeDashboardFactory.Create(new MachineIdentity("MECHREVO", "YAOSHI", "X", "CPU", "BIOS", 16, 32,
            new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 26, 68, 0, 9)), []));
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);

        vm.OpenSettings();
        var recording = vm.RecordAmdCurveTestAsync(false, CancellationToken.None);
        await Task.Run(() => vm.ObserveAmdCurveTestTelemetry(new(now.AddSeconds(1),
            [new DeviceTelemetry(DeviceKind.Cpu, "AMD", 80, 77, 48, 4200)])));
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        now = now.AddMinutes(1);
        gate.SetResult();

        Assert.True(await recording);
        Assert.Contains("采样期间条件发生变化，两组不宜直接对照。", vm.DiagnosticReportText, StringComparison.Ordinal);
    }

    private static MainWindowViewModel PowerPairViewModel(
        RecordingCpuPolicyController cpu, RecordingSettingsStore? store = null,
        RecordingPlatformModeController? platform = null) =>
        CreateViewModel(store ?? new RecordingSettingsStore(), cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: platform ?? new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)),
            verificationDelay: (_, _) => Task.CompletedTask);

    [Fact]
    public async Task ApplyPerformancePolicy_WithOnlyPl1Set_TakesPl2FromThePlInEffect()
    {
        // Custom 5 has no OEM file, and its PL in effect is 85/115. Only PL1 is set.
        var store = new RecordingSettingsStore();
        var cpu = new RecordingCpuPolicyController(new(85, 115, null));
        var vm = PowerPairViewModel(cpu, store);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(5);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);
        Assert.Null(cpu.LastApplied);

        vm.SelectedPl1Watts = 55;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(55, 115, null), cpu.LastApplied);
        Assert.Equal(115, vm.SelectedPl2Watts);
        Assert.False(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:5"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithOnlyPl1SetForAProfileNotInEffect_WritesNoPl()
    {
        // The PL in effect is Office's, so PL2 of custom 5 is not taken from it.
        var store = new RecordingSettingsStore();
        var cpu = new RecordingCpuPolicyController(new(85, 115, null));
        var vm = PowerPairViewModel(cpu, store);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(5);
        vm.SelectedPl1Watts = 55;

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);
        Assert.Null(cpu.LastApplied);
        Assert.Equal("PL2 还没有这个档位自己的数值，这次没有写入功耗；把 PL2 也设好后再应用。", vm.StatusMessage);
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:5"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithOnlyPl1Set_TakesPl2AsReadAfterSelectingTheProfileAgain()
    {
        // Custom 5 has no OEM file and is in effect at 60/79. Only PL1 is set, and selecting custom 5 again right before
        // the write brings PL2 to 115: 55/115 is written and kept, not the 79 read before.
        var store = new RecordingSettingsStore();
        var cpu = new RecordingCpuPolicyController(new(60, 79, null));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = PowerPairViewModel(cpu, store, platform);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(5);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);

        platform.AfterApply = () => cpu.SetExternal(new(60, 115, null));
        vm.SelectedPl1Watts = 55;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(new CpuPolicy(55, 115, null), cpu.LastApplied);
        Assert.Equal(115, vm.SelectedPl2Watts);
        Assert.False(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:5"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithOnlyPl1Set_WhenPl2ReadAfterSelectingTheProfileIsBelowIt_WritesNoPl()
    {
        // As above, but selecting custom 5 again brings PL2 to 50, under the PL1 set: there is no pair, so no PL is written.
        var store = new RecordingSettingsStore();
        var cpu = new RecordingCpuPolicyController(new(60, 79, null));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = PowerPairViewModel(cpu, store, platform);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(5);
        vm.SelectedProcessorBoostMode = ProcessorBoostMode.Disabled;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 5), vm.ConfirmedPlatformSelection);

        platform.AfterApply = () => cpu.SetExternal(new(60, 50, null));
        vm.SelectedPl1Watts = 55;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Null(cpu.LastApplied);
        Assert.Equal("PL2 还没有这个档位自己的数值，这次没有写入功耗；把 PL2 也设好后再应用。", vm.StatusMessage);
        Assert.True(Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["custom:5"].PowerLimitsPlaceholder);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WhenTheCheckAndTheSaveBothFail_SaysBoth()
    {
        // The failed save used to hide the PL that was changed back after the write.
        var cpu = new RecordingCpuPolicyController(new(75, 85, null)) { OverrideOnSecondReadAfterApply = new(75, 85, null) };
        var vm = PowerPairViewModel(cpu, new RecordingSettingsStore { ThrowOnSave = true });
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        await vm.InitializePerformancePolicyAsync(CancellationToken.None);
        vm.SelectCustomProfile(1);
        vm.SelectedPl1Watts = 35;
        vm.SelectedPl2Watts = 45;

        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.StartsWith("设置保存失败，重启后不会保留 · 写入后被覆盖", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("PL1 75 W", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SwitchWhoseRecheckAndSaveBothFail_SaysBoth()
    {
        // A failed save is said in front of the failed recheck, not dropped.
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0))
        {
            OverrideOnSecondReadAfterApply = ProcessorFrequencyLimitPolicy.Uniform(0),
            ThrowOnReadAfterApply = 2
        };
        var vm = CreateViewModel(new RecordingSettingsStore { ThrowOnSave = true }, platformModeController: platform,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 45, null)),
            boostController: new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: new(PerformanceProfiles: new()
            {
                ["balanced:1"] = new(85, 85, ProcessorBoostMode.Aggressive, 3400, true)
            }));
        await vm.InitializePlatformModeAsync(default);

        Assert.False(await vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None));

        Assert.StartsWith("设置保存失败，重启后不会保留 · ", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("频率策略同步失败", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_OnHybridProcessor_UsesOneCapUntilSeparateLimitsAreOn()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 4000;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.True(viewModel.CanSeparateCoreFrequencyLimits);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4000), frequency.LastApplied);
        Assert.Equal("频率回读 · 4000 MHz", viewModel.ProcessorFrequencyLimitStatusText);
        var saved = Assert.IsType<ApplicationSettings>(store.LastSaved).PerformanceProfiles!["office:1"];
        Assert.Equal(4000, saved.MaximumProcessorFrequencyMhz);
        Assert.Equal(0, saved.EfficiencyCoreMaximumFrequencyMhz);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithSeparateLimits_WritesPAndECoreCapsAndCanGoBack()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 4000;

        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        Assert.Equal(4000, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 3000;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        // The base Windows setting covers class 0 (E-cores); Class 1 and Class 2 get the P-core cap.
        Assert.Equal(new ProcessorFrequencyLimitPolicy(3000, 3000, 4000, 4000, 4000, 4000), frequency.LastApplied);
        Assert.Equal("频率回读 · P 核 4000 MHz · E 核 3000 MHz", viewModel.ProcessorFrequencyLimitStatusText);
        Assert.Equal(3000, Assert.IsType<ApplicationSettings>(store.LastSaved)
            .PerformanceProfiles!["office:1"].EfficiencyCoreMaximumFrequencyMhz);

        viewModel.IsSeparateCoreFrequencyLimitEnabled = false;
        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4000), frequency.LastApplied);
        Assert.Equal(0, Assert.IsType<ApplicationSettings>(store.LastSaved)
            .PerformanceProfiles!["office:1"].EfficiencyCoreMaximumFrequencyMhz);
    }

    [Fact]
    public async Task SeparateLimitsWithEqualValues_StaySeparate()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3500;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        // The switch follows the user's choice, never whether the two values happen to match.
        Assert.True(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(3500, Assert.IsType<ApplicationSettings>(store.LastSaved)
            .PerformanceProfiles!["office:1"].EfficiencyCoreMaximumFrequencyMhz);
    }

    [Fact]
    public async Task SeparateLimits_StayWithTheirProfileWhenSwitchingProfiles()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency);
        viewModel.SelectCustomProfile(1);
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3500;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 2200;

        viewModel.SelectCustomProfile(2);

        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);

        viewModel.SelectCustomProfile(1);

        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.True(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(3500, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal(2200, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public async Task ApplyPerformancePolicy_WithOneCoreType_OffersNoSeparateLimits()
    {
        var store = new RecordingSettingsStore();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(store, frequency,
            new ProcessorCoreClasses(PerformanceClass: 0, PerformanceCores: 8, EfficiencyCores: 0, EfficiencyClassMask: 0));
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 4000;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz = 3000;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.False(viewModel.CanSeparateCoreFrequencyLimits);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4000), frequency.LastApplied);
        Assert.Equal(0, Assert.IsType<ApplicationSettings>(store.LastSaved)
            .PerformanceProfiles!["office:1"].EfficiencyCoreMaximumFrequencyMhz);
    }

    [Fact]
    public async Task ACoreClassWithoutAWindowsSetting_OffersNoSeparateLimits()
    {
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateHybridPerformanceViewModelAsync(new RecordingSettingsStore(), frequency,
            new ProcessorCoreClasses(PerformanceClass: 3, PerformanceCores: 4, EfficiencyCores: 8));
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 4000;
        viewModel.IsSeparateCoreFrequencyLimitEnabled = true;

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.False(viewModel.CanSeparateCoreFrequencyLimits);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4000), frequency.LastApplied);
    }

    [Fact]
    public async Task SavedFrequencyWithoutECoreValue_KeepsOneCap()
    {
        var viewModel = await CreateSavedFrequencyViewModelAsync(
            new(45, 65, ProcessorBoostMode.Aggressive, 3100, MaximumProcessorFrequencyConfigured: true),
            ProcessorFrequencyLimitPolicy.ForCoreTypes(4200, 0, performanceClass: 1));

        Assert.True(viewModel.IsProcessorFrequencyLimitEnabled);
        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(3100, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal(3100, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
        // A live value written elsewhere still shows both core types.
        Assert.Equal("频率回读 · P 核 4200 MHz · E 核 不限", viewModel.ProcessorFrequencyLimitStatusText);
    }

    [Fact]
    public async Task SavedECoreValue_RestoresSeparateLimitsForThatProfile()
    {
        var viewModel = await CreateSavedFrequencyViewModelAsync(
            new(45, 65, ProcessorBoostMode.Aggressive, 3500, MaximumProcessorFrequencyConfigured: true,
                EfficiencyCoreMaximumFrequencyMhz: 2200),
            ProcessorFrequencyLimitPolicy.ForCoreTypes(3500, 2200, performanceClass: 1));

        Assert.True(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(3500, viewModel.SelectedMaximumProcessorFrequencyMhz);
        Assert.Equal(2200, viewModel.SelectedMaximumEfficiencyCoreFrequencyMhz);
        Assert.Equal("频率回读 · P 核 3500 MHz · E 核 2200 MHz", viewModel.ProcessorFrequencyLimitStatusText);
    }

    [Fact]
    public async Task UnreadableCoreTypes_UseOneCapButKeepTheSavedECoreValue()
    {
        var store = new RecordingSettingsStore();
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings>
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3500,
                    MaximumProcessorFrequencyConfigured: true, EfficiencyCoreMaximumFrequencyMhz: 2200)
            });
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = CreateViewModel(store,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);

        await viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);

        Assert.False(viewModel.IsSeparateCoreFrequencyLimitEnabled);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3500), frequency.LastApplied);
        Assert.Equal(2200, Assert.IsType<ApplicationSettings>(store.LastSaved)
            .PerformanceProfiles!["office:1"].EfficiencyCoreMaximumFrequencyMhz);
    }

    [Theory]
    [InlineData(1, 0b1, 1000u, 1000u, 2200u, 2200u, 3500u, 3500u, "频率回读 · P 核 2200 MHz · E 核 1000 MHz")]
    [InlineData(2, 0b10, 1000u, 1000u, 2200u, 2200u, 3500u, 3500u, "频率回读 · P 核 3500 MHz · E 核 2200 MHz")]
    [InlineData(2, 0b11, 2000u, 2000u, 3000u, 3000u, 4000u, 4000u, "频率回读 · C0 2000 · C1 3000 · C2 4000 MHz")]
    [InlineData(1, 0b1, 3000u, 2000u, 3000u, 2000u, 3000u, 2000u,
        "频率回读 · 接电 C0 3000 · C1 3000 · C2 3000 MHz · 电池 C0 2000 · C1 2000 · C2 2000 MHz")]
    public async Task FrequencyReadback_SummarizesOnlyWhenUnambiguous(
        int performanceClass, int efficiencyClassMask,
        uint ac0, uint dc0, uint ac1, uint dc1, uint ac2, uint dc2, string expected)
    {
        var frequency = new RecordingFrequencyLimitController(new(ac0, dc0, ac1, dc1, ac2, dc2));
        var viewModel = await CreateHybridPerformanceViewModelAsync(new RecordingSettingsStore(), frequency,
            new ProcessorCoreClasses(performanceClass, 4, 8, efficiencyClassMask));

        Assert.Equal(expected, viewModel.ProcessorFrequencyLimitStatusText);
    }

    private static async Task<MainWindowViewModel> CreateHybridPerformanceViewModelAsync(
        RecordingSettingsStore store,
        RecordingFrequencyLimitController frequency,
        ProcessorCoreClasses? classes = null)
    {
        var viewModel = CreateViewModel(store,
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask,
            processorCoreClasses: classes ?? new ProcessorCoreClasses(PerformanceClass: 1, PerformanceCores: 8, EfficiencyCores: 16));
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        // The machine has Office's OEM file, so Office's PL is its own and not the placeholder.
        viewModel.ApplyCpuPowerLimitProfiles(
            [new CpuPowerLimitProfile("office:1", "Office", "Office", 45, true, 65, true, true)], preserveDrafts: true);
        return viewModel;
    }

    private static async Task<MainWindowViewModel> CreateSavedFrequencyViewModelAsync(
        PerformanceProfileSettings balanced,
        ProcessorFrequencyLimitPolicy live)
    {
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings> { ["balanced:1"] = balanced });
        var viewModel = new MainWindowViewModel(
            CreateDashboard(), settings, new RecordingSettingsStore(), new RecordingStartupRegistration(),
            new RecordingCpuPolicyController(new(45, 65, null)),
            new RecordingBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive)),
            frequencyLimitController: new RecordingFrequencyLimitController(live),
            processorCoreClasses: new ProcessorCoreClasses(1, 8, 16));
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        return viewModel;
    }

    [Fact]
    public void LegacySavedFrequencyWithoutExplicitIntent_IsMigratedToUnlimited()
    {
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings>
            {
                ["balanced:1"] = new(60, 60, ProcessorBoostMode.Aggressive, 5400)
            });

        var viewModel = CreateViewModel(settings: settings);

        Assert.False(viewModel.IsProcessorFrequencyLimitEnabled);
    }

    [Fact]
    public async Task LiquidCoolingStrategyChoicesSendExactlyWhatWasChosenAndMarkWhatWasReadBack()
    {
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Empty(controls.LiquidFanRequests);
        foreach (var (mode, isMarked) in new (LiquidCoolingFanMode, Func<bool>)[]
        {
            (LiquidCoolingFanMode.Maximum, () => vm.IsLiquidCoolingMaximumStrategy),
            (LiquidCoolingFanMode.Auto, () => vm.IsLiquidCoolingSmartStrategy),
            (LiquidCoolingFanMode.Quieter, () => vm.IsLiquidCoolingQuieterStrategy),
            (LiquidCoolingFanMode.Quiet, () => vm.IsLiquidCoolingQuietStrategy),
            (LiquidCoolingFanMode.Balanced, () => vm.IsLiquidCoolingBalancedStrategy)
        })
        {
            await vm.SetLiquidCoolingStrategyAsync(mode, CancellationToken.None);
            Assert.Equal(mode, controls.LiquidFanMode);
            Assert.True(isMarked(), mode.ToString());
            Assert.Single(new[] { vm.IsLiquidCoolingSmartStrategy, vm.IsLiquidCoolingQuieterStrategy, vm.IsLiquidCoolingQuietStrategy,
                vm.IsLiquidCoolingBalancedStrategy, vm.IsLiquidCoolingMaximumStrategy }, marked => marked);
        }
        Assert.Equal(new[] { LiquidCoolingFanMode.Maximum, LiquidCoolingFanMode.Auto, LiquidCoolingFanMode.Quieter,
            LiquidCoolingFanMode.Quiet, LiquidCoolingFanMode.Balanced }, controls.LiquidFanRequests);
    }

    [Fact]
    public async Task LiquidCoolingStrategyIsNotSentBeforeTheCoolerCanBeControlled()
    {
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls);
        Assert.False(vm.CanControlLiquidCoolingStrategy);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Maximum, CancellationToken.None);
        Assert.Empty(controls.LiquidFanRequests);
        // The click has already marked its button; this is what moves the mark back.
        Assert.Contains(nameof(vm.IsLiquidCoolingMaximumStrategy), raised);
    }

    [Fact]
    public async Task RejectedLiquidCoolingStrategyKeepsTheActualOneMarked()
    {
        var controls = new RecordingQuickControlsController { RejectLiquidFan = true };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Maximum, CancellationToken.None);
        Assert.True(vm.IsLiquidCoolingBalancedStrategy);
        Assert.False(vm.IsLiquidCoolingMaximumStrategy);
        await vm.SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode.Auto, CancellationToken.None);
        Assert.False(vm.IsLiquidCoolingSmartStrategy);
        foreach (var name in new[] { nameof(vm.IsLiquidCoolingSmartStrategy), nameof(vm.IsLiquidCoolingQuieterStrategy), nameof(vm.IsLiquidCoolingQuietStrategy),
            nameof(vm.IsLiquidCoolingBalancedStrategy), nameof(vm.IsLiquidCoolingMaximumStrategy) })
            Assert.Contains(name, raised);
    }

    [Fact]
    public async Task QuickControlDrawers_OpenAndReadTheirTypedStates()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        Assert.Equal(HomeDrawer.Keyboard, viewModel.ActiveDrawer);
        Assert.True(viewModel.IsWinKeyEnabled);
        Assert.True(viewModel.IsWifiEnabled);
        Assert.False(viewModel.IsBluetoothEnabled);
        Assert.True(viewModel.IsTouchpadEnabled);
        Assert.True(viewModel.IsCopilotKeyEnabled);
        Assert.True(viewModel.IsKeyboardLightingEnabled);

        await viewModel.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal(HomeDrawer.LiquidCooling, viewModel.ActiveDrawer);
        Assert.True(viewModel.IsLiquidCoolingConnected);
        Assert.Equal("60%", viewModel.LiquidCoolingFanStatusText);
        Assert.Equal("已开启", viewModel.LiquidCoolingPumpStatusText);
        Assert.Equal("已连接", viewModel.LiquidCoolingConnectionStatusText);
        Assert.Equal("CoolingSystem LCT22002 (59:05)", viewModel.LiquidCoolingDeviceDisplayName);
        Assert.True(viewModel.IsLiquidCoolingBalancedStrategy);

        await viewModel.OpenBatteryAsync(CancellationToken.None);
        Assert.Equal(HomeDrawer.Battery, viewModel.ActiveDrawer);
        Assert.Equal(BatteryProtectionMode.Healthy, viewModel.SelectedBatteryProtectionMode);
        Assert.True(viewModel.IsUsbChargingWhileOffEnabled);
        Assert.False(viewModel.IsAcAutoBootEnabled);
        Assert.True(viewModel.IsHighPerformancePowerModeEnabled);
        Assert.True(viewModel.IsDeepSleepEnabled);
        Assert.Equal(30, viewModel.SelectedDeepSleepMinutes);
        Assert.Equal(80, viewModel.BatteryChargeLimitPercent);

        await viewModel.OpenDisplayColorAsync(CancellationToken.None);
        Assert.Equal(HomeDrawer.DisplayColor, viewModel.ActiveDrawer);
    }

    [Fact]
    public async Task KeyDrawerRefresh_ShowsASwitchChangedElsewhere_OnlyWhileTheDrawerIsOpen()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        Assert.True(viewModel.IsTouchpadEnabled);

        // Turned off in the official console meanwhile.
        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = false };
        await viewModel.RefreshKeyboardControlsIfOpenAsync();
        Assert.False(viewModel.IsTouchpadEnabled);

        // Another drawer costs nothing.
        await viewModel.OpenBatteryAsync(CancellationToken.None);
        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = true };
        await viewModel.RefreshKeyboardControlsIfOpenAsync();
        Assert.False(viewModel.IsTouchpadEnabled);
    }

    [Fact]
    public async Task KeyDrawer_FollowsAStatusAnotherAppAskedFor_OnlyForTheSwitchesItNames()
    {
        var controls = new RecordingQuickControlsController { SystemToggles = new(true, null, true, true, null) };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        Assert.False(viewModel.SupportsBluetoothToggle);

        // The official console turned the touchpad off; its answer names Bluetooth and the Fn key too.
        viewModel.ApplyKeyControlsUpdate(new(null, false, false, null, null), new(null, false, null));

        Assert.False(viewModel.IsTouchpadEnabled);
        Assert.True(viewModel.SupportsBluetoothToggle);
        Assert.False(viewModel.IsFnKeyEnabled);
        Assert.True(viewModel.IsWifiEnabled);
        Assert.True(viewModel.SupportsWifiToggle);
        Assert.True(viewModel.IsWinKeyEnabled);
        Assert.True(viewModel.IsOsdEnabled);
    }

    [Fact]
    public async Task SwitchWrite_KeepsOlderStatesOffItsSwitch_ThenLooksOnceMoreAfterItSettles()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<(TimeSpan Delay, TaskCompletionSource Done)>();
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (delay, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add((delay, done));
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);

        await viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        Assert.False(viewModel.IsTouchpadEnabled);

        // A packet queued before the write says on: older than the write, so not shown. Two of them, one look.
        now += TimeSpan.FromSeconds(1);
        viewModel.ApplyKeyControlsUpdate(new(null, null, true, null, null), null);
        viewModel.ApplyKeyControlsUpdate(new(null, null, true, null, null), null);
        Assert.False(viewModel.IsTouchpadEnabled);
        var look = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromSeconds(2.1), look.Delay);

        // Meanwhile the touchpad really was turned back on with Fn: the look after the settle shows it.
        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = true };
        now += TimeSpan.FromSeconds(2.1);
        look.Done.SetResult();
        Assert.True(SpinWait.SpinUntil(() => viewModel.IsTouchpadEnabled, TimeSpan.FromSeconds(10)));

        // Settled, a status shows at once.
        viewModel.ApplyKeyControlsUpdate(new(null, null, false, null, null), null);
        Assert.False(viewModel.IsTouchpadEnabled);
    }

    [Fact]
    public async Task TheLookAfterASettle_WaitsForAWriteStillOut_RatherThanLapse()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<TaskCompletionSource>();
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add(done);
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        await viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        now += TimeSpan.FromSeconds(1);
        viewModel.ApplyKeyControlsUpdate(new(null, null, true, null, null), null);

        // A Wi-Fi write is still out when the look is due: the look comes a second later instead.
        var wifiAnswer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => wifiAnswer.Task;
        var wifi = viewModel.SetSystemToggleAsync(SystemToggleControl.Wifi, false, CancellationToken.None);
        now += TimeSpan.FromSeconds(2.2);
        waits[0].SetResult();
        Assert.True(SpinWait.SpinUntil(() => { lock (waits) return waits.Count == 2; }, TimeSpan.FromSeconds(10)));
        controls.SystemToggleWriteGate = null;
        wifiAnswer.SetResult();
        await wifi;

        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = true };
        now += TimeSpan.FromSeconds(1.2);
        waits[1].SetResult();
        Assert.True(SpinWait.SpinUntil(() => viewModel.IsTouchpadEnabled, TimeSpan.FromSeconds(10)));
        Assert.False(viewModel.IsWifiEnabled);
    }

    [Fact]
    public async Task RepeatedClicksOnOneSwitch_GoOutInTurn_AndTheLatestDecides()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var firstAnswer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => firstAnswer.Task;
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;
        var on = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);
        // The second waits for the first, so it reads what the first left.
        Assert.Equal(1, controls.SystemToggleWrites);
        var shown = new List<bool>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.IsTouchpadEnabled)) shown.Add(viewModel.IsTouchpadEnabled);
        };

        firstAnswer.SetResult();
        await off;
        await on;

        Assert.Equal(2, controls.SystemToggleWrites);
        Assert.True(viewModel.IsTouchpadEnabled);
        // The first answer never shows: the later click has the last word.
        Assert.DoesNotContain(false, shown);
    }

    [Fact]
    public async Task UnconfirmedSwitchWrite_PutsTheSwitchBack_AndLetsTheNextStatusShowAtOnce()
    {
        var controls = new RecordingQuickControlsController { RejectSystemToggle = true };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        await viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);

        // Still on, and said again, so the switch the click moved goes back.
        Assert.True(viewModel.IsTouchpadEnabled);
        Assert.Contains(nameof(MainWindowViewModel.IsTouchpadEnabled), changes);
        viewModel.ApplyKeyControlsUpdate(new(null, null, false, null, null), null);
        Assert.False(viewModel.IsTouchpadEnabled);
    }

    [Fact]
    public async Task KeyDrawerRead_OvertakenByASwitchWrite_KeepsItsStaleStateToItself()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = false };
        var answer = new TaskCompletionSource();
        controls.SystemToggleReadGate = () => answer.Task;

        // A refresh already out when the write starts.
        var refresh = viewModel.RefreshKeyboardControlsIfOpenAsync();
        controls.SystemToggleReadGate = null;
        await viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);
        Assert.True(viewModel.IsTouchpadEnabled);
        answer.SetResult();
        await refresh;

        Assert.True(viewModel.IsTouchpadEnabled);
        Assert.Equal("系统开关状态已回读", viewModel.KeyboardControlsStatusText);
    }

    // S12 review (GPT), P2-1: the official console turned the touchpad back on while this app's "off" was still out,
    // and said so once. That status was kept off the switch; once the write settles, one look shows the truth.
    [Fact]
    public async Task ADifferentStateKeptOffWhileAWriteIsOut_IsLookedAtOnceTheWriteSettles()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<(TimeSpan Delay, TaskCompletionSource Done)>();
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (delay, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add((delay, done));
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var answer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => answer.Task;
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;

        viewModel.ApplyKeyControlsUpdate(new(null, null, true, null, null), null);
        Assert.Empty(waits);
        answer.SetResult();
        await off;
        Assert.False(viewModel.IsTouchpadEnabled);

        // The touchpad really is on again: the look after the settle shows it.
        controls.SystemToggles = controls.SystemToggles with { TouchpadEnabled = true };
        var look = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromSeconds(3.1), look.Delay);
        now += TimeSpan.FromSeconds(3.1);
        look.Done.SetResult();
        Assert.True(SpinWait.SpinUntil(() => viewModel.IsTouchpadEnabled, TimeSpan.FromSeconds(10)));
    }

    // ... and when the write fails, nothing holds the switch any more, so the look comes at once.
    [Fact]
    public async Task ADifferentStateKeptOffWhileAKeyWriteFails_IsLookedAtAtOnce()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<(TimeSpan Delay, TaskCompletionSource Done)>();
        var controls = new RecordingQuickControlsController { RejectShortcut = true };
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (delay, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add((delay, done));
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var answer = new TaskCompletionSource();
        controls.ShortcutWriteGate = () => answer.Task;
        var off = viewModel.SetFnKeyAsync(false, CancellationToken.None);
        controls.ShortcutWriteGate = null;

        viewModel.ApplyKeyControlsUpdate(null, new(null, true, null));
        answer.SetResult();
        await off;

        controls.Shortcuts = controls.Shortcuts with { FnKeyEnabled = false };
        var look = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromMilliseconds(100), look.Delay);
        look.Done.SetResult();
        Assert.True(SpinWait.SpinUntil(() => !viewModel.IsFnKeyEnabled, TimeSpan.FromSeconds(10)));
    }

    // S13 review (GPT), P2: the "off" fails, and the read that follows names Wi-Fi alone. The "on" kept off the
    // touchpad while the write was out is still owed a look; nothing is sent again.
    [Fact]
    public async Task AFailedSwitchWrite_WhoseRereadLeavesTheSwitchOut_LooksOnceMore()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<(TimeSpan Delay, TaskCompletionSource Done)>();
        var controls = new RecordingQuickControlsController { RejectSystemToggle = true };
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (delay, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add((delay, done));
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var answer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => answer.Task;
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;

        viewModel.ApplyKeyControlsUpdate(new(null, null, false, null, null), null);
        Assert.False(viewModel.IsTouchpadEnabled);
        // Turned back on with Fn; kept off while the write is out.
        viewModel.ApplyKeyControlsUpdate(new(null, null, true, null, null), null);
        controls.SystemToggles = new(true, null, null, null, null);
        answer.SetResult();
        await off;
        Assert.Equal([false], controls.SystemToggleRequests);

        var look = Assert.Single(waits);
        Assert.Equal(TimeSpan.FromMilliseconds(100), look.Delay);
        controls.SystemToggles = new(true, false, true, true, true);
        look.Done.SetResult();
        Assert.True(SpinWait.SpinUntil(() => viewModel.IsTouchpadEnabled, TimeSpan.FromSeconds(10)));
        Assert.Equal([false], controls.SystemToggleRequests);
    }

    // P3: the "off" was already with the hardware layer when "on" was clicked. Its failure, coming back after,
    // changes neither the status line nor reads again: the newer click has the last word.
    [Fact]
    public async Task AnAnswerForAClickAlreadyReplaced_LeavesTheStatusLineAndTheRereadToTheNewerClick()
    {
        var controls = new RecordingQuickControlsController { RejectSystemToggleWhen = enabled => !enabled };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.KeyboardControlsStatusText))
                lock (shown) shown.Add(viewModel.KeyboardControlsStatusText);
        };
        var firstAnswer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => firstAnswer.Task;
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;
        var on = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);
        var reads = controls.SystemToggleReads;

        firstAnswer.SetResult();
        await Task.WhenAll(off, on);

        Assert.Equal([false, true], controls.SystemToggleRequests);
        Assert.Equal(reads, controls.SystemToggleReads);
        lock (shown) Assert.DoesNotContain(shown, text => text.Contains("未得到目标状态回读", StringComparison.Ordinal));
        Assert.Equal("系统开关状态已回读", viewModel.KeyboardControlsStatusText);
        Assert.True(viewModel.IsTouchpadEnabled);
    }

    // S13 narrow review (GPT): a failed write's read that names the switch settles what was kept off it, except for
    // the touchpad, whose field in that merged read may come from Setting/Status alone: it gets one more look.
    [Theory]
    [InlineData(SystemToggleControl.Touchpad, 1)]
    [InlineData(SystemToggleControl.Wifi, 0)]
    public async Task AFailedWritesRereadThatNamesTheSwitch_SettlesWhatWasKeptOff_ExceptTheTouchpad(
        SystemToggleControl control, int looks)
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var waits = new List<(TimeSpan Delay, TaskCompletionSource Done)>();
        var controls = new RecordingQuickControlsController { RejectSystemToggle = true };
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (delay, _) =>
            {
                var done = new TaskCompletionSource();
                lock (waits) waits.Add((delay, done));
                return done.Task;
            });
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var answer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => answer.Task;
        var off = viewModel.SetSystemToggleAsync(control, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;

        viewModel.ApplyKeyControlsUpdate(control == SystemToggleControl.Touchpad
            ? new(null, null, true, null, null)
            : new(true, null, null, null, null), null);
        answer.SetResult();
        await off;

        lock (waits) Assert.Equal(looks, waits.Count);
    }

    // ... and an old click's own exception, or a read it started that a newer click overtook, leaves the status
    // line to the newer click.
    [Fact]
    public async Task AFailureFromAClickAlreadyReplaced_LeavesTheStatusLineToTheNewerClick()
    {
        var controls = new RecordingQuickControlsController
        {
            SystemToggleExceptionWhen = enabled => enabled ? null : new TimeoutException("old click timed out")
        };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.KeyboardControlsStatusText))
                lock (shown) shown.Add(viewModel.KeyboardControlsStatusText);
        };
        var firstAnswer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => firstAnswer.Task;
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;
        var on = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);

        firstAnswer.SetResult();
        await Task.WhenAll(off, on);

        lock (shown) Assert.DoesNotContain(shown, text => text.Contains("old click timed out", StringComparison.Ordinal));
        Assert.Equal("系统开关状态已回读", viewModel.KeyboardControlsStatusText);
        Assert.True(viewModel.IsTouchpadEnabled);
    }

    [Fact]
    public async Task AFailureRereadOvertakenByANewerClick_LeavesTheStatusLineToIt()
    {
        var controls = new RecordingQuickControlsController { RejectSystemToggleWhen = enabled => !enabled };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var reread = new TaskCompletionSource();
        controls.SystemToggleReadGate = () => reread.Task;
        // Refused at once; the read after it is still out when "on" is clicked.
        var off = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleReadGate = null;
        var shown = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.KeyboardControlsStatusText))
                lock (shown) shown.Add(viewModel.KeyboardControlsStatusText);
        };
        var on = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);

        reread.SetException(new TimeoutException("reread timed out"));
        await Task.WhenAll(off, on);

        lock (shown) Assert.DoesNotContain(shown, text => text.Contains("reread timed out", StringComparison.Ordinal));
        Assert.Equal("系统开关状态已回读", viewModel.KeyboardControlsStatusText);
        Assert.True(viewModel.IsTouchpadEnabled);
    }

    // P2-2: a refresh already out took the touchpad as on; meanwhile the official console turned it off and said
    // so. The refresh's older answer for the touchpad stays to itself; the Wi-Fi it brought still shows.
    [Fact]
    public async Task ASlowDrawerRead_DoesNotPutBackAStatusThatCameWhileItWasOut()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        controls.SystemToggles = controls.SystemToggles with { WifiEnabled = false };
        var answer = new TaskCompletionSource();
        controls.SystemToggleReadGate = () => answer.Task;
        var refresh = viewModel.RefreshKeyboardControlsIfOpenAsync();
        controls.SystemToggleReadGate = null;

        viewModel.ApplyKeyControlsUpdate(new(null, null, false, null, null), null);
        Assert.False(viewModel.IsTouchpadEnabled);
        answer.SetResult();
        await refresh;

        Assert.False(viewModel.IsTouchpadEnabled);
        Assert.False(viewModel.IsWifiEnabled);
    }

    // P2-3: an answer that names Wi-Fi alone does not take away the switches already shown.
    [Fact]
    public async Task APartialReadback_KeepsTheSwitchesAlreadyShown()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        Assert.True(viewModel.SupportsTouchpadToggle);

        controls.SystemToggles = new(false, null, null, null, null);
        await viewModel.RefreshKeyboardControlsIfOpenAsync();

        Assert.False(viewModel.IsWifiEnabled);
        Assert.True(viewModel.SupportsTouchpadToggle);
        Assert.True(viewModel.IsTouchpadEnabled);
        Assert.True(viewModel.SupportsWebcamToggle);
        Assert.True(viewModel.SupportsCopilotKeyToggle);
    }

    // P3-1: off, on, off in quick succession while the first is out. The middle click was replaced before its turn
    // came, so it is never sent; the last one reads what the first left.
    [Fact]
    public async Task AClickReplacedWhileWaitingItsTurn_IsNotSent()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        var firstAnswer = new TaskCompletionSource();
        controls.SystemToggleWriteGate = () => firstAnswer.Task;
        var first = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);
        controls.SystemToggleWriteGate = null;
        var second = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, true, CancellationToken.None);
        var third = viewModel.SetSystemToggleAsync(SystemToggleControl.Touchpad, false, CancellationToken.None);

        firstAnswer.SetResult();
        await Task.WhenAll(first, second, third);

        Assert.Equal([false, false], controls.SystemToggleRequests);
        Assert.False(viewModel.IsTouchpadEnabled);
    }

    [Fact]
    public async Task ConfirmedBluetoothEnableIsNotRolledBackByAnImmediateStaleStatusRead()
    {
        var controls = new RecordingQuickControlsController { KeepStaleSystemReadbackAfterWrite = true };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        Assert.False(viewModel.IsBluetoothEnabled);

        await viewModel.SetSystemToggleAsync(SystemToggleControl.Bluetooth, true, CancellationToken.None);

        Assert.True(viewModel.IsBluetoothEnabled);
        Assert.Contains("回读", viewModel.KeyboardControlsStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetKeyboardLighting_UsesQuickControlsControllerAndPublishesResult()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.SetKeyboardLightingAsync(false, CancellationToken.None);

        Assert.False(viewModel.IsKeyboardLightingEnabled);
        Assert.False(controls.KeyboardLightingEnabled);
        Assert.Contains("键盘", viewModel.KeyboardControlsStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetKeyboardLighting_DelayedOldStatus_DoesNotRollbackFreshPowerChoice()
    {
        var now = new DateTimeOffset(2026, 8, 29, 12, 0, 0, TimeSpan.Zero);
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now);

        await viewModel.SetKeyboardLightingAsync(false, CancellationToken.None);
        viewModel.ApplyLightingZoneState(LightingZone.Keyboard, new LightingZoneState(
            true,
            "MEZone_3p1nd_101",
            new(LightingZone.Keyboard, true, LightingEffect.Static, new(0, 176, 255), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.OemDefault, LightingEffect.Static],
            true));

        Assert.False(viewModel.IsKeyboardLightingEnabled);
    }

    [Fact]
    public async Task ApplyBuiltInLightingProfile_AppliesOnlyKeyboardAndNeverWritesSharedTimer()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.Logo]);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        await viewModel.ApplyLightingProfileAsync(LightingProfileCatalog.BuiltIns[0], CancellationToken.None);

        Assert.Equal([LightingZone.Keyboard], controls.AppliedLightingZones);
        Assert.Empty(controls.LightingTimerRequests);
        Assert.Contains("键盘", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyLightingProfile_ConfirmedOnlyInPartSaysWhatIsMissing()
    {
        const string partly = "键盘背光灯效已确认；颜色未回读确认，请以实际灯光为准。";
        var controls = new RecordingQuickControlsController { LightingApplyResult = new(true, partly) { PartlyConfirmed = true } };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        await vm.ApplyLightingProfileAsync(LightingProfileCatalog.BuiltIns[0], CancellationToken.None);
        Assert.Equal(partly, vm.LightingStatusText);
        Assert.False(vm.IsLightingStatusProblem);

        controls.LightingApplyResult = new(true, "键盘背光灯效已应用并回读确认。");
        await vm.ApplyLightingProfileAsync(LightingProfileCatalog.BuiltIns[0], CancellationToken.None);
        Assert.EndsWith("键盘方案已应用并回读。", vm.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyLightingProfile_WhenControllerThrows_DoesNotPinFailedTargetAsHardwareState()
    {
        var controls = new RecordingQuickControlsController
        {
            LightingApplyException = new InvalidOperationException("simulated lighting failure")
        };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        await viewModel.ApplyLightingProfileAsync(
            LightingProfileCatalog.BuiltIns.First(profile => profile.Id == "quiet-night"),
            CancellationToken.None);
        Assert.Contains("失败", viewModel.LightingStatusText, StringComparison.Ordinal);
        viewModel.ApplyLightingZoneState(LightingZone.Keyboard, new LightingZoneState(
            true,
            "PerKey",
            new(LightingZone.Keyboard, true, LightingEffect.Static, new(36, 214, 106), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing, LightingEffect.Rainbow]));

        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
        Assert.Equal("#24D66A", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task ApplySelectedLightingZone_UsesEditableColorAndEffect()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.LightingColorHex = "#00B0FF";

        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);

        var applied = Assert.Single(controls.AppliedLightingConfigurations);
        Assert.Equal(LightingEffect.Breathing, applied.Effect);
        Assert.Equal("#00B0FF", applied.Color.Hex);
        Assert.Empty(controls.LightingTimerRequests);
    }

    [Fact]
    public async Task LightingZoneSelection_ExposesKeyboardOnlyProfileSection()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.LiquidCooler]);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        Assert.True(viewModel.IsKeyboardLightingZoneSelected);

        viewModel.SelectLightingZone(LightingZone.LiquidCooler);

        Assert.False(viewModel.IsKeyboardLightingZoneSelected);
    }

    [Fact]
    public async Task WaterDynamicEffect_DisablesRgbEditorBecauseFirmwareOwnsItsColor()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.LiquidCooler);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.LiquidCooler);

        viewModel.SelectedLightingEffect = LightingEffect.Breathing;

        Assert.False(viewModel.CanEditLightingColor);
        Assert.True(viewModel.IsWaterDynamicLightingEffectSelected);

        viewModel.SelectedLightingEffect = LightingEffect.Static;

        Assert.True(viewModel.CanEditLightingColor);
        Assert.False(viewModel.IsWaterDynamicLightingEffectSelected);
    }

    [Fact]
    public async Task KeyboardRainbow_DisablesRgbEditorBecauseFirmwareOwnsItsPalette()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        viewModel.SelectedLightingEffect = LightingEffect.Rainbow;

        Assert.False(viewModel.CanEditLightingColor);
        Assert.True(viewModel.IsFirmwarePaletteLightingEffectSelected);

        viewModel.SelectedLightingEffect = LightingEffect.Static;

        Assert.True(viewModel.CanEditLightingColor);
        Assert.False(viewModel.IsFirmwarePaletteLightingEffectSelected);
    }

    [Fact]
    public async Task KeyboardOemDefault_HidesEditorsBecauseOnlyTheProvenPowerCommandIsSent()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        viewModel.SelectedLightingEffect = LightingEffect.OemDefault;

        Assert.True(viewModel.IsOemDefaultLightingEffectSelected);
        Assert.False(viewModel.CanEditLightingColor);
        Assert.False(viewModel.IsFirmwarePaletteLightingEffectSelected);
    }

    [Fact]
    public void ApplyLightingZoneState_RefreshesSelectedEditorFromExternalStatusEvent()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        var state = new LightingZoneState(
            true,
            "MEZone_3p1nd_101",
            new(LightingZone.Keyboard, true, LightingEffect.Breathing, new(0, 176, 255), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.OemDefault, LightingEffect.Static, LightingEffect.Breathing]);

        viewModel.ApplyLightingZoneState(LightingZone.Keyboard, state);

        Assert.True(viewModel.IsKeyboardLightingZoneAvailable);
        Assert.True(viewModel.IsKeyboardLightingEnabled);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        Assert.Contains("状态事件", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyLightingZoneState_SparseLogoEvent_UpdatesPowerWithoutErasingEditorParameters()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        viewModel.ApplyLightingZoneState(LightingZone.Logo, new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, true, LightingEffect.Breathing, new(0, 176, 255), 4, 3,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));
        viewModel.SelectLightingZone(LightingZone.Logo);

        viewModel.ApplyLightingZoneState(LightingZone.Logo, new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, false, LightingEffect.Static, new(0, 0, 0), 3, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            false));

        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        Assert.Equal(4, viewModel.LightingBrightness);
        Assert.Equal(3, viewModel.LightingSpeed);
    }

    [Fact]
    public void ApplyLightingZoneState_FirstSparseLogoEvent_UsesVisibleFallbackInsteadOfBlackDefaults()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());

        viewModel.ApplyLightingZoneState(LightingZone.Logo, new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, true, LightingEffect.Static, new(0, 0, 0), 3, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            false));
        viewModel.SelectLightingZone(LightingZone.Logo);

        Assert.True(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        Assert.Equal(3, viewModel.LightingBrightness);
        Assert.Equal(2, viewModel.LightingSpeed);
    }

    [Fact]
    public void ApplyLightingZoneState_DetailedDisabledReport_PreservesLastEditableParameters()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, true, LightingEffect.Breathing, new(255, 51, 77), 4, 3,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, false, LightingEffect.Static, new(0, 0, 0), 0, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));

        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#FF334D", viewModel.LightingColorHex);
        Assert.Equal(4, viewModel.LightingBrightness);
        Assert.Equal(3, viewModel.LightingSpeed);
    }

    [Fact]
    public void ApplyLightingZoneState_FirstDetailedDisabledReport_UsesVisibleEditorFallback()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, false, LightingEffect.Static, new(0, 0, 0), 0, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);

        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        Assert.Equal(3, viewModel.LightingBrightness);
        Assert.Equal(2, viewModel.LightingSpeed);
    }

    [Fact]
    public void ApplyLightingZoneState_SameEffectAfterOptionsReset_RaisesSelectionNotification()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        var state = new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, true, LightingEffect.Static, new(0, 176, 255), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing]);
        viewModel.ApplyLightingZoneState(LightingZone.Logo, state);
        viewModel.SelectLightingZone(LightingZone.Logo);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        viewModel.ApplyLightingZoneState(LightingZone.Logo, state with
        {
            SupportedEffects = [LightingEffect.Static, LightingEffect.Breathing, LightingEffect.Wave]
        });

        Assert.Contains(nameof(MainWindowViewModel.SelectedLightingEffect), changed);
    }

    [Fact]
    public void ApplyLightingZoneState_UnchangedCapabilities_DoesNotRebuildEffectOptions()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        var state = new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, true, LightingEffect.Static, new(0, 176, 255), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing]);
        viewModel.ApplyLightingZoneState(LightingZone.Logo, state);
        viewModel.SelectLightingZone(LightingZone.Logo);
        var collectionChanges = 0;
        viewModel.LightingEffectOptions.CollectionChanged += (_, _) => collectionChanges++;

        viewModel.ApplyLightingZoneState(LightingZone.Logo, state);

        Assert.Equal(0, collectionChanges);
        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
    }

    [Fact]
    public async Task SetSelectedLightingZonePower_UsesDedicatedPowerOperation()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = false;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        Assert.Equal([(LightingZone.CoastLightbar, false)], controls.LightingPowerRequests);
    }

    [Fact]
    public async Task SetSelectedLightingZonePower_Unconfirmed_LetsALaterStatusEventMoveTheSwitch()
    {
        var controls = new RecordingQuickControlsController
        {
            LightingPowerResult = ControlResult.Rejected("海岸灯带电源写入后未得到目标状态回读。")
        };
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = false;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        // Unconfirmed: the switch returns to the last reported state and says so.
        Assert.True(viewModel.IsSelectedLightingZoneEnabled);
        Assert.True(viewModel.IsLightingStatusProblem);

        // The light did turn off and reports it later: the switch must follow.
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new(true, "MEZone_Lighbar4",
            new(LightingZone.CoastLightbar, false, LightingEffect.Static, new(0, 180, 255), 3, 2, LightingDirection.None, 2),
            [LightingEffect.Static], ReportedFields: LightingReportedFields.Power));

        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
    }

    [Fact]
    public async Task SetSelectedLightingZonePower_WhenTurningOn_AppliesCompleteVisibleConfiguration()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.SetLightingColor("#000000");
        viewModel.LightingBrightness = 0;
        viewModel.IsSelectedLightingZoneEnabled = true;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        var applied = Assert.Single(controls.AppliedLightingConfigurations);
        Assert.Equal(LightingZone.CoastLightbar, applied.Zone);
        Assert.True(applied.Enabled);
        Assert.Equal(LightingEffect.Breathing, applied.Effect);
        Assert.Equal(new LightingRgb(0, 176, 255), applied.Color);
        Assert.Equal(1, applied.Brightness);
        Assert.Empty(controls.LightingPowerRequests);
    }

    [Fact]
    public async Task ApplySelectedLightingZone_WhenZoneIsOff_StoresDraftWithoutHardwareWrite()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = false;
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.SetLightingColor("#FF334D");
        viewModel.LightingBrightness = 4;
        viewModel.LightingSpeed = 3;

        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);

        Assert.Empty(controls.AppliedLightingConfigurations);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#FF334D", viewModel.LightingColorHex);
        Assert.Contains("已保存", viewModel.LightingStatusText, StringComparison.Ordinal);
        Assert.Contains("打开", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void LightingEditorApplyHint_ExplainsOfflineDraftBehavior()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());

        viewModel.IsSelectedLightingZoneEnabled = false;
        Assert.Contains("仅保存", viewModel.LightingEditorApplyHint, StringComparison.Ordinal);
        Assert.Contains("打开", viewModel.LightingEditorApplyHint, StringComparison.Ordinal);

        viewModel.IsSelectedLightingZoneEnabled = true;
        Assert.Contains("自动应用", viewModel.LightingEditorApplyHint, StringComparison.Ordinal);
        Assert.Contains("回读", viewModel.LightingEditorApplyHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetSelectedLightingZonePower_WhenTurningOn_AppliesStoredOfflineDraft()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = false;
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.SetLightingColor("#FF334D");
        viewModel.LightingBrightness = 4;
        viewModel.LightingSpeed = 3;
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        viewModel.IsSelectedLightingZoneEnabled = true;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        var applied = Assert.Single(controls.AppliedLightingConfigurations);
        Assert.True(applied.Enabled);
        Assert.Equal(LightingEffect.Breathing, applied.Effect);
        Assert.Equal(new LightingRgb(255, 51, 77), applied.Color);
        Assert.Equal(4, applied.Brightness);
        Assert.Equal(3, applied.Speed);
    }

    [Fact]
    public async Task SetSelectedLightingZonePower_WhenTurningOnStaticWaterLight_ReplacesBlackWithVisibleColor()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.LiquidCooler);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.LiquidCooler);
        viewModel.SelectedLightingEffect = LightingEffect.Static;
        viewModel.SetLightingColor("#000000");
        viewModel.IsSelectedLightingZoneEnabled = true;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        var applied = Assert.Single(controls.AppliedLightingConfigurations);
        Assert.Equal(LightingZone.LiquidCooler, applied.Zone);
        Assert.True(applied.Enabled);
        Assert.Equal(new LightingRgb(0, 176, 255), applied.Color);
    }

    [Fact]
    public async Task ApplySelectedLightingZone_SparseLogoEventDuringWrite_DoesNotRevertPendingEffect()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Logo);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.Logo);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        controls.OnApplyLighting = _ => viewModel.ApplyLightingZoneState(LightingZone.Logo, new LightingZoneState(
            true,
            "MEZone_Lighbar4",
            new(LightingZone.Logo, true, LightingEffect.Static, new(0, 0, 0), 3, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            false));

        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);

        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
    }

    [Fact]
    public async Task ApplySelectedLightingZone_DelayedDetailedStatus_DoesNotRollbackFreshLocalChoice()
    {
        var now = new DateTimeOffset(2026, 8, 29, 12, 0, 0, TimeSpan.Zero);
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.LightingColorHex = "#00B0FF";

        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, true, LightingEffect.Static, new(255, 0, 0), 1, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));

        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task ApplySelectedLightingZone_MatchingThenDelayedOldStatus_KeepsLocalChoiceForWholeWindow()
    {
        var now = new DateTimeOffset(2026, 8, 29, 12, 0, 0, TimeSpan.Zero);
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        viewModel.LightingColorHex = "#00B0FF";
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, true, LightingEffect.Breathing, new(0, 176, 255), 3, 2,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, true, LightingEffect.Static, new(255, 0, 0), 1, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));

        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task ApplyLightingZoneState_AfterLocalSettlementWindow_AcceptsExternalChoice()
    {
        var now = new DateTimeOffset(2026, 8, 29, 12, 0, 0, TimeSpan.Zero);
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SelectedLightingEffect = LightingEffect.Breathing;
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        now = now.AddSeconds(4);

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new LightingZoneState(
            true,
            "MEZone_Lighbar3",
            new(LightingZone.CoastLightbar, true, LightingEffect.Static, new(255, 0, 0), 1, 1,
                LightingDirection.None, 120),
            [LightingEffect.Static, LightingEffect.Breathing],
            true));

        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
        Assert.Equal("#FF0000", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task LightingEdit_OlderAcknowledgementCannotReplaceNewerColor()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SetLightingColor("#FF334D");
        controls.OnApplyLighting = submitted =>
        {
            viewModel.SetLightingColor("#00B0FF");
            viewModel.ApplyLightingZoneState(submitted.Zone, new(true, "PerKey",
                submitted with { Direction = LightingDirection.None },
                [LightingEffect.Static, LightingEffect.Breathing]));
        };

        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);

        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        controls.OnApplyLighting = null;
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        Assert.Equal(new LightingRgb(0, 176, 255), controls.AppliedLightingConfigurations.Last().Color);
    }

    [Fact]
    public async Task LightingEdit_StatusDuringDebounceCannotEraseSelection()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SetLightingColor("#00B0FF");

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new(true, "PerKey",
            new(LightingZone.CoastLightbar, true, LightingEffect.Static, new(36, 214, 106), 4, 1,
                LightingDirection.None, 120), [LightingEffect.Static]));

        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task OpenLighting_ReopeningDoesNotEraseOfflineColorDraft()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.CoastLightbar);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.IsSelectedLightingZoneEnabled = false;
        viewModel.SetLightingColor("#00B0FF");
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        controls.LightingReadOverride = zone => new(true, "PerKey",
            new(zone, false, LightingEffect.Static, new(0, 0, 0), 0, 1,
                LightingDirection.None, 120), [LightingEffect.Static]);

        await viewModel.OpenLightingAsync(CancellationToken.None);

        Assert.False(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task LightingEdit_TabRoundTripPreservesUnsubmittedColor()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.CoastLightbar]);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        viewModel.SetLightingColor("#5267FF");
        viewModel.SelectLightingZone(LightingZone.Keyboard);
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);

        Assert.Equal("#5267FF", viewModel.LightingColorHex);
    }

    [Fact]
    public void LightingStatus_EffectOnlyPacketDoesNotInventBlackColor()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new(true, "PerKey",
            new(LightingZone.CoastLightbar, true, LightingEffect.Breathing, new(0, 176, 255), 4, 3,
                LightingDirection.None, 120), [LightingEffect.Static, LightingEffect.Breathing]));
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        var partial = RevoHelper.Hardware.Windows.OemControl.GcuQuickControlsStatusParser.ParseLightingZone(
            LightingZone.CoastLightbar, "{\"powerStatus\":\"On\",\"effect\":\"Single\"}");

        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, partial!);

        Assert.Equal(LightingEffect.Static, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
        Assert.Equal(4, viewModel.LightingBrightness);
        Assert.Equal(3, viewModel.LightingSpeed);
    }

    [Fact]
    public void LightingStatus_ColorOnlyPacketDoesNotInventPowerOrEffect()
    {
        var viewModel = CreateViewModel(quickControlsController: new RecordingQuickControlsController());
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, new(true, "PerKey",
            new(LightingZone.CoastLightbar, true, LightingEffect.Breathing, new(255, 51, 77), 4, 3,
                LightingDirection.None, 120), [LightingEffect.Static, LightingEffect.Breathing]));
        viewModel.SelectLightingZone(LightingZone.CoastLightbar);
        var partial = RevoHelper.Hardware.Windows.OemControl.GcuQuickControlsStatusParser.ParseLightingZone(
            LightingZone.CoastLightbar, "{\"color\":{\"R\":0,\"G\":176,\"B\":255}}");

        Assert.NotNull(partial);
        viewModel.ApplyLightingZoneState(LightingZone.CoastLightbar, partial);

        Assert.True(viewModel.IsSelectedLightingZoneEnabled);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
        Assert.Equal("#00B0FF", viewModel.LightingColorHex);
    }

    [Fact]
    public async Task LightingPreset_ReplacesOlderUnsubmittedDraft()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.SetLightingColor("#FF334D");

        await viewModel.ApplyLightingProfileAsync(LightingProfileCatalog.BuiltIns.First(p => p.Id == "ice-breath"), CancellationToken.None);

        Assert.Equal(controls.AppliedLightingConfigurations.Last().Color.Hex, viewModel.LightingColorHex);
        Assert.Equal(LightingEffect.Breathing, viewModel.SelectedLightingEffect);
    }

    [Fact]
    public async Task KeyboardPower_AppliesColorEditedWhileOff()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.IsSelectedLightingZoneEnabled = false;
        viewModel.SetLightingColor("#FF334D");
        await viewModel.ApplySelectedLightingZoneAsync(CancellationToken.None);
        viewModel.IsSelectedLightingZoneEnabled = true;

        await viewModel.SetSelectedLightingZonePowerAsync(CancellationToken.None);

        Assert.Equal(new LightingRgb(255, 51, 77), Assert.Single(controls.AppliedLightingConfigurations).Color);
    }

    [Fact]
    public async Task ApplyLightingSleepTimer_IsExplicitAndUsesOfficialSecondsValue()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLightingAsync(CancellationToken.None);
        viewModel.LightingSleepSeconds = 7200;

        await viewModel.ApplyLightingSleepTimerAsync(CancellationToken.None);

        Assert.Equal([7200], controls.LightingTimerRequests);
        Assert.Contains("灯效休眠", viewModel.LightingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Constructor_RestoresSavedLightingProfileForLaterExplicitApply()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var store = new RecordingLightingProfileStore { LoadedProfile = LightingProfileCatalog.BuiltIns[1] };
        var viewModel = CreateViewModel(quickControlsController: controls, lightingProfileStore: store);
        await viewModel.OpenLightingAsync(CancellationToken.None);

        await viewModel.ApplyImportedLightingProfileAsync(CancellationToken.None);

        var applied = Assert.Single(controls.AppliedLightingConfigurations);
        Assert.Equal(LightingEffect.Breathing, applied.Effect);
        Assert.Equal(1, store.LoadCalls);
    }

    [Fact]
    public async Task SetSystemToggle_UpdatesOnlyAfterControllerAccepts()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.SetSystemToggleAsync(SystemToggleControl.Bluetooth, true, CancellationToken.None);

        Assert.Equal(SystemToggleControl.Bluetooth, controls.LastSystemToggle);
        Assert.True(viewModel.IsBluetoothEnabled);
    }

    [Fact]
    public async Task SetBatteryChargeLimit_UsesVerifiedOemContract()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.SetBatteryChargeLimitAsync(80, CancellationToken.None);

        Assert.Equal(80, controls.LastBatteryChargeLimitPercent);
        Assert.Equal(80, viewModel.BatteryChargeLimitPercent);
        Assert.Contains("80%", viewModel.BatteryStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomPerformance_ReadsAndAppliesThroughDedicatedController()
    {
        var custom = new RecordingCustomPerformanceController();
        var viewModel = CreateViewModel(customPerformanceController: custom);
        viewModel.SelectProfile("custom");

        await viewModel.OpenPerformanceAsync(CancellationToken.None);
        Assert.Equal(150, viewModel.CustomGpuTgpWatts);
        viewModel.CustomGpuDynamicBoostWatts = 20;
        await viewModel.ApplyCustomPerformanceAsync(CancellationToken.None);

        Assert.Equal(20, custom.LastApplied!.GpuDynamicBoostWatts);
        Assert.Contains("回读", viewModel.CustomPerformanceStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GpuOffsetEdit_UsesIndependentControllerAndLiveBoundsWithoutWritingOnOpen()
    {
        var custom = new RecordingCustomPerformanceController();
        var vm = CreateViewModel(customPerformanceController: custom);
        vm.SelectProfile("custom");
        await vm.OpenPerformanceAsync(default);
        Assert.Null(custom.LastOffsets);
        Assert.Null(custom.LastApplied);
        Assert.True(vm.CanEditGpuClockOffsets);
        Assert.Equal(250, vm.CustomGpuCoreOffsetMaximum);
        vm.CustomGpuCoreOffsetMhz = 999;
        vm.CustomGpuMemoryOffsetMhz = 3000;
        await vm.ApplyGpuClockOffsetsAsync(default);
        Assert.Equal(new GpuClockOffsets(250, 1500), custom.LastOffsets);
        Assert.Null(custom.LastApplied);
        Assert.Null(custom.LastGpuApplied);
        vm.SelectProfile("balanced");
        vm.CustomGpuCoreOffsetMhz = 200;
        await vm.ApplyGpuClockOffsetsAsync(default);
        Assert.Equal(new GpuClockOffsets(250, 1500), custom.LastOffsets);
    }

    [Fact]
    public async Task SingleGpuSetting_RequiresSuperPerformanceOnWithoutReplayingFullDraft()
    {
        var custom = new RecordingCustomPerformanceController();
        var vm = CreateViewModel(customPerformanceController: custom);
        vm.SelectProfile("custom");
        await vm.OpenPerformanceAsync(default);
        Assert.True(vm.CanEditGpuClockOffsets);
        Assert.True(vm.CanEditGpuPower);
        Assert.Contains("负值须经 OEM 回读确认", vm.GpuOffsetRangeText);
        await vm.ApplyCustomPerformanceSettingAsync(CustomPerformanceSetting.GpuTgpWatts, 135, default);
        Assert.Equal((CustomPerformanceSetting.GpuTgpWatts, 135), custom.LastSetting);
        custom.ClearLastSetting();
        vm.CustomOverclockingEnabled = false;
        Assert.False(vm.CanEditGpuPower);
        Assert.False(vm.CanEditGpuClockOffsets);
        await vm.ApplyCustomPerformanceSettingAsync(CustomPerformanceSetting.GpuTgpWatts, 135, default);
        Assert.Null(custom.LastSetting);
        Assert.Null(custom.LastApplied);
        Assert.Null(custom.LastGpuApplied);
        Assert.Null(custom.LastOffsets);
        vm.SelectProfile("balanced");
        await vm.ApplyCustomPerformanceSettingAsync(CustomPerformanceSetting.GpuTgpWatts, 140, default);
        Assert.Null(custom.LastSetting);
    }

    [Fact]
    public async Task RejectedDynamicBoostEdit_RestoresVisibleSwitchFromLiveOemState()
    {
        var custom = new RecordingCustomPerformanceController
        {
            SingleSettingResultOverride = ControlResult.Rejected("OEM 回读仍为开启")
        };
        var vm = CreateViewModel(customPerformanceController: custom);
        vm.SelectProfile("custom");
        await vm.OpenPerformanceAsync(default);
        Assert.True(vm.CustomGpuDynamicBoostEnabled);

        vm.CustomGpuDynamicBoostEnabled = false;
        await vm.ApplyCustomPerformanceSettingAsync(CustomPerformanceSetting.GpuDynamicBoostEnabled, 0, default);

        Assert.Equal((CustomPerformanceSetting.GpuDynamicBoostEnabled, 0), custom.LastSetting);
        Assert.True(vm.CustomGpuDynamicBoostEnabled);
        Assert.Contains("回读", vm.CustomPerformanceStatusText);
    }

    [Fact]
    public async Task CustomPerformance_DoesNotReboundToStaleOemReadbackAfterApply()
    {
        var custom = new RecordingCustomPerformanceController { PreserveStaleReadbackAfterApply = true };
        var viewModel = CreateViewModel(customPerformanceController: custom);
        viewModel.SelectProfile("custom");
        await viewModel.OpenPerformanceAsync(CancellationToken.None);

        viewModel.CustomGpuDynamicBoostWatts = 20;
        await viewModel.ApplyCustomPerformanceAsync(CancellationToken.None);

        Assert.Equal(20, custom.LastApplied!.GpuDynamicBoostWatts);
        Assert.Equal(20, viewModel.CustomGpuDynamicBoostWatts);
        Assert.Contains("尚未同步", viewModel.CustomPerformanceStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PresetModeGpuPerformance_IsReadOnlyAndDoesNotWriteExperimentalFields()
    {
        var custom = new RecordingCustomPerformanceController();
        var viewModel = CreateViewModel(customPerformanceController: custom);
        viewModel.SelectProfile("balanced");
        await viewModel.OpenPerformanceAsync(CancellationToken.None);
        viewModel.CustomGpuTgpWatts = 140;

        await viewModel.ApplyCustomPerformanceAsync(CancellationToken.None);

        Assert.Null(custom.LastApplied);
        Assert.Null(custom.LastGpuApplied);
        Assert.False(viewModel.CanApplyCustomPerformance);
        Assert.Contains("自定义模式", viewModel.CustomPerformanceStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiquidCooling_EmptyDiscoveryRetainsRememberedDeviceWithoutClaimingConnection()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false, EmptyLiquidDiscovery = true };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.ScanLiquidCoolingDevicesAsync(CancellationToken.None);
        Assert.Equal(controls.SelectedLiquidDeviceId, Assert.Single(viewModel.LiquidCoolingDevices));
        Assert.Equal(controls.SelectedLiquidDeviceId, viewModel.SelectedLiquidCoolingDeviceId);
        Assert.False(viewModel.IsLiquidCoolingConnected);
        Assert.Equal(0, controls.LiquidConnectCalls);
        await viewModel.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.Equal(controls.SelectedLiquidDeviceId, Assert.Single(viewModel.LiquidCoolingDevices));
    }

    [Fact]
    public async Task WakeAndUnlockShareOnePendingCoolerCheck()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = true, LiquidCanControl = true };
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => delay.Task);
        var wake = vm.OnLiquidCoolingWakeAsync("resume");
        await vm.OnLiquidCoolingWakeAsync("unlock");
        Assert.Equal(0, controls.LiquidConnectCalls);
        delay.SetResult();
        await wake;
        Assert.Equal(0, controls.LiquidConnectCalls);
        Assert.Equal(1, controls.LiquidLinkReads);
    }

    [Fact]
    public async Task CoolerFailedStatusReadHidesOldPumpAndFanUntilAnotherReadSucceeds()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = true, LiquidCanControl = true };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(default);
        controls.LiquidReadFails = true;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        Assert.Equal("状态未知", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("状态未知", vm.LiquidCoolingFanStatusText);
        Assert.Equal("状态未知", vm.LiquidCoolingPumpStatusText);
        Assert.False(vm.CanConnectLiquidCooling);
        controls.LiquidReadFails = false;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
    }

    [Fact]
    public async Task CoolerNoticeOfOneFailedReadGoesWithTheNextGoodOne()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = true, LiquidCanControl = true };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Equal("已连接", vm.HomeLiquidCoolingState);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, change) => changed.Add(change.PropertyName);

        controls.LiquidReadFails = true;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        Assert.Equal("水冷状态未确认。", vm.DrawerNotice);
        // Both of these name the connection, so both must say at once that it is not known.
        Assert.Equal(vm.UiCopy.LiquidCoolingSubtitle, vm.HomeLiquidCoolingState);
        Assert.StartsWith("状态未知", vm.LiquidCoolingDeviceDetailsText, StringComparison.Ordinal);
        Assert.Contains(nameof(vm.HomeLiquidCoolingState), changed);
        Assert.Contains(nameof(vm.LiquidCoolingDeviceDetailsText), changed);

        controls.LiquidReadFails = false;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        Assert.Equal("", vm.DrawerNotice);
        Assert.True(vm.DrawerShowsReadyDot);
        Assert.Equal("已连接", vm.HomeLiquidCoolingState);
    }

    [Fact]
    public async Task HomeCoolerEntry_DoesNotCallALinkNobodyReportedDisconnected()
    {
        // The first reply leaves the connection out, while Windows already has the Bluetooth link.
        var controls = new RecordingQuickControlsController { PartialLiquidReply = true, WindowsLink = () => true };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Equal("连接状态未确认", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal(vm.UiCopy.LiquidCoolingSubtitle, vm.HomeLiquidCoolingState);

        controls.PartialLiquidReply = false;
        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        Assert.Equal("未连接", vm.HomeLiquidCoolingState);
    }

    [Fact]
    public async Task CoolerStartup_WithWindowsDownAndAutoOff_OffersConnectAndClearsStaleReadings()
    {
        bool windows = false;
        var controls = new RecordingQuickControlsController { WindowsLink = () => windows, OnCoolerConnect = () => windows = true };
        var vm = CreateViewModel(quickControlsController: controls, settings: new ApplicationSettings(AutoConnectLiquidCooling: false));
        await vm.TryAutoConnectLiquidCoolingAsync(default);
        await vm.RefreshLiquidCoolingStatusAsync(default); // another OEM "connected" packet
        Assert.Equal("未连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("未连接", vm.LiquidCoolingFanStatusText);
        Assert.Equal("未连接", vm.LiquidCoolingPumpStatusText);
        Assert.True(vm.CanConnectLiquidCooling);
        Assert.False(vm.CanControlLiquidCoolingStrategy);
        Assert.Equal(0, controls.LiquidConnectCalls);
        await vm.ConnectLiquidCoolingAsync(default);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.False(vm.CanConnectLiquidCooling);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("已开启", vm.LiquidCoolingPumpStatusText);
    }

    [Fact]
    public async Task CoolerStartup_UnknownWindowsLinkKeepsLabelledOemReadings()
    {
        var controls = new RecordingQuickControlsController { WindowsLink = () => null };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.TryAutoConnectLiquidCoolingAsync(default);
        Assert.Equal("官方报告已连接，蓝牙未确认", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("60%", vm.LiquidCoolingFanStatusText);
        Assert.Equal("已开启", vm.LiquidCoolingPumpStatusText);
        Assert.False(vm.CanConnectLiquidCooling);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task ManualDisconnectWithLingeringBluetoothLinkAllowsImmediateConnection()
    {
        var controls = new RecordingQuickControlsController { WindowsLink = () => true };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(default);
        await vm.DisconnectLiquidCoolingAsync(default);
        Assert.Equal("未连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("未连接", vm.LiquidCoolingFanStatusText);
        Assert.Equal("未连接", vm.LiquidCoolingPumpStatusText);
        Assert.True(vm.CanConnectLiquidCooling);
        await vm.ConnectLiquidCoolingAsync(default);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
    }

    [Theory]
    [InlineData("BluetoothLE#BluetoothLEprivate-id", true)]
    [InlineData("other-private-id", false)]
    public async Task CoolerLogsOnlyEndpointTypeOnce(string id, bool endpoint)
    {
        var controls = new RecordingQuickControlsController();
        await controls.SelectLiquidCoolingDeviceAsync(id, default);
        var log = new List<string>();
        var vm = CreateViewModel(quickControlsController: controls, diagnostic: (kind, line) =>
        {
            if (kind == "water-link") log.Add(line);
        });
        await vm.OpenLiquidCoolingAsync(default);
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Single(log, line => line == $"BluetoothLE endpoint={endpoint}");
        Assert.DoesNotContain(log, line => line.Contains(id, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DeferredCoolerPreflightRetriesAfterCooldownWithoutRepeatingSentCommands()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController { WindowsLink = () => false, RejectCoolerPreflight = true };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await vm.OpenLiquidCoolingAsync(default);
        controls.RejectCoolerPreflight = false;
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Equal(1, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
        now += TimeSpan.FromSeconds(31);
        await vm.RefreshLiquidCoolingRecoveryAsync(default);
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Equal(2, controls.CoolerPreflights);
        Assert.Equal(1, controls.LiquidConnectCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HealthyDrawerReadAfterScanRearmsOnlyTheUnchangedSelection(bool draft)
    {
        bool link = true;
        var controls = new RecordingQuickControlsController { WindowsLink = () => link };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(default);
        await vm.ScanLiquidCoolingDevicesAsync(default);
        if (draft) vm.SelectedLiquidCoolingDeviceId = "CoolingSystem LCT21001 (31:09)";
        await vm.OpenLiquidCoolingAsync(default);
        link = false;
        await vm.OpenLiquidCoolingAsync(default);
        Assert.Equal(draft ? 0 : 1, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task StaleCoolerRepairsOnceAcrossTriggersAndLogsOnlyChangedPeriodicReadings()
    {
        bool windows = false;
        var now = DateTimeOffset.UtcNow;
        var log = new List<string>();
        var controls = new RecordingQuickControlsController { WindowsLink = () => windows };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask, diagnostic: (kind, line) => { if (kind == "water-link") log.Add(line); });
        await vm.TryAutoConnectLiquidCoolingAsync(default);
        Assert.Equal(1, controls.LiquidConnectCalls);
        controls.LiquidReadFails = true;
        await vm.RefreshLiquidCoolingStatusAsync(default);
        controls.LiquidReadFails = false;
        await vm.OpenLiquidCoolingAsync(default);
        await vm.OnLiquidCoolingWakeAsync("unlock");
        await vm.OnLiquidCoolingWakeAsync("GCU reconnected");
        now += TimeSpan.FromSeconds(31);
        await vm.RefreshLiquidCoolingRecoveryAsync(default);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.True(vm.CanConnectLiquidCooling);
        Assert.DoesNotContain(log, line => line.StartsWith("periodic:", StringComparison.Ordinal));
        foreach (var trigger in new[] { "startup", "drawer", "unlock", "GCU reconnected" })
            Assert.Contains(log, line => line == trigger + ": GCU=True; Windows=False");
        windows = true;
        now += TimeSpan.FromSeconds(31);
        await vm.RefreshLiquidCoolingRecoveryAsync(default);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Contains("periodic: GCU=True; Windows=True", log);
        windows = false;
        now += TimeSpan.FromSeconds(31);
        await vm.RefreshLiquidCoolingRecoveryAsync(default);
        Assert.Equal(2, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task UserDisconnectSurvivesPreferenceToggleDrawerWakeAndPeriodicChecksUntilExplicitConnect()
    {
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(default);
        await vm.DisconnectLiquidCoolingAsync(default);
        controls.LiquidConnected = true; // stale OEM state returns
        bool windows = false;
        controls.WindowsLink = () => windows;
        controls.OnCoolerConnect = () => windows = true;
        vm.IsLiquidCoolingAutoConnectEnabled = false;
        vm.IsLiquidCoolingAutoConnectEnabled = true;
        await vm.OnLiquidCoolingWakeAsync("display on");
        await vm.TryAutoConnectLiquidCoolingAsync(default);
        await vm.OpenLiquidCoolingAsync(default);
        await vm.RefreshLiquidCoolingRecoveryAsync(default);
        Assert.Equal(0, controls.LiquidConnectCalls);
        Assert.True(vm.CanConnectLiquidCooling);
        await vm.ConnectLiquidCoolingAsync(default);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal(1, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task LiquidCooling_UnknownPermissionAllowsOnlyManualConnectionAndDisconnection()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false, LiquidCanControl = null };
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);

        Assert.True(vm.CanConnectLiquidCooling);
        Assert.False(vm.CanPrimeLiquidCooling);
        Assert.False(vm.CanResetLiquidCooling);
        Assert.False((await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None)).Succeeded);
        Assert.Equal(0, controls.LiquidConnectCalls);

        await vm.ConnectLiquidCoolingAsync(CancellationToken.None);

        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.True(vm.IsLiquidCoolingConnected);
        Assert.True(vm.CanDisconnectLiquidCooling);
        Assert.False(vm.CanPrimeLiquidCooling);
        Assert.False(vm.CanResetLiquidCooling);
    }

    [Fact]
    public async Task LiquidCooling_ExplicitDenialOrPrimingKeepsConnectionActionsUnavailable()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false, LiquidCanControl = false };
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.False(vm.CanConnectLiquidCooling);
        controls.LiquidConnected = true;
        await vm.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.False(vm.CanDisconnectLiquidCooling);

        controls.LiquidCanControl = null;
        controls.LiquidPriming = true;
        await vm.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.False(vm.CanConnectLiquidCooling);
        Assert.False(vm.CanDisconnectLiquidCooling);
    }

    [Fact]
    public async Task LiquidCooling_FirstUseScansSelectsAndConnectsGcuDiscoveredDevice()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.ScanLiquidCoolingDevicesAsync(CancellationToken.None);
        Assert.Equal(new[] { "CoolingSystem LCT22002 (59:05)", "CoolingSystem LCT21001 (31:09)" }, viewModel.LiquidCoolingDevices);

        viewModel.SelectedLiquidCoolingDeviceId = "CoolingSystem LCT21001 (31:09)";
        await viewModel.ConnectLiquidCoolingAsync(CancellationToken.None);

        Assert.Equal("CoolingSystem LCT21001 (31:09)", controls.SelectedLiquidDeviceId);
        Assert.True(controls.LiquidConnected);
        Assert.True(viewModel.IsLiquidCoolingConnected);
    }

    [Fact]
    public async Task RefreshLiquidCoolingStatus_TracksExternalDisconnectAndReconnect()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("60%", viewModel.LiquidCoolingFanStatusText);

        controls.LiquidConnected = false;
        await viewModel.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.Equal("未连接", viewModel.LiquidCoolingFanStatusText);
        Assert.Equal("未连接", viewModel.LiquidCoolingPumpStatusText);

        controls.LiquidFanDuty = 40;
        controls.LiquidConnected = true;
        await viewModel.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.Equal("40%", viewModel.LiquidCoolingFanStatusText);
        Assert.Equal("已开启", viewModel.LiquidCoolingPumpStatusText);

        // The pump card reports the official setting, so a zero value reads as switched off, not as stopped.
        controls.LiquidPumpDuty = 0;
        await viewModel.RefreshLiquidCoolingStatusAsync(CancellationToken.None);
        Assert.Equal("已关闭", viewModel.LiquidCoolingPumpStatusText);
    }

    [Fact]
    public async Task AutoConnectLiquidCooling_ConnectsRememberedDeviceAndUpdatesMonitor()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        var viewModel = CreateViewModel(
            quickControlsController: controls,
            verificationDelay: (_, _) => Task.CompletedTask);

        var result = await viewModel.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.True(viewModel.IsLiquidCoolingConnected);
        Assert.Contains("自动连接", viewModel.LiquidCoolingStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutoConnectLiquidCooling_DisabledPreferenceDoesNotTouchHardware()
    {
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        var viewModel = CreateViewModel(
            quickControlsController: controls,
            settings: new ApplicationSettings(AutoConnectLiquidCooling: false));

        var result = await viewModel.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task LiquidCoolingRecovery_ConfirmedUnexpectedDisconnectReconnectsOutsideDrawerWithoutScanning()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(0, controls.LiquidConnectCalls);
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.True(vm.IsLiquidCoolingConnected);
        Assert.Equal(0, controls.LiquidScanCalls);
        Assert.NotEqual(HomeDrawer.LiquidCooling, vm.ActiveDrawer);
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("selection")]
    [InlineData("preference")]
    [InlineData("priming")]
    [InlineData("shutdown")]
    public async Task LiquidCoolingRecovery_ManualIntentOrExitCancelsWithoutReconnectingOldDevice(string action)
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        switch (action)
        {
            case "disconnect": await vm.DisconnectLiquidCoolingAsync(CancellationToken.None); break;
            case "selection": vm.SelectedLiquidCoolingDeviceId = "CoolingSystem LCT21001 (31:09)"; break;
            case "preference": vm.IsLiquidCoolingAutoConnectEnabled = false; break;
            case "priming": await vm.StartLiquidCoolingPrimingAsync(CancellationToken.None); break;
            case "shutdown": vm.BeginShutdown(); break;
        }
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(0, controls.LiquidConnectCalls);
        if (action == "selection") Assert.Equal("CoolingSystem LCT21001 (31:09)", vm.SelectedLiquidCoolingDeviceId);
    }

    [Fact]
    public async Task LiquidCoolingRecovery_ManualDisconnectAlsoPreventsResumeStartupAutoconnect()
    {
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        var resumed = await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        Assert.False(resumed.Succeeded);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    // A disconnect that did not happen takes nothing away: the cooler is still connected, so the reconnect after
    // a later unexpected drop works as it did before the click.
    [Fact]
    public async Task ManualDisconnectThatFails_LeavesAutomaticConnectionAsItWas()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController
        {
            DisconnectRejection = ControlResult.Rejected("断开命令发送后未得到已断开状态。")
        };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);

        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("断开未完成，水冷仍处于连接状态。", vm.LiquidCoolingStatusText);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);

        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(1, controls.LiquidConnectCalls);
        Assert.True(vm.IsLiquidCoolingConnected);
    }

    // No reply says whether the disconnect happened. Automatic connection stays paused, and the status says how
    // to resume it.
    [Fact]
    public async Task ManualDisconnectWithoutAnAnswer_KeepsAutomaticConnectionPausedAndSaysSo()
    {
        var controls = new RecordingQuickControlsController { DisconnectException = new TimeoutException("no reply") };
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        controls.PartialLiquidReply = true;

        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("断开结果未确认，自动连接已暂停；之后在本页手动连接即可恢复。", vm.LiquidCoolingStatusText);

        controls.PartialLiquidReply = false;
        controls.LiquidConnected = false;
        await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        await vm.OnLiquidCoolingWakeAsync("unlock");
        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    // The GCU still says connected, but Windows now says the link is down. That is not "still connected": the
    // disconnect stays unconfirmed, and nothing connects or repairs the link on its own.
    [Fact]
    public async Task ManualDisconnectThatFailsWhileWindowsSaysTheLinkIsDown_StaysPaused()
    {
        var now = DateTimeOffset.UtcNow;
        bool? windows = true;
        var controls = new RecordingQuickControlsController
        {
            WindowsLink = () => windows,
            DisconnectRejection = ControlResult.Rejected("断开命令发送后未得到已断开状态。")
        };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);

        windows = false;
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("断开结果未确认，自动连接已暂停；之后在本页手动连接即可恢复。", vm.LiquidCoolingStatusText);

        await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        await vm.OnLiquidCoolingWakeAsync("unlock");
        for (var tick = 0; tick < 2; tick++)
        {
            now += TimeSpan.FromSeconds(31);
            await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        }
        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    // The disconnect was sent but not confirmed: the GCU still says connected and Windows cannot tell. That is not
    // "still connected", so automatic connection stays paused. When Windows then says the link is down while the
    // GCU still says connected, nothing connects the cooler again.
    [Fact]
    public async Task ManualDisconnectWithTheLinkUnknown_StaysPausedWhenWindowsLaterSaysDown()
    {
        var now = DateTimeOffset.UtcNow;
        bool? windows = true;
        var controls = new RecordingQuickControlsController
        {
            WindowsLink = () => windows,
            DisconnectRejection = ControlResult.Rejected("断开命令发送后未得到已断开状态。")
        };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);

        windows = null;
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("断开结果未确认，自动连接已暂停；之后在本页手动连接即可恢复。", vm.LiquidCoolingStatusText);

        windows = false;
        await vm.OnLiquidCoolingWakeAsync("unlock");
        for (var tick = 0; tick < 2; tick++)
        {
            now += TimeSpan.FromSeconds(31);
            await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        }
        await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    // A disconnect refused before anything was sent changed nothing. The refusal is shown, and automatic connection
    // stays as it was, even where Windows cannot tell whether the link is up.
    [Fact]
    public async Task ManualDisconnectRefusedBeforeSending_LeavesAutomaticConnectionAsItWas()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController
        {
            WindowsLink = () => null,
            DisconnectRejection = ControlResult.Rejected("当前水冷状态不允许连接操作，未发送命令。") with { NoCommandIssued = true }
        };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);

        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("当前水冷状态不允许连接操作，未发送命令。", vm.LiquidCoolingStatusText);

        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(1, controls.LiquidConnectCalls);
    }

    // Refused before anything was sent, with a follow-up read that says nothing about the link: automatic
    // reconnection still gets back what it held. Once periodic reads find the cooler again, its next drop is
    // reconnected with no other check in between.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualDisconnectRefusedBeforeSendingWithoutAnAnswer_KeepsWatchingTheCooler(bool readFails)
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController
        {
            DisconnectRejection = ControlResult.Rejected("GCU 未返回水冷状态，未发送连接命令。") with { NoCommandIssued = true }
        };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);

        if (readFails) controls.LiquidReadFails = true;
        else controls.PartialLiquidReply = true;
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("GCU 未返回水冷状态，未发送连接命令。", vm.LiquidCoolingStatusText);

        controls.LiquidReadFails = false;
        controls.PartialLiquidReply = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(1, controls.LiquidConnectCalls);
    }

    // The cooler was plainly disconnected, and the layer confirms the connect. The reply read after it lacks the
    // connection fields: the confirmation stands, and a later unexpected drop is reconnected.
    [Fact]
    public async Task ConnectConfirmedByTheLayer_StandsAgainstAFollowUpReplyWithoutConnectionFields()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        controls.OnRecover = () => controls.PartialLiquidReply = true;
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("未连接", vm.LiquidCoolingConnectionStatusText);

        await vm.ConnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("Windows 与官方服务均报告水冷已连接。", vm.LiquidCoolingStatusText);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("60%", vm.LiquidCoolingFanStatusText);

        controls.OnRecover = null;
        controls.PartialLiquidReply = false;
        controls.LiquidConnected = false;
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        now += TimeSpan.FromSeconds(3);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(2, controls.LiquidConnectCalls);
    }

    // A failed disconnect after an earlier one that worked puts back what the earlier one left: automatic
    // connection stays off, and a healthy check after a wake does not turn it back on.
    [Fact]
    public async Task ManualDisconnectThatFailsAfterAnEarlierOne_KeepsAutomaticConnectionOff()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController();
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("设备已断开", vm.LiquidCoolingStatusText);

        // Connected again from somewhere else; this time the disconnect does not happen.
        controls.LiquidConnected = true;
        controls.DisconnectRejection = ControlResult.Rejected("断开命令发送后未得到已断开状态。");
        await vm.DisconnectLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("断开未完成，水冷仍处于连接状态。", vm.LiquidCoolingStatusText);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);

        await vm.OnLiquidCoolingWakeAsync("unlock");
        controls.LiquidConnected = false;
        for (var tick = 0; tick < 3; tick++)
        {
            now += TimeSpan.FromSeconds(3);
            await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        }
        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    // A connect command that fails is reported as a failed command. The state is read once more and shown as found,
    // not marked unreadable, and the command is not sent again.
    [Fact]
    public async Task AutomaticConnectWhoseCommandFails_ReportsTheCommandAndShowsTheStateRead()
    {
        var controls = new RecordingQuickControlsController
        {
            LiquidConnected = false,
            RecoverException = new TimeoutException("GCU 未响应")
        };
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);

        var result = await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("水冷连接命令失败：GCU 未响应", vm.LiquidCoolingStatusText);
        Assert.Equal("未连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal(1, controls.CoolerPreflights);
        Assert.True(vm.CanConnectLiquidCooling);
    }

    // When the read after a failed command fails too, the command's own message stays and the link shows as
    // unknown, not as what was there before the command.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectWhoseCommandAndFollowUpReadBothFail_KeepsTheCommandMessage(bool manual)
    {
        var controls = new RecordingQuickControlsController
        {
            LiquidConnected = false,
            RecoverException = new TimeoutException("GCU 未响应")
        };
        controls.OnRecover = () => controls.LiquidReadFails = true;
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);
        if (manual)
        {
            await vm.OpenLiquidCoolingAsync(CancellationToken.None);
            await vm.ConnectLiquidCoolingAsync(CancellationToken.None);
        }
        else Assert.False((await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None)).Succeeded);

        Assert.Equal("水冷连接命令失败：GCU 未响应", vm.LiquidCoolingStatusText);
        Assert.Equal("状态未知", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("状态未知", vm.LiquidCoolingFanStatusText);
        Assert.Equal(1, controls.CoolerPreflights);
    }

    // GCU replies without the connection fields say nothing about the link. The last plain answer for the same
    // cooler stays on screen with its readings, and no trigger connects or repairs on such a reply.
    [Fact]
    public async Task RepliesWithoutConnectionFields_KeepTheLastAnswerAndNeverConnect()
    {
        var now = DateTimeOffset.UtcNow;
        var log = new List<string>();
        var controls = new RecordingQuickControlsController { WindowsLink = () => true };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now,
            verificationDelay: (_, _) => Task.CompletedTask,
            diagnostic: (kind, line) => { if (kind == "water-status") log.Add(line); });
        await vm.OpenLiquidCoolingAsync(CancellationToken.None);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);

        controls.PartialLiquidReply = true;
        await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        await vm.OnLiquidCoolingWakeAsync("display on");
        for (var tick = 0; tick < 2; tick++)
        {
            now += TimeSpan.FromSeconds(31);
            await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        }

        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
        Assert.Equal("已连接", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("60%", vm.LiquidCoolingFanStatusText);
        Assert.Equal("已开启", vm.LiquidCoolingPumpStatusText);
        Assert.Single(log, line => line.StartsWith("reply without connection fields", StringComparison.Ordinal));
    }

    // With no earlier answer, such a reply leaves the link unknown. Windows reports the link up, and still nothing
    // is sent: the cooler may well be connected.
    [Fact]
    public async Task FirstReplyWithoutConnectionFields_IsUnconfirmedAndSendsNothing()
    {
        var controls = new RecordingQuickControlsController { WindowsLink = () => true, PartialLiquidReply = true };
        var vm = CreateViewModel(quickControlsController: controls, verificationDelay: (_, _) => Task.CompletedTask);

        await vm.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        await vm.OnLiquidCoolingWakeAsync("unlock");
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);

        Assert.Equal(0, controls.CoolerPreflights);
        Assert.Equal(0, controls.LiquidConnectCalls);
        Assert.Equal("连接状态未确认", vm.LiquidCoolingConnectionStatusText);
        Assert.Equal("状态未知", vm.LiquidCoolingFanStatusText);
    }

    [Fact]
    public async Task LiquidCoolingRecovery_NeverConnectedSessionDoesNotAutoEnableSavedDevice()
    {
        var now = DateTimeOffset.UtcNow;
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        var vm = CreateViewModel(quickControlsController: controls, utcNow: () => now);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        now += TimeSpan.FromMinutes(1);
        await vm.RefreshLiquidCoolingRecoveryAsync(CancellationToken.None);
        Assert.Equal(0, controls.LiquidConnectCalls);
        Assert.Equal(0, controls.LiquidScanCalls);
    }

    [Fact]
    public void LiquidCoolingAutoConnectPreference_PersistsWithoutTouchingHardware()
    {
        var store = new RecordingSettingsStore();
        var controls = new RecordingQuickControlsController { LiquidConnected = false };
        var viewModel = CreateViewModel(store, quickControlsController: controls);

        viewModel.IsLiquidCoolingAutoConnectEnabled = false;

        Assert.False(store.LastSaved!.AutoConnectLiquidCooling);
        Assert.Equal(0, controls.LiquidConnectCalls);
    }

    [Fact]
    public async Task Priming_StartsFromIdleAndLocksWaterControlsUntilOfficialStateEnds()
    {
        var controls = new RecordingQuickControlsController { LiquidPriming = false };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenLiquidCoolingAsync(CancellationToken.None);

        Assert.True(viewModel.CanPrimeLiquidCooling);
        await viewModel.StartLiquidCoolingPrimingAsync(CancellationToken.None);

        Assert.True(viewModel.IsLiquidCoolingPriming);
        Assert.True(viewModel.IsLiquidCoolingPrimingNoticeVisible);
        Assert.False(viewModel.CanPrimeLiquidCooling);
        Assert.False(viewModel.CanDisconnectLiquidCooling);
        Assert.False(viewModel.CanResetLiquidCooling);

        controls.LiquidPriming = false;
        await viewModel.RefreshLiquidCoolingStatusAsync(CancellationToken.None);

        Assert.False(viewModel.IsLiquidCoolingPriming);
        Assert.False(viewModel.IsLiquidCoolingPrimingNoticeVisible);
        Assert.True(viewModel.CanPrimeLiquidCooling);
    }

    [Fact]
    public async Task OpenDisplay_DetectsCurrentModeAndEveryRateExposedByCurrentGpuPath()
    {
        var display = new RecordingDisplayController(new(
            "DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240, 300]));
        var viewModel = CreateViewModel(
            quickControlsController: new RecordingQuickControlsController(),
            displayController: display);

        await viewModel.OpenDisplayAsync(CancellationToken.None);

        Assert.Equal(HomeDrawer.DisplayColor, viewModel.ActiveDrawer);
        Assert.Equal("2560 × 1600", viewModel.DisplayResolutionText);
        Assert.Equal("240 Hz", viewModel.CurrentDisplayRefreshRateText);
        Assert.Equal([60, 240, 300], viewModel.DisplayRefreshRates);
        Assert.Equal(240, viewModel.SelectedDisplayRefreshRateHz);
    }

    [Fact]
    public async Task OpenDisplay_PreservesWindowsModesAndReportsOemReadFailureWithoutExitInstruction()
    {
        var display = new RecordingDisplayController(new(
            "DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240]));
        var controls = new RecordingQuickControlsController
        {
            DisplayFeatureReadException = new InvalidOperationException(
                "检测到 CCUWinUI 正在运行，已拒绝写入以避免争用 GCU。")
        };
        var viewModel = CreateViewModel(quickControlsController: controls, displayController: display);

        await viewModel.OpenDisplayAsync(CancellationToken.None);

        Assert.Equal("240 Hz", viewModel.CurrentDisplayRefreshRateText);
        Assert.Equal([60, 240], viewModel.DisplayRefreshRates);
        Assert.Equal(240, viewModel.SelectedDisplayRefreshRateHz);
        Assert.Contains("OEM 显示功能状态读取失败", viewModel.DisplayColorStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("关闭机械革命控制中心", viewModel.DisplayColorStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshRateApplyUsesDetectedControllerState()
    {
        var display = new RecordingDisplayController(new(
            "DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240, 300]));
        var viewModel = CreateViewModel(displayController: display);
        await viewModel.OpenDisplayAsync(CancellationToken.None);

        viewModel.SelectedDisplayRefreshRateHz = 300;
        await viewModel.ApplyDisplayRefreshRateAsync(CancellationToken.None);

        Assert.Equal(300, display.LastAppliedRefreshRateHz);
        Assert.Equal("300 Hz", viewModel.CurrentDisplayRefreshRateText);
    }

    [Fact]
    public async Task UnsupportedOemDisplayPartsAreHiddenWhileTheRefreshRateStays()
    {
        var controls = new RecordingQuickControlsController
        {
            DisplayFeatures = new(null, null, null, false, false)
        };
        var display = new RecordingDisplayController(new(
            "DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240]));
        var viewModel = CreateViewModel(quickControlsController: controls, displayController: display);

        await viewModel.OpenDisplayAsync(CancellationToken.None);

        Assert.False(viewModel.SupportsDisplayColorManagement);
        Assert.False(viewModel.SupportsMiniLedLocalDimming);
        Assert.True(viewModel.SupportsDisplayRefreshRate);
        Assert.True(viewModel.CanChangeDisplayRefreshRate);
        Assert.Equal([60, 240], viewModel.DisplayRefreshRates);
    }

    [Fact]
    public async Task OptionalSystemAndPowerCapabilitiesFollowNullableOemReadback()
    {
        var controls = new RecordingQuickControlsController
        {
            SystemToggles = new(true, true, null, null, null),
            PowerSettings = new(null, false, null, null, null, null, null)
        };
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.OpenKeyboardControlsAsync(CancellationToken.None);
        await viewModel.OpenBatteryAsync(CancellationToken.None);

        Assert.True(viewModel.SupportsWifiToggle);
        Assert.True(viewModel.SupportsBluetoothToggle);
        Assert.False(viewModel.SupportsTouchpadToggle);
        Assert.False(viewModel.SupportsWebcamToggle);
        Assert.False(viewModel.SupportsCopilotKeyToggle);
        Assert.False(viewModel.SupportsUsbChargingWhileOff);
        Assert.False(viewModel.SupportsAcAutoBoot);
        Assert.False(viewModel.SupportsHighPerformancePowerMode);
        Assert.False(viewModel.SupportsDeepSleep);
        Assert.False(viewModel.SupportsBatteryChargeLimit);
    }

    [Fact]
    public async Task FailedOemDisplayWrites_ReassertOneWayBindingsAndKeepReadbackState()
    {
        var controls = new RecordingQuickControlsController
        {
            DisplayColorResult = ControlResult.Rejected("色域未收敛"),
            DisplayColorEnabledResult = ControlResult.Rejected("色彩开关未收敛"),
            LocalDimmingResult = ControlResult.Rejected("局部调光未收敛")
        };
        var viewModel = CreateViewModel(quickControlsController: controls);
        await viewModel.OpenDisplayAsync(CancellationToken.None);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        await viewModel.SetDisplayColorAsync(DisplayColorMode.P3, CancellationToken.None);
        await viewModel.SetDisplayColorManagementAsync(false, CancellationToken.None);
        await viewModel.SetMiniLedLocalDimmingAsync(true, CancellationToken.None);

        Assert.Equal(DisplayColorMode.Default, viewModel.SelectedDisplayColorMode);
        Assert.True(viewModel.IsDisplayColorManagementEnabled);
        Assert.False(viewModel.IsMiniLedLocalDimmingEnabled);
        Assert.Contains(nameof(MainWindowViewModel.SelectedDisplayColorMode), changes);
        Assert.Contains(nameof(MainWindowViewModel.IsDisplayColorManagementEnabled), changes);
        Assert.Contains(nameof(MainWindowViewModel.IsMiniLedLocalDimmingEnabled), changes);
    }

    [Fact]
    public async Task AutomaticRefreshRate_UsesMinimumOnDcAndRestoresPreferredRateOnAc()
    {
        var store = new RecordingSettingsStore();
        var display = new RecordingDisplayController(new(
            "DISPLAY1", "内置显示器", 2560, 1600, 240, [60, 240, 300]));
        var viewModel = new MainWindowViewModel(
            CreateDashboard(),
            new ApplicationSettings(AutomaticRefreshRate: true, PreferredAcRefreshRateHz: 300),
            store,
            new RecordingStartupRegistration(),
            displayController: display);
        await viewModel.OpenDisplayAsync(CancellationToken.None);

        await viewModel.ApplyAutomaticRefreshRateForPowerSourceAsync(onAcPower: false, CancellationToken.None);
        await viewModel.ApplyAutomaticRefreshRateForPowerSourceAsync(onAcPower: true, CancellationToken.None);

        Assert.Equal([60, 300], display.AppliedRefreshRatesHz);
        Assert.True(viewModel.IsAutomaticRefreshRateEnabled);
        Assert.Equal(2, display.TemporaryCalls);
        Assert.Null(store.LastSaved);
    }

    [Fact]
    public async Task AutomaticRefreshRate_LatestAcEventSurvivesBusyDcRead()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var display = new RecordingDisplayController(new("DISPLAY1", "Panel", 2560, 1600, 240, [60, 240, 300]))
        {
            BeforeRead = () => ++calls == 1 ? waiting.Task : Task.CompletedTask
        };
        var vm = CreateViewModel(displayController: display,
            settings: new(AutomaticRefreshRate: true, PreferredAcRefreshRateHz: 300));
        var dc = vm.ApplyAutomaticRefreshRateForPowerSourceAsync(false, CancellationToken.None);
        var ac = vm.ApplyAutomaticRefreshRateForPowerSourceAsync(true, CancellationToken.None);
        waiting.SetResult();
        await Task.WhenAll(dc, ac);
        Assert.Equal([300], display.AppliedRefreshRatesHz);
    }

    [Fact]
    public async Task AutomaticRefreshRate_DisableCancelsQueuedLowRateAndRestores()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var display = new RecordingDisplayController(new("DISPLAY1", "Panel", 2560, 1600, 240, [60, 240]))
        {
            BeforeRead = () => ++calls == 1 ? waiting.Task : Task.CompletedTask
        };
        var vm = CreateViewModel(displayController: display, settings: new(AutomaticRefreshRate: true));
        var dc = vm.ApplyAutomaticRefreshRateForPowerSourceAsync(false, CancellationToken.None);
        var disabling = vm.SetAutomaticRefreshRateAsync(false, CancellationToken.None);
        waiting.SetResult();
        await Task.WhenAll(dc, disabling);
        Assert.Empty(display.AppliedRefreshRatesHz);
        Assert.Equal(1, display.RestoreCalls);
        Assert.False(vm.IsAutomaticRefreshRateEnabled);
    }

    [Fact]
    public void BatteryChargeLimit_DefaultIs80WithoutHardwareWrites()
    {
        var controls = new RecordingQuickControlsController();
        var viewModel = CreateViewModel(quickControlsController: controls);

        Assert.Equal(80, viewModel.BatteryChargeLimitPercent);
        Assert.False(viewModel.SupportsBatteryChargeLimit);
        Assert.Null(controls.LastBatteryChargeLimitPercent);
    }

    [Theory]
    [InlineData(null, 80, false)]
    [InlineData(0, 80, false)]
    [InlineData(101, 80, false)]
    [InlineData(65, 65, true)]
    [InlineData(100, 100, true)]
    public async Task OpenBattery_OnlyValidReadbackOverridesDefaultAndNeverWrites(int? readback, int expected, bool supported)
    {
        var controls = new RecordingQuickControlsController
        {
            PowerSettings = new(true, true, false, true, true, 30, readback)
        };
        var viewModel = CreateViewModel(quickControlsController: controls);

        await viewModel.OpenBatteryAsync(CancellationToken.None);

        Assert.Equal(expected, viewModel.BatteryChargeLimitPercent);
        Assert.Equal(supported, viewModel.SupportsBatteryChargeLimit);
        Assert.Null(controls.LastBatteryChargeLimitPercent);
    }

    [Fact]
    public void WindowScale_DefaultAndOptionsAreStable()
    {
        var viewModel = CreateViewModel();
        Assert.Equal(100, viewModel.WindowScalePercent);
        Assert.Equal([70, 80, 90, 100, 110, 120, 130], viewModel.WindowScaleOptions);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(95)]
    [InlineData(140)]
    public void WindowScale_InvalidSavedValueNormalizesTo100WithoutWriting(int invalid)
    {
        var store = new RecordingSettingsStore();
        var viewModel = CreateViewModel(store: store, settings: new(WindowScalePercent: invalid));
        Assert.Equal(100, viewModel.WindowScalePercent);
        Assert.Null(store.LastSaved);
    }

    [Fact]
    public void WindowScale_SuccessfulChangePersistsAndNotifiesOnlyOnce()
    {
        var store = new RecordingSettingsStore();
        var viewModel = CreateViewModel(store: store);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        viewModel.WindowScalePercent = 80;
        viewModel.WindowScalePercent = 80;
        viewModel.WindowScalePercent = 85;

        Assert.Equal(80, viewModel.WindowScalePercent);
        Assert.Equal(80, store.LastSaved!.WindowScalePercent);
        Assert.Single(changed, property => property == nameof(MainWindowViewModel.WindowScalePercent));
        Assert.Equal(80, CreateViewModel(settings: store.LastSaved).WindowScalePercent);
    }

    [Fact]
    public void WindowScale_SaveFailureKeepsPreviousValueAndDoesNotNotifyChange()
    {
        var store = new RecordingSettingsStore { ThrowOnSave = true };
        var viewModel = CreateViewModel(store: store);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        viewModel.WindowScalePercent = 130;

        Assert.Equal(100, viewModel.WindowScalePercent);
        Assert.DoesNotContain(nameof(MainWindowViewModel.WindowScalePercent), changed);
        Assert.Contains("设置保存失败", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ObservedEchoOfTheShownMode_LeavesTheDynamicCapAndItsWindowAlone()
    {
        var dynamic = new FakeDynamicPower();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000));
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency);

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));

        // 3000 is the dynamic cap, not a value to overwrite with the Office cap of 3100.
        Assert.Equal(0, dynamic.Prepares);
        Assert.Null(frequency.LastApplied);
    }

    [Fact]
    public async Task ObservedModeChange_RestoresTheDynamicCapBeforeWritingTheProfileCap()
    {
        var order = new List<string>();
        var dynamic = new FakeDynamicPower { Order = order };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000))
        {
            BeforeApply = _ => { order.Add("apply"); return Task.CompletedTask; }
        };
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency);

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.Equal(new[] { "prepare", "apply" }, order);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(4000), frequency.LastApplied);
    }

    [Fact]
    public async Task ObservedModeChange_WhileTheDynamicRestoreIsOwed_WritesNothing()
    {
        var dynamic = new FakeDynamicPower { LeaveRecoveryPending = true };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000));
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency);

        Assert.False(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Balanced), CancellationToken.None));

        Assert.Equal(1, dynamic.Prepares);
        Assert.Null(frequency.LastApplied);
        Assert.Contains("动态频率恢复未完成", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupResync_OfTheShownMode_RestoresTheDynamicCapAndThenSyncs()
    {
        var dynamic = new FakeDynamicPower();
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000));
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency);

        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));

        Assert.Equal(1, dynamic.Prepares);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3100), frequency.LastApplied);
    }

    [Fact]
    public async Task PrepareForExit_WaitsForTheChangeUnderWayAndThenLetsNothingStart()
    {
        var release = new TaskCompletionSource();
        var cpu = new BlockingCpuPolicyController(new CpuPolicy(75, 85, null), release.Task);
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateCustomFrequencyViewModelAsync(cpu, frequency);

        var applying = viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        await cpu.Entered;
        Assert.False(viewModel.TryClaimForExitRecovery());
        var exit = viewModel.PrepareForExitAsync(Timeout.InfiniteTimeSpan);
        await Task.Delay(100);
        Assert.False(exit.IsCompleted);

        release.SetResult();
        await applying;

        Assert.True(await exit);
        Assert.True(viewModel.TryClaimForExitRecovery());
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3100), frequency.LastApplied);
        var applied = frequency.AppliedPolicies.Count;
        using var refused = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => viewModel.ApplyPerformancePolicyAsync(refused.Token));
        Assert.Equal(applied, frequency.AppliedPolicies.Count);
    }

    [Fact]
    public async Task PrepareForExit_WhenTheChangeOverrunsTheWait_ReportsItSoExitSkipsTheRestores()
    {
        var release = new TaskCompletionSource();
        var cpu = new BlockingCpuPolicyController(new CpuPolicy(75, 85, null), release.Task);
        var viewModel = await CreateCustomFrequencyViewModelAsync(
            cpu, new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0)));

        var applying = viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        await cpu.Entered;

        Assert.False(await viewModel.PrepareForExitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.False(viewModel.TryClaimForExitRecovery());

        release.SetResult();
        await applying;
    }

    [Fact]
    public async Task PrepareForExit_WhenTheChangeNeverEnds_KeepsWaitingAndAForcedExitSkipsTheRestores()
    {
        // A hardware call that never returns: the tray keeps waiting, and the forced exit it then
        // offers ends in App.OnExit, which must not claim the gate the change still holds.
        var cpu = new BlockingCpuPolicyController(new CpuPolicy(75, 85, null), new TaskCompletionSource().Task);
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(0));
        var viewModel = await CreateCustomFrequencyViewModelAsync(cpu, frequency);

        _ = viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        await cpu.Entered;

        var exit = viewModel.PrepareForExitAsync(Timeout.InfiniteTimeSpan);
        await Task.Delay(200);
        Assert.False(exit.IsCompleted);

        Assert.False(viewModel.TryClaimForExitRecovery());
        // Nothing new starts meanwhile.
        Assert.False(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Null(frequency.LastApplied);
    }

    [Fact]
    public async Task ExitAfterAChangeUnderWay_RestoresAllSixWindowsValuesToTheBaseline()
    {
        var api = new MemoryFrequencyApi();
        var original = new ProcessorFrequencyLimitPolicy(0, 2100, 0, 2200, 0, 2300);
        api.Set(original);
        var windows = new RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController(
            api, new MemoryFrequencyLeaseStore());
        var gate = new FrequencyWriteGate(windows);
        var release = new TaskCompletionSource();
        var cpu = new BlockingCpuPolicyController(new CpuPolicy(75, 85, null), release.Task);
        var viewModel = await CreateCustomFrequencyViewModelAsync(cpu, gate);

        var applying = viewModel.ApplyPerformancePolicyAsync(CancellationToken.None);
        await cpu.Entered;
        var exit = viewModel.PrepareForExitAsync(TimeSpan.FromSeconds(30));
        release.SetResult();
        await applying;
        Assert.True(await exit);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3100), await windows.ReadAsync(CancellationToken.None));

        // What App.OnExit does once the change has ended.
        gate.BeginShutdown();
        Assert.True(viewModel.TryClaimForExitRecovery());
        Assert.True((await windows.RecoverAsync(CancellationToken.None)).Succeeded);

        Assert.Equal(original, await windows.ReadAsync(CancellationToken.None));
        Assert.False((await gate.ApplyAsync(ProcessorFrequencyLimitPolicy.Uniform(2500), CancellationToken.None)).Succeeded);
        Assert.Equal(original, await windows.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task UncheckedDynamicRecord_EchoWritesNothingButAResyncChecksItFirst()
    {
        // Dynamic power is off, but the start-up check timed out before reading its record.
        var dynamic = new FakeDynamicPower { Status = new(false, "off", 0, IsLimited: false, HasRecoveryPending: false) };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000));
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency, dynamicStartupCheck: Task.FromResult(false));

        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Equal(0, dynamic.Prepares);
        Assert.Null(frequency.LastApplied);

        Assert.True(await viewModel.SynchronizeControlSessionAsync(CancellationToken.None));
        Assert.Equal(1, dynamic.Prepares);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3100), frequency.LastApplied);

        // A later echo starts no check and leaves the dynamic layer alone.
        Assert.True(await viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None));
        Assert.Equal(1, dynamic.Prepares);
    }

    [Fact]
    public async Task ResyncMergedIntoAPendingObservation_ReportsThatObservationsRealOutcome()
    {
        var dynamic = new FakeDynamicPower { LeaveRecoveryPending = true };
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3000));
        var hold = new TaskCompletionSource();
        var delays = 0;
        var viewModel = await CreateDynamicSyncViewModelAsync(dynamic, frequency,
            verificationDelay: (_, _) => Interlocked.Increment(ref delays) == 1 ? hold.Task : Task.CompletedTask,
            readInitialMode: false);

        // The first report of Office is pending in its settle wait when the start-up resync for it arrives.
        var observed = viewModel.ObservePlatformModeAsync(new(PlatformMode.Office), CancellationToken.None);
        var resync = viewModel.SynchronizeControlSessionAsync(CancellationToken.None);
        Assert.False(resync.IsCompleted);
        hold.SetResult();

        // The resync waits for the pending check, which had to restore the dynamic layer and failed.
        Assert.False(await resync);
        Assert.False(await observed);
        Assert.Equal(1, dynamic.Prepares);
        Assert.Null(frequency.LastApplied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeftoverDynamicCapAfterAStartupTimeout_NeverBecomesTheManualOriginal(bool dynamicRestoreFails)
    {
        // Codex's reproduction: an abnormal exit left the dynamic cap (3000 on AC over no cap) and
        // its record; at the next start a slow Boost restore used up the budget before the
        // dynamic record was read; then the automatic sync wants the Office cap of 3400.
        var api = new MemoryFrequencyApi();
        api.Set(ProcessorFrequencyLimitPolicy.Uniform(0));
        api.SetAc(3000);
        var dynamicStore = new MemoryDynamicLeaseStore
        {
            Lease = new(1, new(api.Scheme, true), new(0, 0, 0), new(3000, 3000, 3000))
        };
        var dynamicController = new DynamicPowerController(
            new RevoHelper.Hardware.Windows.PowerPolicy.WindowsDynamicFrequencyBackend(api, () => true), dynamicStore);
        var manual = new RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController(
            api, new MemoryFrequencyLeaseStore());
        var gate = new FrequencyWriteGate(manual);
        var experiments = new ExperimentalControlsViewModel(dynamicController, dynamicStartupCheck: Task.FromResult(false));
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings>
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3400, MaximumProcessorFrequencyConfigured: true)
            });
        var viewModel = CreateViewModel(new RecordingSettingsStore(),
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: gate,
            verificationDelay: (_, _) => Task.CompletedTask,
            settings: settings,
            experiments: experiments);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        api.FailNextAcWrite = dynamicRestoreFails;

        var synced = await viewModel.SynchronizeControlSessionAsync(CancellationToken.None);

        if (dynamicRestoreFails)
        {
            // Nothing manual was written over the dynamic cap; its record waits for a retry.
            Assert.False(synced);
            Assert.Equal(new ProcessorFrequencyLimitPolicy(3000, 0, 3000, 0, 3000, 0), await manual.ReadAsync(CancellationToken.None));
            Assert.NotNull(dynamicStore.Lease);
            return;
        }

        Assert.True(synced);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), await manual.ReadAsync(CancellationToken.None));

        // What App.OnExit does: the dynamic layer first, then the manual record.
        gate.BeginShutdown();
        Assert.True(viewModel.TryClaimForExitRecovery());
        Assert.True(await LayeredFrequencyRecovery.RunAsync(
            experiments.ShutdownAsync,
            async token => (await manual.RecoverAsync(token)).Succeeded,
            CancellationToken.None));

        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), await manual.ReadAsync(CancellationToken.None));
    }

    private static async Task<MainWindowViewModel> CreateDynamicSyncViewModelAsync(
        FakeDynamicPower dynamic,
        RecordingFrequencyLimitController frequency,
        Task<bool>? dynamicStartupCheck = null,
        Func<TimeSpan, CancellationToken, Task>? verificationDelay = null,
        bool readInitialMode = true)
    {
        var settings = new ApplicationSettings(PerformanceProfiles:
            new Dictionary<string, PerformanceProfileSettings>
            {
                ["office:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 3100, MaximumProcessorFrequencyConfigured: true),
                ["balanced:1"] = new(45, 55, ProcessorBoostMode.EfficientEnabled, 4000, MaximumProcessorFrequencyConfigured: true)
            });
        var viewModel = CreateViewModel(new RecordingSettingsStore(),
            cpuPolicyController: new RecordingCpuPolicyController(new(45, 55, null)),
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: frequency,
            verificationDelay: verificationDelay ?? ((_, _) => Task.CompletedTask),
            settings: settings,
            experiments: new ExperimentalControlsViewModel(dynamic, dynamicStartupCheck: dynamicStartupCheck));
        if (readInitialMode) await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        return viewModel;
    }

    private static async Task<MainWindowViewModel> CreateCustomFrequencyViewModelAsync(
        ICpuPolicyController cpu,
        IProcessorFrequencyLimitController frequency)
    {
        var viewModel = CreateViewModel(new RecordingSettingsStore(),
            cpuPolicyController: cpu,
            boostController: new RecordingBoostController(
                new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled)),
            platformModeController: new RecordingPlatformModeController(new(PlatformMode.Office)),
            frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        await viewModel.InitializePlatformModeAsync(CancellationToken.None);
        await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
        viewModel.SelectCustomProfile(1);
        viewModel.SelectedPl1Watts = 35;
        viewModel.SelectedPl2Watts = 35;
        viewModel.IsProcessorFrequencyLimitEnabled = true;
        viewModel.SelectedMaximumProcessorFrequencyMhz = 3100;
        return viewModel;
    }

    private sealed class FakeDynamicPower : IDynamicPowerController
    {
        public DynamicPowerStatus Status { get; set; } = new(true, "on", 0, IsLimited: true, HasRecoveryPending: false);
        public int Prepares { get; private set; }
        public bool LeaveRecoveryPending { get; init; }
        public List<string>? Order { get; init; }
        public Task SetEnabledAsync(bool enabled, CancellationToken token) => Task.CompletedTask;
        public Task ObserveAsync(HardwareTelemetrySnapshot sample, CancellationToken token) => Task.CompletedTask;
        public Task RecoverAsync(CancellationToken token) => Task.CompletedTask;
        public Task PauseAsync(string reason, CancellationToken token) => Task.CompletedTask;
        public Task PrepareForExternalChangeAsync(string reason, CancellationToken token)
        {
            Prepares++;
            Order?.Add("prepare");
            Status = Status with { IsLimited = false, HasRecoveryPending = LeaveRecoveryPending };
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingCpuPolicyController(CpuPolicy current, Task release) : ICpuPolicyController
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CpuPolicy current = current;
        public Task Entered => entered.Task;
        public ValueTask<CpuPolicy?> ReadCpuPolicyAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<CpuPolicy?>(current);
        public async ValueTask<ControlResult> ApplyCpuPolicyAsync(CpuPolicy policy, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await release;
            current = policy;
            return new ControlResult(true, "ok");
        }
    }

    private sealed class MemoryFrequencyApi : RevoHelper.Hardware.Windows.PowerPolicy.IPowerProfileApi
    {
        private readonly Dictionary<(bool Ac, Guid Setting), uint> values = [];
        public Guid Scheme { get; } = Guid.Parse("5b6a1f0e-58a4-4c9b-9f0e-2c8d7a6b5c4d");
        public bool FailNextAcWrite { get; set; }
        // Values written through the API; Set and SetAc stand for something else and are not counted.
        public int Writes { get; private set; }

        public void SetAc(uint mhz)
        {
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencySetting)] = mhz;
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass1Setting)] = mhz;
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass2Setting)] = mhz;
        }

        public void Set(ProcessorFrequencyLimitPolicy policy)
        {
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencySetting)] = policy.AcMaximumMhz;
            values[(false, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencySetting)] = policy.DcMaximumMhz;
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass1Setting)] = policy.AcClass1MaximumMhz;
            values[(false, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass1Setting)] = policy.DcClass1MaximumMhz;
            values[(true, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass2Setting)] = policy.AcClass2MaximumMhz;
            values[(false, RevoHelper.Hardware.Windows.PowerPolicy.WindowsProcessorFrequencyLimitController.MaximumFrequencyClass2Setting)] = policy.DcClass2MaximumMhz;
        }

        public Guid GetActiveScheme() => Scheme;
        public uint ReadAcValue(Guid scheme, Guid subgroup, Guid setting) => values.GetValueOrDefault((true, setting));
        public uint ReadDcValue(Guid scheme, Guid subgroup, Guid setting) => values.GetValueOrDefault((false, setting));
        public void WriteAcValue(Guid scheme, Guid subgroup, Guid setting, uint value)
        {
            if (FailNextAcWrite)
            {
                FailNextAcWrite = false;
                throw new IOException("Injected failure restoring the dynamic cap.");
            }
            Writes++;
            values[(true, setting)] = value;
        }
        public void WriteDcValue(Guid scheme, Guid subgroup, Guid setting, uint value)
        {
            Writes++;
            values[(false, setting)] = value;
        }
        public void SetActiveScheme(Guid scheme) { }
    }

    private sealed class MemoryDynamicLeaseStore : IDynamicPowerLeaseStore
    {
        public DynamicPowerLease? Lease { get; set; }
        public Task<DynamicPowerLease?> LoadAsync(CancellationToken token) => Task.FromResult(Lease);
        public Task SaveAsync(DynamicPowerLease lease, CancellationToken token) { Lease = lease; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken token) { Lease = null; return Task.CompletedTask; }
    }

    private sealed class MemoryFrequencyLeaseStore : IProcessorFrequencyLimitLeaseStore
    {
        private ProcessorFrequencyLimitLease? lease;
        public ValueTask<ProcessorFrequencyLimitLease?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(lease);
        public ValueTask SaveAsync(ProcessorFrequencyLimitLease value, CancellationToken cancellationToken)
        {
            lease = value;
            return ValueTask.CompletedTask;
        }
        public ValueTask ClearAsync(CancellationToken cancellationToken)
        {
            lease = null;
            return ValueTask.CompletedTask;
        }
    }

    private static MainWindowViewModel CreateViewModel(
        IApplicationSettingsStore? store = null,
        IStartupRegistration? startup = null,
        ICpuPolicyController? cpuPolicyController = null,
        IProcessorBoostController? boostController = null,
        IPlatformModeController? platformModeController = null,
        IGpuOutputModeController? gpuOutputModeController = null,
        IProcessorFrequencyLimitController? frequencyLimitController = null,
        Func<TimeSpan, CancellationToken, Task>? verificationDelay = null,
        IConflictServiceManager? conflictServiceManager = null,
        IQuickControlsController? quickControlsController = null,
        IDisplayController? displayController = null,
        Func<bool>? officialConsoleRunningProbe = null,
        ICustomPerformanceController? customPerformanceController = null,
        ILightingProfileStore? lightingProfileStore = null,
        IOemFanController? fanController = null,
        Func<DateTimeOffset>? utcNow = null,
        ApplicationSettings? settings = null,
        ExperimentalControlsViewModel? experiments = null,
        Action<string, string>? diagnostic = null,
        ProcessorCoreClasses? processorCoreClasses = null,
        OfficialFrontendExit? officialFrontendExit = null,
        Func<long>? clickClock = null) =>
        new(
            CreateDashboard(),
            settings ?? new ApplicationSettings(),
            store ?? new RecordingSettingsStore(),
            startup ?? new RecordingStartupRegistration(),
            cpuPolicyController,
            boostController,
            platformModeController,
            gpuOutputModeController,
            frequencyLimitController,
            verificationDelay,
            conflictServiceManager,
            quickControlsController,
            displayController,
            officialConsoleRunningProbe,
            customPerformanceController: customPerformanceController,
            lightingProfileStore: lightingProfileStore,
            fanController: fanController,
            utcNow: utcNow,
            experiments: experiments,
            diagnostic: diagnostic,
            processorCoreClasses: processorCoreClasses,
            officialFrontendExit: officialFrontendExit,
            clickClock: clickClock);

    private sealed class FakeOfficialFrontends(params OfficialFrontendProcess[] initial) : IOfficialFrontendProcesses
    {
        private readonly List<OfficialFrontendProcess> running = [.. initial];
        private readonly List<OfficialFrontendProcess> closed = [];

        public IReadOnlyList<OfficialFrontendProcess> Closed
        {
            get { lock (running) return closed.ToArray(); }
        }

        public int Finds { get; private set; }
        public bool HasUnknown { get; set; }
        public bool RefuseClose { get; set; }
        public bool LegacyRunning { get; init; }
        public TaskCompletionSource CloseStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Holds a close until set, to see the row while it exits.</summary>
        public ManualResetEventSlim? CloseGate { get; init; }

        public void Start(OfficialFrontendProcess process)
        {
            lock (running) running.Add(process);
        }

        public OfficialFrontendSnapshot Find()
        {
            lock (running)
            {
                Finds++;
                return new([.. running], HasUnknown, LegacyRunning);
            }
        }

        public OfficialFrontendCloseOutcome Close(OfficialFrontendProcess process, Func<bool> mayClose)
        {
            CloseStarted.TrySetResult();
            if (CloseGate is { } gate && !gate.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Test did not release the close gate.");
            lock (running)
            {
                if (!mayClose()) return OfficialFrontendCloseOutcome.Skipped;
                if (RefuseClose) return OfficialFrontendCloseOutcome.Failed;
                if (!running.Remove(process)) return OfficialFrontendCloseOutcome.Gone;
                closed.Add(process);
                return OfficialFrontendCloseOutcome.Closed;
            }
        }
    }

    private static HomeDashboard CreateDashboard() =>
        HomeDashboardFactory.Create(
            new MachineIdentity(
                "MECHREVO",
                "YAOSHI Series",
                "YAOSHI Series-X6AR55xY",
                "Intel(R) Core(TM) Ultra 9 275HX",
                "N.1.18MRO24",
                24,
                24),
            ["Intel(R) Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]);

    private static FanCurveTable CreateFanTable()
    {
        var points = Enumerable.Range(0, 16)
            .Select(index => new FanCurvePoint(
                index,
                30 + index * 4,
                25 + index * 4,
                index == 15 ? 100 : index * 6))
            .ToArray();
        return new("Balanced", true, points, points);
    }

    private sealed class RecordingSettingsStore : IApplicationSettingsStore
    {
        public ApplicationSettings? LastSaved { get; private set; }

        public bool ThrowOnSave { get; init; }

        public ApplicationSettings Load() => new();

        public void Save(ApplicationSettings settings)
        {
            if (ThrowOnSave)
            {
                throw new IOException("Simulated settings failure");
            }

            LastSaved = settings;
        }
    }

    private sealed class RecordingLightingProfileStore : ILightingProfileStore
    {
        public LightingProfile? LoadedProfile { get; init; }
        public int LoadCalls { get; private set; }

        public LightingProfile? Load()
        {
            LoadCalls++;
            return LoadedProfile;
        }

        public void Save(LightingProfile profile) { }
        public LightingProfile Import(string path) => throw new NotSupportedException();
        public void Export(string path, LightingProfile profile) { }
    }

    private sealed class RecordingStartupRegistration : IStartupRegistration
    {
        public bool LastEnabled { get; private set; }

        public bool? ForcedReadState { get; init; }

        public List<bool> SetRequests { get; } = [];

        public bool IsEnabled() => ForcedReadState ?? LastEnabled;

        public void SetEnabled(bool enabled)
        {
            SetRequests.Add(enabled);
            LastEnabled = enabled;
        }
    }

    private sealed class RecordingConflictServiceManager : IConflictServiceManager
    {
        public IReadOnlyList<ConflictServiceStatus> DetectionResult { get; init; } = [];
        public Exception? OperationException { get; init; }
        public Exception? DetectionException { get; init; }
        public List<string> StoppedServices { get; } = [];
        public List<string> RestoredServices { get; } = [];

        public Task<IReadOnlyList<ConflictServiceStatus>> DetectAsync(CancellationToken cancellationToken)
        {
            if (DetectionException is not null) throw DetectionException;
            return Task.FromResult(DetectionResult);
        }

        public Task StopAsync(IReadOnlyList<string> serviceNames, CancellationToken cancellationToken)
        {
            if (OperationException is not null) throw OperationException;
            StoppedServices.AddRange(serviceNames);
            return Task.CompletedTask;
        }

        public Task RestoreAsync(IReadOnlyList<string> serviceNames, CancellationToken cancellationToken)
        {
            if (OperationException is not null) throw OperationException;
            RestoredServices.AddRange(serviceNames);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingCpuPolicyController(CpuPolicy current) : ICpuPolicyController
    {
        private int readsAfterApply;
        public CpuPolicy Current { get; private set; } = current;
        public CpuPolicy? LastApplied { get; private set; }
        public bool RejectApply { get; init; }
        public CpuPolicy? OverrideOnSecondReadAfterApply { get; init; }

        public void SetExternal(CpuPolicy policy) => Current = policy;

        public ValueTask<CpuPolicy?> ReadCpuPolicyAsync(CancellationToken cancellationToken)
        {
            if (LastApplied is not null && ++readsAfterApply == 2 && OverrideOnSecondReadAfterApply is not null)
            {
                Current = OverrideOnSecondReadAfterApply;
            }
            return ValueTask.FromResult<CpuPolicy?>(Current);
        }

        public ValueTask<ControlResult> ApplyCpuPolicyAsync(CpuPolicy policy, CancellationToken cancellationToken)
        {
            LastApplied = policy;
            if (RejectApply)
            {
                return ValueTask.FromResult(ControlResult.Rejected("simulated power failure"));
            }

            Current = policy;
            readsAfterApply = 0;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class RecordingBoostController(ProcessorBoostPolicy current) : IProcessorBoostController
    {
        private ProcessorBoostPolicy current = current;
        public List<ProcessorBoostPolicy> AppliedPolicies { get; } = [];
        public bool ThrowOnRead { get; init; }

        public ValueTask<ProcessorBoostPolicy> ReadAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnRead) throw new InvalidOperationException("Windows policy unavailable");
            return ValueTask.FromResult(current);
        }

        public ValueTask<ControlResult> ApplyAsync(ProcessorBoostPolicy policy, CancellationToken cancellationToken)
        {
            AppliedPolicies.Add(policy);
            current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    [Fact]
    public async Task ExplicitFrequencyDisable_PreparesResetOnlyForDirectOffAction()
    {
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3400));
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(75, 85, null));
        var boost = new RecordingBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(cpuPolicyController: cpu, boostController: boost,
            platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        // The switch is turned off as a click does it: it was on before.
        vm.IsProcessorFrequencyLimitEnabled = true;
        vm.IsProcessorFrequencyLimitEnabled = false;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.Equal(0, frequency.ExplicitDisablePreparations);
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None, userRequestedFrequencyDisable: true);
        Assert.Equal(1, frequency.ExplicitDisablePreparations);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), frequency.LastApplied);
        vm.IsProcessorFrequencyLimitEnabled = true;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None, userRequestedFrequencyDisable: true);
        Assert.Equal(1, frequency.ExplicitDisablePreparations);
    }

    [Fact]
    public async Task ExplicitFrequencyDisable_PreparationFailure_DoesNotChangeOtherControls()
    {
        var frequency = new RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy.Uniform(3400))
        {
            ExplicitDisableResult = ControlResult.Rejected("保存损坏记录副本失败")
        };
        var cpu = new RecordingCpuPolicyController(new CpuPolicy(75, 85, null));
        var boost = new RecordingBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled));
        var platform = new RecordingPlatformModeController(new(PlatformMode.Balanced));
        var vm = CreateViewModel(cpuPolicyController: cpu, boostController: boost,
            platformModeController: platform, frequencyLimitController: frequency,
            verificationDelay: (_, _) => Task.CompletedTask);
        await vm.InitializePlatformModeAsync(CancellationToken.None);
        vm.IsProcessorFrequencyLimitEnabled = false;
        await vm.ApplyPerformancePolicyAsync(CancellationToken.None, userRequestedFrequencyDisable: true);
        Assert.Equal(1, frequency.ExplicitDisablePreparations);
        Assert.Null(frequency.LastApplied);
        Assert.Null(cpu.LastApplied);
        Assert.Empty(boost.AppliedPolicies);
        Assert.Contains("保存损坏记录副本失败", vm.StatusMessage);
    }

    private sealed class RecordingFrequencyLimitController(ProcessorFrequencyLimitPolicy current)
        : IProcessorFrequencyLimitController
    {
        private ProcessorFrequencyLimitPolicy current = current;
        private int readsAfterApply;
        private bool overrideUsed;
        public ProcessorFrequencyLimitPolicy? LastApplied { get; private set; }
        public List<ProcessorFrequencyLimitPolicy> AppliedPolicies { get; } = [];
        public Func<ProcessorFrequencyLimitPolicy, Task>? BeforeApply { get; init; }
        public ProcessorFrequencyLimitPolicy? OverrideOnSecondReadAfterApply { get; init; }
        // Throws once on that read after the last apply, after any override above.
        public int? ThrowOnReadAfterApply { get; init; }
        private bool throwUsed;
        public int ExplicitDisablePreparations { get; private set; }
        public ControlResult ExplicitDisableResult { get; init; } = new(true, "ok");
        public ProcessorFrequencyLimitPolicy Current => current;
        // What Windows held before this app wrote, as the recovery record keeps it; null when it holds nothing.
        public ProcessorFrequencyLimitPolicy? Original { get; set; }
        public int Releases { get; private set; }

        public ValueTask<ControlResult> PrepareForExplicitDisableAsync(CancellationToken cancellationToken)
        {
            ExplicitDisablePreparations++;
            return ValueTask.FromResult(ExplicitDisableResult);
        }

        public ValueTask<ControlResult> ReleaseOwnedAsync(CancellationToken cancellationToken)
        {
            Releases++;
            if (Original is { } original)
            {
                current = original;
                Original = null;
            }
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }

        public ValueTask<ProcessorFrequencyLimitPolicy> ReadAsync(CancellationToken cancellationToken)
        {
            if (LastApplied is not null && ++readsAfterApply == 2 &&
                OverrideOnSecondReadAfterApply is not null && !overrideUsed)
            {
                current = OverrideOnSecondReadAfterApply;
                overrideUsed = true;
            }
            if (LastApplied is not null && readsAfterApply == ThrowOnReadAfterApply && !throwUsed)
            {
                throwUsed = true;
                throw new InvalidOperationException("simulated read failure");
            }
            return ValueTask.FromResult(current);
        }

        public async ValueTask<ControlResult> ApplyAsync(
            ProcessorFrequencyLimitPolicy policy,
            CancellationToken cancellationToken)
        {
            if (BeforeApply is not null) await BeforeApply(policy);
            LastApplied = policy;
            AppliedPolicies.Add(policy);
            Original ??= current;
            current = policy;
            readsAfterApply = 0;
            return new ControlResult(true, "ok");
        }
    }

    private sealed class Snapshot3ChargeController : IExperimentalChargeController
    {
        public ExperimentalChargeStatus Status { get; private set; } = new();
        public event EventHandler? StatusChanged;
        public int Enables;
        public int Recoveries;
        public int Stops;
        public int StopRequests;
        public bool RecoveryStillPending;
        public ChargeRecoveryResult? RecoveryOutcome;
        public ChargeWireStatus? RecoveryWire;
        public Exception? RecoveryError;
        public TaskCompletionSource? RecoveryHold;
        public TaskCompletionSource RecoveryEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Set(ExperimentalChargeStatus value) { Status = value; StatusChanged?.Invoke(this, EventArgs.Empty); }
        public Task EnableAsync(int limitPercent, CancellationToken cancellationToken = default)
        { Enables++; Set(new(Enabled: true, LimitPercent: limitPercent)); return Task.CompletedTask; }
        public Task StopAsync(string reason, CancellationToken cancellationToken = default)
        { Stops++; Set(new()); return Task.CompletedTask; }
        public void RequestStop(string reason) => StopRequests++;
        public async Task RecoverAsync(CancellationToken cancellationToken = default)
        {
            Recoveries++;
            RecoveryEntered.TrySetResult();
            if (RecoveryHold is not null) await RecoveryHold.Task.WaitAsync(cancellationToken);
            if (RecoveryError is not null) throw RecoveryError;
            if (RecoveryOutcome is not null)
            {
                RecoveryWire = ExperimentalChargeHelperHost.CreateRecoveryStatus(RecoveryOutcome, 80);
                Set(new(Enabled: RecoveryWire.Enabled, RecoveryPending: RecoveryWire.RecoveryPending,
                    LimitPercent: RecoveryWire.LimitPercent, Message: RecoveryWire.Message));
            }
            else Set(new(RecoveryPending: RecoveryStillPending));
        }
    }

    private sealed class RecordingPlatformModeController(PlatformModeSelection? current) : IPlatformModeController
    {
        private PlatformModeSelection? current = current;
        public PlatformModeSelection? Current => current;
        public PlatformModeSelection? LastApplied { get; private set; }
        public int ApplyCalls { get; private set; }
        public bool RejectApply { get; init; }
        public bool ThrowOnRead { get; init; }
        // Replaces the reads from then on, to hold or fail one.
        public Func<CancellationToken, Task<PlatformModeSelection?>>? ReadOverride { get; set; }
        // Runs after each mode set that succeeded, as firmware reloading a profile's values would.
        public Action? AfterApply { get; set; }

        public void SetExternal(PlatformModeSelection selection) => current = selection;

        public ValueTask<PlatformModeSelection?> ReadPlatformModeAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnRead) throw new InvalidOperationException("simulated read failure");
            if (ReadOverride is { } read) return new(read(cancellationToken));
            return ValueTask.FromResult<PlatformModeSelection?>(current);
        }

        public ValueTask<ControlResult> SetPlatformModeAsync(
            PlatformModeSelection selection,
            CancellationToken cancellationToken)
        {
            ApplyCalls++;
            LastApplied = selection;
            if (RejectApply) return ValueTask.FromResult(ControlResult.Rejected("simulated mode failure"));
            current = selection;
            AfterApply?.Invoke();
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class RecordingGpuOutputModeController(GpuOutputModeState current) : IGpuOutputModeController
    {
        private GpuOutputModeState current = current;
        public GpuOutputMode? LastApplied { get; private set; }

        public ValueTask<GpuOutputModeState?> ReadStateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<GpuOutputModeState?>(current);

        public ValueTask<ControlResult> SetModeAsync(GpuOutputMode mode, CancellationToken cancellationToken)
        {
            LastApplied = mode;
            current = current with { Mode = mode };
            return ValueTask.FromResult(new ControlResult(true, "已写入并回读验证；重启后生效。"));
        }
    }

    private static LightingZoneConfiguration LightingEdit(LightingZone zone, string hex, bool enabled = true)
    {
        var color = Convert.ToUInt32(hex, 16);
        return new(zone, enabled, LightingEffect.Static, new((byte)(color >> 16), (byte)(color >> 8), (byte)color),
            3, 2, LightingDirection.None, 120);
    }

    [Fact]
    public async Task LightingQueue_SlowZoneDoesNotHoldBackAnotherZone()
    {
        var logoRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new RecordingQuickControlsController
        {
            LightingApplyGate = target => target.Zone == LightingZone.Logo ? logoRelease.Task : Task.CompletedTask
        };
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.Logo]);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        vm.QueueLightingEdit(LightingEdit(LightingZone.Logo, "FF0000"));
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "00FF00"));

        Assert.Equal([LightingZone.Logo, LightingZone.Keyboard], controls.AppliedLightingZones);
        logoRelease.SetResult();
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task LightingQueue_WaitingEditsInOneZoneKeepOnlyTheNewest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new RecordingQuickControlsController { LightingApplyGate = _ => release.Task };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "FF0000"));
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "00FF00"));
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "0000FF"));
        release.SetResult();
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(["#FF0000", "#0000FF"], controls.AppliedLightingConfigurations.Select(target => target.Color.Hex));
    }

    [Fact]
    public async Task LightingQueue_ReplacingEditKeepsAWaitingPowerRequest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new RecordingQuickControlsController { LightingApplyGate = _ => release.Task };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "FF0000"));
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "FF0000", enabled: false), powerChange: true);
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "00FF00", enabled: false));
        release.SetResult();
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal([(LightingZone.Keyboard, false)], controls.LightingPowerRequests);
    }

    [Fact]
    public async Task LightingQueue_ControlsStayUsableDuringAWrite()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new RecordingQuickControlsController { LightingApplyGate = _ => release.Task };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "FF0000"));

        Assert.True(vm.CanToggleSelectedLightingZonePower);
        Assert.True(vm.CanApplyLightingSleepTimer);
        release.SetResult();
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task OpenLighting_ShowsEachZoneAsSoonAsItAnswers()
    {
        var logoRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new RecordingQuickControlsController
        {
            LightingReadGate = zone => zone == LightingZone.Logo ? logoRelease.Task : Task.CompletedTask
        };
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.Logo]);
        var vm = CreateViewModel(quickControlsController: controls);

        var opening = vm.OpenLightingAsync(CancellationToken.None);

        Assert.False(opening.IsCompleted);
        Assert.True(vm.IsKeyboardLightingZoneAvailable);
        Assert.False(vm.IsLogoLightingZoneAvailable);
        Assert.Equal(LightingZone.Keyboard, vm.SelectedLightingZone);
        logoRelease.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.IsLogoLightingZoneAvailable);
    }

    [Fact]
    public async Task LightingEditor_ShowsOnlyParametersTheEffectUses()
    {
        var controls = new RecordingQuickControlsController();
        controls.AvailableLightingZones.UnionWith([LightingZone.Keyboard, LightingZone.LiquidCooler]);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);

        vm.SelectedLightingEffect = LightingEffect.Static;
        Assert.True(vm.ShowLightingBrightness);
        Assert.False(vm.ShowLightingSpeed);
        vm.SelectedLightingEffect = LightingEffect.Breathing;
        Assert.True(vm.ShowLightingSpeed);

        vm.SelectLightingZone(LightingZone.LiquidCooler);
        Assert.False(vm.ShowLightingBrightness);
        Assert.False(vm.ShowLightingSpeed);
    }

    [Fact]
    public async Task LightingStatus_MarksAFailedWriteUntilTheNextOneSucceeds()
    {
        var controls = new RecordingQuickControlsController { LightingApplyResult = ControlResult.Rejected("回读未匹配") };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);
        Assert.False(vm.IsLightingStatusProblem);

        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "FF0000"));
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.IsLightingStatusProblem);
        Assert.Contains("回读未匹配", vm.LightingStatusText, StringComparison.Ordinal);

        controls.LightingApplyResult = null;
        vm.QueueLightingEdit(LightingEdit(LightingZone.Keyboard, "00FF00"));
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.IsLightingStatusProblem);
    }

    [Fact]
    public async Task LightingStatus_UnconfirmedParameterIsNotAProblemAndKeepsTheChosenValue()
    {
        var controls = new RecordingQuickControlsController
        {
            LightingApplyResult = new(true, "键盘背光灯效已确认；颜色未回读确认，请以实际灯光为准。") { UnconfirmedDetail = "颜色 expected #FF0000 read #000000" }
        };
        controls.AvailableLightingZones.Add(LightingZone.Keyboard);
        var vm = CreateViewModel(quickControlsController: controls);
        await vm.OpenLightingAsync(CancellationToken.None);
        vm.SetLightingColor("#FF0000");

        vm.QueueSelectedLightingEdit();
        await vm.WhenLightingWritesIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.IsLightingStatusProblem);

        vm.ApplyLightingZoneState(LightingZone.Keyboard, new(true, "PerKey",
            new(LightingZone.Keyboard, true, LightingEffect.Static, new(0, 0, 0), 3, 2, LightingDirection.None, 120),
            [LightingEffect.Static]));
        Assert.Equal("#FF0000", vm.LightingColorHex);
        Assert.Equal("Keyboard backlight effect confirmed. color not confirmed by readback; check the actual light.",
            UiTextCatalog.Translate(vm.LightingStatusText, "en-US"));
    }

    [Fact]
    public void LightingDirectionOptions_AreLabelledAndTranslated()
    {
        var vm = CreateViewModel();

        Assert.Equal(Enum.GetValues<LightingDirection>(), vm.LightingDirectionOptions.Select(option => option.Value));
        foreach (var label in vm.LightingDirectionOptions.Select(option => option.Label).Append("默认背光"))
        {
            Assert.DoesNotContain(label, Enum.GetNames<LightingDirection>());
            Assert.NotEqual(label, UiTextCatalog.Translate(label, "en-US"));
        }
    }

    private sealed class RecordingQuickControlsController : IQuickControlsController
    {
        public Exception? DisplayFeatureReadException { get; init; }
        public ControlResult? DisplayColorResult { get; init; }
        public ControlResult? DisplayColorEnabledResult { get; init; }
        public ControlResult? LocalDimmingResult { get; init; }
        public DisplayFeatureState? DisplayFeatures { get; init; } =
            new(true, DisplayColorMode.Default, false, true, true);
        public bool KeyboardLightingEnabled { get; private set; } = true;
        public HashSet<LightingZone> AvailableLightingZones { get; } = [];
        public List<LightingZone> AppliedLightingZones { get; } = [];
        public List<LightingZoneConfiguration> AppliedLightingConfigurations { get; } = [];
        public List<(LightingZone Zone, bool Enabled)> LightingPowerRequests { get; } = [];
        public Action<LightingZoneConfiguration>? OnApplyLighting { get; set; }
        public Exception? LightingApplyException { get; init; }
        public Func<LightingZone, LightingZoneState?>? LightingReadOverride { get; set; }
        public List<int> LightingTimerRequests { get; } = [];
        public SystemToggleControl? LastSystemToggle { get; private set; }
        public SystemToggleState SystemToggles { get; set; } = new(true, false, true, true, true);
        public bool KeepStaleSystemReadbackAfterWrite { get; init; }
        public bool RejectSystemToggle { get; set; }
        public int? LastBatteryChargeLimitPercent { get; private set; }
        public bool LiquidConnected { get; set; } = true;
        public bool RejectCoolerPreflight { get; set; }
        public int CoolerPreflights { get; private set; }
        public Func<bool?>? WindowsLink { get; set; }
        public Action? OnCoolerConnect { get; set; }
        public int LiquidLinkReads { get; private set; }
        public bool? LiquidCanControl { get; set; } = true;
        public bool EmptyLiquidDiscovery { get; init; }
        public int LiquidFanDuty { get; set; } = 60;
        public int LiquidPumpDuty { get; set; } = 90;
        public LiquidCoolingFanMode LiquidFanMode { get; private set; } = LiquidCoolingFanMode.Balanced;
        public List<LiquidCoolingFanMode> LiquidFanRequests { get; } = [];
        public bool RejectLiquidFan { get; init; }
        public bool LiquidPriming { get; set; }
        public int LiquidConnectCalls { get; private set; }
        public int LiquidScanCalls { get; private set; }
        public string? SelectedLiquidDeviceId { get; private set; } = "CoolingSystem LCT22002 (59:05)";
        private static readonly LiquidCoolingDevice[] LiquidDevices =
        [
            new("CoolingSystem LCT22002 (59:05)"),
            new("CoolingSystem LCT21001 (31:09)")
        ];

        public ShortcutState Shortcuts { get; set; } = new(true, true, true);

        public ValueTask<ShortcutState?> ReadShortcutsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<ShortcutState?>(Shortcuts);

        public int SystemToggleReads { get; private set; }

        // A read takes the state as it is when it goes out, however long its answer takes.
        public async ValueTask<SystemToggleState?> ReadSystemTogglesAsync(CancellationToken cancellationToken)
        {
            SystemToggleReads++;
            var state = SystemToggles;
            if (SystemToggleReadGate is { } gate) await gate();
            return state;
        }

        public Func<Task>? SystemToggleReadGate { get; set; }

        public PowerSettingsState? PowerSettings { get; init; } = new(true, true, false, true, true, 30, 80);

        public ValueTask<PowerSettingsState?> ReadPowerSettingsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(PowerSettings);

        public ValueTask<KeyboardLightingState?> ReadKeyboardLightingAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<KeyboardLightingState?>(new(KeyboardLightingEnabled, "SingleZone"));

        public async ValueTask<LightingZoneState?> ReadLightingZoneAsync(LightingZone zone, CancellationToken cancellationToken)
        {
            if (LightingReadGate is not null) await LightingReadGate(zone);
            return await ReadLightingZoneNowAsync(zone);
        }

        public Func<LightingZone, Task>? LightingReadGate { get; init; }
        public Func<LightingZoneConfiguration, Task>? LightingApplyGate { get; init; }
        public ControlResult? LightingApplyResult { get; set; }

        private ValueTask<LightingZoneState?> ReadLightingZoneNowAsync(LightingZone zone) =>
            ValueTask.FromResult<LightingZoneState?>(LightingReadOverride is not null ? LightingReadOverride(zone) : AvailableLightingZones.Contains(zone)
                ? new(true, "PerKey", new(zone, true, LightingEffect.Static, new(0, 180, 255), 3, 2,
                    LightingDirection.Left, 2), zone == LightingZone.Logo
                        ? [LightingEffect.Static, LightingEffect.Breathing, LightingEffect.Colorful]
                        : [LightingEffect.OemDefault, LightingEffect.Static, LightingEffect.Breathing, LightingEffect.Rainbow])
                : new(false, null, null, []));

        public ValueTask<BatteryProtectionState?> ReadBatteryProtectionAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<BatteryProtectionState?>(new(BatteryProtectionMode.Healthy, 82));

        public ValueTask<DisplayFeatureState?> ReadDisplayFeaturesAsync(CancellationToken cancellationToken) =>
            DisplayFeatureReadException is { } exception
                ? ValueTask.FromException<DisplayFeatureState?>(exception)
                : ValueTask.FromResult(DisplayFeatures);

        public bool LiquidReadFails { get; set; }
        // A GCU reply without the connection fields: it says nothing about the link.
        public bool PartialLiquidReply { get; set; }
        public ControlResult? DisconnectRejection { get; set; }
        public Exception? DisconnectException { get; set; }
        public Exception? RecoverException { get; set; }
        public Action? OnRecover { get; set; }
        public ValueTask<LiquidCoolingState?> ReadLiquidCoolingAsync(CancellationToken cancellationToken) =>
            LiquidReadFails ? ValueTask.FromException<LiquidCoolingState?>(new TimeoutException()) :
            PartialLiquidReply ? ValueTask.FromResult<LiquidCoolingState?>(new(false, null,
                LiquidFanMode, LiquidCoolingPumpMode.Maximum, LiquidFanDuty, LiquidPumpDuty,
                EmptyLiquidDiscovery ? [] : LiquidDevices, SelectedLiquidDeviceId,
                "CoolingSystem LCT22002 v2.0.0.4", LiquidCanControl, LiquidPriming, true) { HasConnectionReadback = false }) :
            ValueTask.FromResult<LiquidCoolingState?>(PlainLiquidReply());

        // A reply with the connection fields.
        private LiquidCoolingState PlainLiquidReply() => new(LiquidConnected, LiquidConnected ? "Connected" : "Disconnected",
            LiquidFanMode, LiquidCoolingPumpMode.Maximum, LiquidConnected ? LiquidFanDuty : 0,
            LiquidConnected ? LiquidPumpDuty : 0, EmptyLiquidDiscovery ? [] : LiquidDevices, SelectedLiquidDeviceId,
            "CoolingSystem LCT22002 v2.0.0.4", LiquidCanControl, LiquidPriming, true);

        public ValueTask<LiquidCoolingState?> ScanLiquidCoolingDevicesAsync(CancellationToken cancellationToken)
        {
            LiquidScanCalls++;
            return ReadLiquidCoolingAsync(cancellationToken);
        }

        public Func<Task>? ShortcutWriteGate { get; set; }
        public bool RejectShortcut { get; set; }

        public async ValueTask<ControlResult> SetShortcutAsync(ShortcutControl control, bool enabled, CancellationToken cancellationToken)
        {
            if (ShortcutWriteGate is { } gate) await gate();
            return RejectShortcut
                ? ControlResult.Rejected("按键写入后未得到目标状态回读")
                : new ControlResult(true, "按键状态已回读");
        }

        public List<bool> SystemToggleRequests { get; } = [];

        public async ValueTask<ControlResult> SetSystemToggleAsync(SystemToggleControl control, bool enabled, CancellationToken cancellationToken)
        {
            LastSystemToggle = control;
            SystemToggleWrites++;
            SystemToggleRequests.Add(enabled);
            if (SystemToggleWriteGate is { } gate) await gate();
            if (SystemToggleExceptionWhen?.Invoke(enabled) is { } exception) throw exception;
            if (RejectSystemToggle || RejectSystemToggleWhen?.Invoke(enabled) == true)
                return ControlResult.Rejected("系统开关写入后未得到目标状态回读");
            if (KeepStaleSystemReadbackAfterWrite)
                return new ControlResult(true, "系统开关状态已回读");
            SystemToggles = control switch
            {
                SystemToggleControl.Wifi => SystemToggles with { WifiEnabled = enabled },
                SystemToggleControl.Bluetooth => SystemToggles with { BluetoothEnabled = enabled },
                SystemToggleControl.Touchpad => SystemToggles with { TouchpadEnabled = enabled },
                SystemToggleControl.Webcam => SystemToggles with { WebcamEnabled = enabled },
                SystemToggleControl.CopilotKey => SystemToggles with { CopilotKeyEnabled = enabled },
                _ => SystemToggles
            };
            return new ControlResult(true, "系统开关状态已回读");
        }

        public Func<Task>? SystemToggleWriteGate { get; set; }
        public Func<bool, bool>? RejectSystemToggleWhen { get; init; }
        public Func<bool, Exception?>? SystemToggleExceptionWhen { get; init; }
        public int SystemToggleWrites { get; private set; }

        public ValueTask<ControlResult> SetPowerToggleAsync(PowerToggleControl control, bool enabled, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "电源开关状态已回读"));

        public ValueTask<ControlResult> SetDeepSleepAsync(bool enabled, int minutes, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "深度睡眠状态已回读"));

        public ValueTask<ControlResult> SetBatteryChargeLimitAsync(int percent, CancellationToken cancellationToken)
        {
            LastBatteryChargeLimitPercent = percent;
            return ValueTask.FromResult(new ControlResult(true, $"充电上限已设为 {percent}% 并回读确认"));
        }

        public ValueTask<ControlResult> SetKeyboardLightingAsync(bool enabled, CancellationToken cancellationToken)
        {
            KeyboardLightingEnabled = enabled;
            return ValueTask.FromResult(new ControlResult(true, "键盘背光已回读"));
        }

        public async ValueTask<ControlResult> ApplyLightingZoneAsync(
            LightingZoneConfiguration configuration,
            CancellationToken cancellationToken)
        {
            AppliedLightingZones.Add(configuration.Zone);
            AppliedLightingConfigurations.Add(configuration);
            if (LightingApplyGate is not null) await LightingApplyGate(configuration);
            if (LightingApplyException is not null) throw LightingApplyException;
            OnApplyLighting?.Invoke(configuration);
            return LightingApplyResult ?? new ControlResult(true, "灯效已应用并回读");
        }

        public ControlResult? LightingPowerResult { get; set; }

        public ValueTask<ControlResult> SetLightingZonePowerAsync(
            LightingZone zone,
            bool enabled,
            CancellationToken cancellationToken)
        {
            LightingPowerRequests.Add((zone, enabled));
            return ValueTask.FromResult(LightingPowerResult ?? new ControlResult(true, "分区电源已应用并回读"));
        }

        public ValueTask<ControlResult> SetLightingSleepTimerAsync(int seconds, CancellationToken cancellationToken)
        {
            LightingTimerRequests.Add(seconds);
            return ValueTask.FromResult(new ControlResult(true, "灯效休眠已应用"));
        }

        public ValueTask<ControlResult> SetBatteryProtectionAsync(BatteryProtectionMode mode, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "电池模式已回读"));

        public ValueTask<ControlResult> SetDisplayColorAsync(DisplayColorMode mode, CancellationToken cancellationToken) =>
            ValueTask.FromResult(DisplayColorResult ?? new ControlResult(true, "色彩已提交"));

        public ValueTask<ControlResult> SetDisplayColorEnabledAsync(bool enabled, DisplayColorMode mode, CancellationToken cancellationToken) =>
            ValueTask.FromResult(DisplayColorEnabledResult ?? new ControlResult(true, enabled ? "色彩管理已开启" : "色彩管理已关闭"));

        public ValueTask<ControlResult> SetLocalDimmingAsync(bool enabled, CancellationToken cancellationToken) =>
            ValueTask.FromResult(LocalDimmingResult ?? new ControlResult(true, enabled ? "局部调光已开启" : "局部调光已关闭"));

        public ValueTask<ControlResult> SetLiquidCoolingFanAsync(LiquidCoolingFanMode mode, CancellationToken cancellationToken)
        {
            LiquidFanRequests.Add(mode);
            if (!RejectLiquidFan) LiquidFanMode = mode;
            return ValueTask.FromResult(new ControlResult(!RejectLiquidFan, RejectLiquidFan ? "模拟写入未确认" : "水冷风扇已回读"));
        }

        public ValueTask<ControlResult> SetLiquidCoolingPumpAsync(LiquidCoolingPumpMode mode, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ControlResult(true, "水冷泵已回读"));

        public ValueTask<ControlResult> SelectLiquidCoolingDeviceAsync(string deviceId, CancellationToken cancellationToken)
        {
            SelectedLiquidDeviceId = deviceId;
            return ValueTask.FromResult(new ControlResult(true, "设备已选择"));
        }

        public ValueTask<ControlResult> ConnectLiquidCoolingAsync(CancellationToken cancellationToken)
        {
            LiquidConnectCalls++;
            OnCoolerConnect?.Invoke();
            LiquidConnected = true;
            return ValueTask.FromResult(new ControlResult(true, "设备已连接"));
        }

        public Task<bool?> ReadLiquidCoolingLinkAsync(string deviceId, CancellationToken cancellationToken)
        {
            LiquidLinkReads++;
            return Task.FromResult(WindowsLink is null ? (bool?)LiquidConnected : WindowsLink());
        }

        public async ValueTask<LiquidCoolingLinkResult> RecoverLiquidCoolingLinkAsync(string deviceId, bool manual, CancellationToken cancellationToken)
        {
            CoolerPreflights++;
            OnRecover?.Invoke();
            if (RejectCoolerPreflight) return new(false, "Unavailable", NoCommandIssued: true);
            if (RecoverException is { } failure) throw failure;
            var result = await ConnectLiquidCoolingAsync(cancellationToken);
            // Like the real layer, a success comes with the reply that confirmed it.
            return new(result.Succeeded, result.Reason) { ConfirmedState = result.Succeeded ? PlainLiquidReply() : null };
        }

        public ValueTask<ControlResult> DisconnectLiquidCoolingAsync(CancellationToken cancellationToken)
        {
            if (DisconnectException is { } failure) return ValueTask.FromException<ControlResult>(failure);
            if (DisconnectRejection is { } rejected) return ValueTask.FromResult(rejected);
            LiquidConnected = false;
            return ValueTask.FromResult(new ControlResult(true, "设备已断开"));
        }

        public ValueTask<ControlResult> StartLiquidCoolingPrimingAsync(CancellationToken cancellationToken)
        {
            LiquidPriming = true;
            return ValueTask.FromResult(new ControlResult(true, "注水模式已启动"));
        }

        public ValueTask<ControlResult> ResetLiquidCoolingDeviceAsync(CancellationToken cancellationToken)
        {
            LiquidConnected = false;
            SelectedLiquidDeviceId = null;
            return ValueTask.FromResult(new ControlResult(true, "设备记录已清除"));
        }
    }

    private sealed class RecordingCustomPerformanceController : ICustomPerformanceController
    {
        public GpuClockOffsets? LastOffsets { get; private set; }
        public (CustomPerformanceSetting, int)? LastSetting { get; private set; }
        public ControlResult? SingleSettingResultOverride { get; init; }
        public void ClearLastSetting() => LastSetting = null;
        public ValueTask<ControlResult> ApplySettingAsync(CustomPerformanceSetting setting, int value, CancellationToken token)
        {
            LastSetting = (setting, value);
            return ValueTask.FromResult(SingleSettingResultOverride ?? new ControlResult(true, "单项参数已回读确认"));
        }
        public ValueTask<GpuClockOffsetState?> ReadGpuClockOffsetsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<GpuClockOffsetState?>(new(true, true, new(100, 500), new(-300, 250, -1000, 1500), new(95, 150, 5, 25)));
        public ValueTask<ControlResult> ApplyGpuClockOffsetsAsync(GpuClockOffsets offsets, CancellationToken cancellationToken)
        {
            LastOffsets = offsets;
            return ValueTask.FromResult(new ControlResult(true, "GPU 偏移已回读确认"));
        }
        private CustomPerformanceState state = new(true, true, 95, 145, true, 150, true, 25, 100, 500);
        public CustomPerformanceState? LastApplied { get; private set; }
        public GpuPerformanceState? LastGpuApplied { get; private set; }
        public bool PreserveStaleReadbackAfterApply { get; init; }

        public ValueTask<CustomPerformanceState?> ReadAsync(int profileIndex, CancellationToken cancellationToken) =>
            ValueTask.FromResult<CustomPerformanceState?>(state);

        public ValueTask<ControlResult> ApplyAsync(
            int profileIndex, CustomPerformanceState target, CancellationToken cancellationToken)
        {
            LastApplied = target;
            if (!PreserveStaleReadbackAfterApply)
                state = target;
            return ValueTask.FromResult(new ControlResult(true, "自定义参数已回读确认"));
        }

        public ValueTask<GpuPerformanceState?> ReadGpuAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<GpuPerformanceState?>(new(
                state.OverclockingEnabled,
                state.GpuConfigurableTgpWatts,
                state.GpuDynamicBoostEnabled,
                state.GpuDynamicBoostWatts,
                state.GpuCoreClockOffsetMhz,
                state.GpuMemoryClockOffsetMhz));

        public ValueTask<ControlResult> ApplyGpuAsync(
            GpuPerformanceState target, CancellationToken cancellationToken)
        {
            LastGpuApplied = target;
            return ValueTask.FromResult(new ControlResult(true, "GPU 参数已回读确认"));
        }
    }

    private sealed class RecordingDisplayController(DisplaySnapshot snapshot) : IDisplayController
    {
        private DisplaySnapshot current = snapshot;
        public int? LastAppliedRefreshRateHz { get; private set; }
        public List<int> AppliedRefreshRatesHz { get; } = [];
        public int TemporaryCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public Func<Task>? BeforeRead { get; set; }

        public async ValueTask<DisplaySnapshot> ReadAsync(CancellationToken cancellationToken)
        {
            if (BeforeRead is { } read) await read();
            return current;
        }

        public ValueTask<ControlResult> SetTemporaryRefreshRateAsync(int rate, CancellationToken cancellationToken)
        {
            TemporaryCalls++;
            return SetRefreshRateAsync(rate, cancellationToken);
        }

        public ValueTask<ControlResult> RestoreTemporaryRefreshRateAsync(CancellationToken cancellationToken)
        {
            RestoreCalls++;
            return ValueTask.FromResult(new ControlResult(true, "Restored"));
        }

        public ValueTask<ControlResult> SetRefreshRateAsync(int refreshRateHz, CancellationToken cancellationToken)
        {
            LastAppliedRefreshRateHz = refreshRateHz;
            AppliedRefreshRatesHz.Add(refreshRateHz);
            current = current with { CurrentRefreshRateHz = refreshRateHz };
            return ValueTask.FromResult(new ControlResult(true, $"已切换到 {refreshRateHz} Hz"));
        }
    }

    private sealed class RecordingFanController(
        FanCurveTable table,
        FanResponseSettings response) : IOemFanController
    {
        public FanCurveTable CurrentTable { get; private set; } = table;
        public FanResponseSettings CurrentResponse { get; private set; } = response;
        public FanCurveTable? LastAppliedTable { get; private set; }
        public FanResponseSettings? LastAppliedResponse { get; private set; }
        public FanCurveTable? RestoredTable { get; init; }
        public int RestoreCallCount { get; private set; }

        public ValueTask<FanCurveTable?> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<FanCurveTable?>(CurrentTable);

        public ValueTask<FanResponseSettings?> ReadResponseAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<FanResponseSettings?>(CurrentResponse);

        public ValueTask<ControlResult> ApplyAsync(
            FanCurveTable target,
            FanResponseSettings targetResponse,
            CancellationToken cancellationToken)
        {
            LastAppliedTable = target;
            LastAppliedResponse = targetResponse;
            CurrentTable = target with { IndependentCpuGpuControl = targetResponse.IndependentCpuGpuControl };
            CurrentResponse = targetResponse;
            return ValueTask.FromResult(new ControlResult(true, "风扇设置已写入并回读确认。"));
        }

        public ValueTask<FanRestoreResult> RestoreAsync(string profileName, CancellationToken cancellationToken)
        {
            RestoreCallCount++;
            CurrentTable = RestoredTable ?? CurrentTable;
            return ValueTask.FromResult(new FanRestoreResult(
                new ControlResult(true, "已恢复原厂默认曲线并回读确认。"), CurrentTable));
        }
    }
}
