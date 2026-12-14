using RevoHelper.Core.Control;

namespace RevoHelper.Core.Tests.Control;

public sealed class PerformanceScheduleControllerTests
{
    [Fact]
    public async Task ApplyAsync_ModeRestoredByHardwareLayer_SkipsOnlyTheRepeatedModeCommand()
    {
        var (calls, platform, boost, cpu, frequency, target) = FailedSwitchFixture(restoredTo: new(new(PlatformMode.Balanced), true));
        var originalBoost = await boost.ReadAsync(CancellationToken.None);
        // Firmware can change these on its own during the failed attempt.
        platform.AfterSet = () =>
        {
            boost.SetOemCurrent(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive));
            cpu.SetOemCurrent(new(120, 150, null));
            frequency.SetOemCurrent(ProcessorFrequencyLimitPolicy.Uniform(3400));
        };

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("已恢复", result.Reason, StringComparison.Ordinal);
        Assert.Equal(["set-platform", "set-cpu", "set-boost", "set-frequency"], calls.Where(call => call.StartsWith("set-", StringComparison.Ordinal)));
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.Current);
        Assert.Equal(originalBoost, await boost.ReadAsync(CancellationToken.None));
        Assert.Equal(new CpuPolicy(45, 65, null), await cpu.ReadCpuPolicyAsync(CancellationToken.None));
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), await frequency.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ApplyAsync_HardwareLayerRestoredADifferentMode_RestoresTheScheduleBaseline()
    {
        // Fn key or the official console changed the mode between the two baseline reads.
        var (calls, platform, boost, cpu, frequency, target) = FailedSwitchFixture(restoredTo: new(new(PlatformMode.Custom, 2), true));

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(2, calls.Count(call => call == "set-platform"));
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.Current);
    }

    [Fact]
    public async Task ApplyAsync_SameModeButDifferentSubStrategy_RestoresTheScheduleBaseline()
    {
        // Quiet was on at the schedule's read and off at the hardware layer's read. Both map
        // to TurboQuiet, so comparing the mode alone would report a restore that did not happen.
        var (calls, platform, boost, cpu, frequency, target) = FailedSwitchFixture(
            restoredTo: new(new(PlatformMode.TurboQuiet), false), original: new(PlatformMode.TurboQuiet));

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(2, calls.Count(call => call == "set-platform"));
        Assert.Equal(new PlatformModeSelection(PlatformMode.TurboQuiet), platform.Current);
    }

    [Fact]
    public async Task ApplyAsync_HardwareLayerCouldNotRestore_StillRollsTheModeBack()
    {
        var (calls, platform, boost, cpu, frequency, target) = FailedSwitchFixture(restoredTo: null);

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(2, calls.Count(call => call == "set-platform"));
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), platform.Current);
    }

    private static (List<string> Calls, FakePlatformController Platform, FakeBoostController Boost,
        FakeCpuController Cpu, FakeFrequencyController Frequency, PerformanceSchedule Target)
        FailedSwitchFixture(PlatformRestorePoint? restoredTo, PlatformModeSelection? original = null)
    {
        var calls = new List<string>();
        return (calls,
            new FakePlatformController(original ?? new(PlatformMode.Balanced), calls) { RejectFirstSet = true, RestoredAfterRejection = restoredTo },
            new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls),
            new FakeCpuController(new(45, 65, null), calls),
            new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls),
            new PerformanceSchedule(new(PlatformMode.Office), new(60, 90, null),
                new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(3400)));
    }

    [Fact]
    public async Task ApplyAsync_RejectedStrategyRetainsConfirmedBasicModeWithoutApplyingOtherPoliciesOrRollback()
    {
        var calls = new List<string>();
        var actual = new PlatformModeSelection(PlatformMode.TurboQuiet);
        var platform = new FakePlatformController(new(PlatformMode.Balanced), calls)
        {
            RejectedButConfirmedPlatform = actual
        };
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(new(45, 65, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var target = new PerformanceSchedule(new(PlatformMode.TurboHigh), new(60, 90, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(actual, result.ConfirmedPlatform);
        Assert.Null(result.Readback);
        Assert.Equal(actual, platform.Current);
        Assert.Equal(["read-platform", "read-boost", "read-cpu", "read-frequency", "set-platform"], calls);
    }

    [Fact]
    public async Task ApplyAsync_FrequencyBaselineUnreadableWhileStartupRecoveryRuns_WritesNothing()
    {
        // The start-up frequency recovery overran its wait, so the gate refuses the baseline
        // read; every baseline is read before the first write, so nothing is written.
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Balanced), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(new(45, 65, null), calls);
        var frequency = new FrequencyWriteGate(
            new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3000), calls),
            new TaskCompletionSource().Task,
            TimeSpan.FromMilliseconds(50));
        var target = new PerformanceSchedule(new(PlatformMode.TurboHigh), new(60, 90, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(3100));

        await Assert.ThrowsAsync<TimeoutException>(() => new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, false, CancellationToken.None).AsTask());

        Assert.Equal(["read-platform", "read-boost", "read-cpu"], calls);
    }

    [Fact]
    public async Task ApplyAsync_BasicTurboConfirmedHighClearsPreviousFrequencyCapWithoutReapplyingStrategy()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.TurboHigh), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(null, calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls);
        var target = new PerformanceSchedule(platform.Current, null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency)
            .ApplyAsync(target, true, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(target, result.Readback);
        Assert.DoesNotContain("set-platform", calls);
        Assert.Single(calls, call => call == "set-frequency");
    }

    [Fact]
    public async Task Diagnostics_IdentifyZeroFrequencyRejectionAndSubsequentRollback()
    {
        var calls = new List<string>();
        var entries = new List<(string Area, string Message)>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(null, calls);
        var zero = ProcessorFrequencyLimitPolicy.Uniform(0);
        var frequency = new FakeFrequencyController(zero, calls) { RejectNextTarget = zero };
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency,
            (area, message) => entries.Add((area, message)));
        var target = new PerformanceSchedule(new(PlatformMode.Balanced), null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), zero);

        var result = await controller.ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), platform.Current);
        Assert.All(entries, entry => Assert.Equal("performance-schedule", entry.Area));
        Assert.Contains(entries, entry => entry.Message.Contains("stage=frequency-apply result=rejected", StringComparison.Ordinal)
            && entry.Message.Contains("simulated frequency failure", StringComparison.Ordinal)
            && entry.Message.Contains("AC=0", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Message.Contains("stage=rollback result=rejected", StringComparison.Ordinal)
            && entry.Message.Contains("simulated frequency failure", StringComparison.Ordinal));
        Assert.Equal(2, calls.Count(call => call == "set-platform"));
        Assert.Equal(2, calls.Count(call => call == "set-frequency"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Diagnostics_ThrowingSinkDoesNotChangeScheduleCommandsOrResult(bool rejectFrequency)
    {
        async Task<(PerformanceScheduleResult Result, string[] Calls, PlatformModeSelection Mode)> Run(
            Action<string, string>? sink)
        {
            var calls = new List<string>();
            var platform = new FakePlatformController(new(PlatformMode.Office), calls);
            var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
            var cpu = new FakeCpuController(null, calls);
            var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(2600), calls)
            { RejectNextTarget = rejectFrequency ? ProcessorFrequencyLimitPolicy.Uniform(0) : null };
            var controller = new PerformanceScheduleController(platform, cpu, boost, frequency, sink);
            var result = await controller.ApplyAsync(new(new(PlatformMode.Balanced), null,
                new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(0)),
                false, CancellationToken.None);
            return (result, [.. calls], platform.Current);
        }

        var baseline = await Run(null);
        var observed = await Run((_, _) => throw new InvalidOperationException("simulated diagnostic sink failure"));

        Assert.Equal(baseline.Result, observed.Result);
        Assert.Equal(baseline.Calls, observed.Calls);
        Assert.Equal(baseline.Mode, observed.Mode);
    }

    [Fact]
    public async Task ApplyAsync_AppliesPlatformThenBoostThenPowerAndVerifiesAllReadbacks()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(new(35, 55, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            new(45, 65, null),
            new(ProcessorBoostMode.EfficientAggressive, ProcessorBoostMode.EfficientAggressive),
            ProcessorFrequencyLimitPolicy.Uniform(3100));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: false, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(["read-platform", "read-boost", "read-cpu", "read-frequency", "set-platform", "read-cpu", "set-boost", "set-cpu", "set-frequency", "read-platform", "read-boost", "read-cpu", "read-frequency"], calls);
        Assert.Equal(target.Platform, result.Readback?.Platform);
        Assert.Equal(target.Boost, result.Readback?.Boost);
        Assert.Equal(target.Cpu, result.Readback?.Cpu);
        Assert.Equal(target.Frequency, result.Readback?.Frequency);
    }

    // The caller withdraws while the baselines are read, e.g. a newer click or a power change: nothing is written.
    [Fact]
    public async Task ApplyAsync_WithdrawnAfterTheBaselineReads_WritesNothing()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(new(35, 55, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            new(45, 65, null),
            new(ProcessorBoostMode.EfficientAggressive, ProcessorBoostMode.EfficientAggressive),
            ProcessorFrequencyLimitPolicy.Uniform(3100));
        List<string>? callsWhenAsked = null;
        PlatformModeSelection? modeWhenAsked = null;

        var result = await new PerformanceScheduleController(platform, cpu, boost, frequency).ApplyAsync(
            target, platformAlreadySelected: false, CancellationToken.None,
            admitFirstWrite: baseline =>
            {
                callsWhenAsked = [.. calls];
                modeWhenAsked = baseline;
                return false;
            });

        Assert.False(result.Succeeded);
        Assert.Equal(["read-platform", "read-boost", "read-cpu", "read-frequency"], callsWhenAsked);
        // The caller is shown the mode the baseline read found, to compare with the one it expects.
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), modeWhenAsked);
        Assert.Equal(callsWhenAsked, calls);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), platform.Current);
    }

    [Fact]
    public async Task ApplyAsync_WhenPlatformWasSelectedExternally_DoesNotEchoPlatformWrite()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Balanced), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), calls);
        var cpu = new FakeCpuController(new(45, 65, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            new(45, 65, null),
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled),
            ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: true, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.DoesNotContain("set-platform", calls);
        Assert.Contains("set-boost", calls);
    }

    [Fact]
    public async Task ApplyAsync_WhenEditingSelectedCustomProfile_ReassertsPlatformBeforePowerWrite()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Custom, 2), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), calls);
        var cpu = new FakeCpuController(new(75, 85, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Custom, 2),
            new(35, 36, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: true, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.True(
            calls.IndexOf("set-platform") >= 0 && calls.IndexOf("set-platform") < calls.IndexOf("set-cpu"),
            $"Custom profile was not selected before the PL write: {string.Join(", ", calls)}");
    }

    [Fact]
    public async Task ApplyAsync_WhenUiSelectionIsStale_SelectsLiveTargetBeforePowerWrite()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Balanced), calls);
        var boost = new FakeBoostController(
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            calls);
        var cpu = new FakeCpuController(new(45, 65, null), calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Office),
            new(30, 40, null),
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled),
            ProcessorFrequencyLimitPolicy.Uniform(3000));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: true, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(target.Platform, platform.Current);
        Assert.True(
            calls.IndexOf("set-platform") >= 0 && calls.IndexOf("set-platform") < calls.IndexOf("set-cpu"),
            $"Live target was not selected before the PL write: {string.Join(", ", calls)}");
    }

    [Fact]
    public async Task ApplyAsync_WhenPowerFails_RestoresPlatformBoostAndPowerBaseline()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var originalBoost = new ProcessorBoostPolicy(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled);
        var boost = new FakeBoostController(originalBoost, calls);
        var originalCpu = new CpuPolicy(35, 55, null);
        var cpu = new FakeCpuController(originalCpu, calls) { RejectNextTarget = new(45, 65, null) };
        var originalFrequency = ProcessorFrequencyLimitPolicy.Uniform(2600);
        var frequency = new FakeFrequencyController(originalFrequency, calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            new(45, 65, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            ProcessorFrequencyLimitPolicy.Uniform(4100));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), await platform.ReadPlatformModeAsync(CancellationToken.None));
        Assert.Equal(originalBoost, await boost.ReadAsync(CancellationToken.None));
        Assert.Equal(originalCpu, await cpu.ReadCpuPolicyAsync(CancellationToken.None));
        Assert.Equal(originalFrequency, await frequency.ReadAsync(CancellationToken.None));
        Assert.Contains("已恢复", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyAsync_TargetWithoutACap_GivesBackOnlyWhatThisAppHolds_Last()
    {
        var (calls, platform, boost, cpu) = ReleaseOnlyControllers();
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls)
        {
            Original = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);

        var result = await controller.ApplyAsync(ReleaseOnlyTarget(), platformAlreadySelected: false, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Null(result.FrequencyReleaseFailure);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(0), result.Readback?.Frequency);
        Assert.DoesNotContain("set-frequency", calls);
        // After everything else was written and read back.
        Assert.True(calls.IndexOf("release-frequency") > calls.LastIndexOf("set-cpu"), string.Join(", ", calls));
    }

    [Fact]
    public async Task ApplyAsync_TargetWithoutACap_FailingBeforeTheRelease_LeavesTheFrequencyAlone()
    {
        var (calls, platform, boost, _) = ReleaseOnlyControllers();
        var cpu = new FakeCpuController(new(35, 55, null), calls) { RejectNextTarget = new(45, 65, null) };
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls)
        {
            Original = ProcessorFrequencyLimitPolicy.Uniform(0)
        };
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);

        var result = await controller.ApplyAsync(ReleaseOnlyTarget(), platformAlreadySelected: false, CancellationToken.None);

        // Rolled back, but the frequency is neither released nor written back: it was never touched.
        Assert.False(result.Succeeded);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Office), await platform.ReadPlatformModeAsync(CancellationToken.None));
        Assert.DoesNotContain("set-frequency", calls);
        Assert.DoesNotContain("release-frequency", calls);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), await frequency.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ApplyAsync_TargetWithoutACap_WhoseReleaseFails_KeepsWhatWasAppliedAndSaysSo()
    {
        var (calls, platform, boost, cpu) = ReleaseOnlyControllers();
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls)
        {
            Original = ProcessorFrequencyLimitPolicy.Uniform(0),
            ReleaseResult = ControlResult.Rejected("simulated release failure")
        };
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);

        var result = await controller.ApplyAsync(ReleaseOnlyTarget(), platformAlreadySelected: false, CancellationToken.None);

        // Nothing is rolled back for it: the caller's frequency check tries the release again.
        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal("simulated release failure", result.FrequencyReleaseFailure);
        Assert.Equal(ProcessorFrequencyLimitPolicy.Uniform(3400), result.Readback?.Frequency);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), result.ConfirmedPlatform);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Balanced), await platform.ReadPlatformModeAsync(CancellationToken.None));
        Assert.Equal(new CpuPolicy(45, 65, null), await cpu.ReadCpuPolicyAsync(CancellationToken.None));
        Assert.DoesNotContain("set-frequency", calls);
    }

    private static (List<string> Calls, FakePlatformController Platform, FakeBoostController Boost, FakeCpuController Cpu)
        ReleaseOnlyControllers()
    {
        var calls = new List<string>();
        return (calls,
            new FakePlatformController(new(PlatformMode.Office), calls),
            new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls),
            new FakeCpuController(new(35, 55, null), calls));
    }

    // Balanced without a cap of its own.
    private static PerformanceSchedule ReleaseOnlyTarget() => new(
        new(PlatformMode.Balanced),
        new(45, 65, null),
        new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
        null);

    [Fact]
    public async Task ApplyAsync_WithoutModelPowerOverride_KeepsOemPowerLoadedByPlatformMode()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var cpu = new FakeCpuController(new(35, 55, null), calls);
        platform.AfterSet = () => cpu.SetOemCurrent(new(62, 78, null));
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: false, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(new CpuPolicy(62, 78, null), result.Readback?.Cpu);
        Assert.Equal(0, cpu.ApplyCount);
    }

    [Fact]
    public async Task ApplyAsync_WithoutPowerBackend_AppliesBoostAndFrequencyWhenCpuTargetIsNull()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Office), calls);
        var boost = new FakeBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled),
            calls);
        var cpu = new FakeCpuController(null, calls);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls);
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Balanced),
            null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            ProcessorFrequencyLimitPolicy.Uniform(4100));

        var result = await controller.ApplyAsync(target, platformAlreadySelected: false, CancellationToken.None);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(target.Platform, result.Readback?.Platform);
        Assert.Null(result.Readback?.Cpu);
        Assert.Equal(target.Boost, result.Readback?.Boost);
        Assert.Equal(target.Frequency, result.Readback?.Frequency);
        Assert.Equal(0, cpu.ApplyCount);
    }

    [Fact]
    public async Task ApplyAsync_WhenLaterStepFails_RestoresTargetProfilePowerBeforeOriginalProfile()
    {
        var calls = new List<string>();
        var platform = new FakePlatformController(new(PlatformMode.Custom, 1), calls);
        var originalCpu = new CpuPolicy(35, 55, null);
        var targetBaselineCpu = new CpuPolicy(45, 65, null);
        var targetCpu = new CpuPolicy(75, 85, null);
        var cpu = new ProfileIndexedFakeCpuController(
            () => platform.Current,
            new Dictionary<int, CpuPolicy>
            {
                [1] = originalCpu,
                [2] = targetBaselineCpu
            },
            calls);
        var boost = new FakeBoostController(
            new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled),
            calls);
        var targetFrequency = ProcessorFrequencyLimitPolicy.Uniform(4100);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls)
        {
            RejectNextTarget = targetFrequency
        };
        var controller = new PerformanceScheduleController(platform, cpu, boost, frequency);
        var target = new PerformanceSchedule(
            new(PlatformMode.Custom, 2),
            targetCpu,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive),
            targetFrequency);

        var result = await controller.ApplyAsync(target, platformAlreadySelected: false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(new PlatformModeSelection(PlatformMode.Custom, 1), platform.Current);
        Assert.Equal(originalCpu, cpu.Values[1]);
        Assert.Equal(targetBaselineCpu, cpu.Values[2]);
        var targetRestore = calls.LastIndexOf("set-cpu:2");
        var originalRestore = calls.LastIndexOf("set-platform");
        Assert.True(
            targetRestore >= 0 && targetRestore < originalRestore,
            $"Target profile was not restored before returning to the original profile: {string.Join(", ", calls)}");
    }

    [Fact]
    public async Task RetainOnFailure_KeepsSelectedModeAndDoesNotWritePreviousProfileValuesBack()
    {
        var calls = new List<string>();
        var turbo = new PlatformModeSelection(PlatformMode.TurboQuiet);
        var platform = new FakePlatformController(turbo, calls);
        var officeBoost = new ProcessorBoostPolicy(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled);
        var boost = new FakeBoostController(officeBoost, calls) { RejectNextTarget = new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive) };
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls);
        var target = new PerformanceSchedule(turbo, null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await new PerformanceScheduleController(platform, new FakeCpuController(null, calls), boost, frequency)
            .ApplyAsync(target, true, CancellationToken.None, retainSelectedPlatformOnFailure: true);

        Assert.False(result.Succeeded);
        Assert.Equal(turbo, result.ConfirmedPlatform);
        Assert.Contains("已保留", result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("已恢复", result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("set-platform", calls);
        Assert.DoesNotContain("set-frequency", calls);
        Assert.Single(calls, call => call == "set-boost");
    }

    [Fact]
    public async Task RetainOnFailure_RestoresOnlyCpuValuesItWrote()
    {
        var calls = new List<string>();
        var turbo = new PlatformModeSelection(PlatformMode.TurboQuiet);
        var originalCpu = new CpuPolicy(35, 55, null);
        var cpu = new FakeCpuController(originalCpu, calls);
        var targetFrequency = ProcessorFrequencyLimitPolicy.Uniform(0);
        var frequency = new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls) { RejectNextTarget = targetFrequency };
        var target = new PerformanceSchedule(turbo, new(45, 65, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), targetFrequency);

        var result = await new PerformanceScheduleController(
                new FakePlatformController(turbo, calls), cpu,
                new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls), frequency)
            .ApplyAsync(target, true, CancellationToken.None, retainSelectedPlatformOnFailure: true);

        Assert.False(result.Succeeded);
        Assert.Equal(turbo, result.ConfirmedPlatform);
        Assert.Equal(originalCpu, await cpu.ReadCpuPolicyAsync(CancellationToken.None));
        Assert.Single(calls, call => call == "set-frequency");
    }

    [Fact]
    public async Task RetainOnFailure_WhenLiveModeAlreadyChanged_ReportsItWithoutWriting()
    {
        var calls = new List<string>();
        var actual = new PlatformModeSelection(PlatformMode.TurboHigh);
        var target = new PerformanceSchedule(new(PlatformMode.TurboQuiet), null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(0));

        var result = await new PerformanceScheduleController(
                new FakePlatformController(actual, calls), new FakeCpuController(null, calls),
                new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls),
                new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(3400), calls))
            .ApplyAsync(target, true, CancellationToken.None, retainSelectedPlatformOnFailure: true);

        Assert.False(result.Succeeded);
        Assert.Equal(actual, result.ConfirmedPlatform);
        Assert.DoesNotContain(calls, call => call.StartsWith("set-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollback_RestoresModeThroughCapturedPointAndReportsStrategyItCouldNotRestore(bool strategyStayedOn)
    {
        var calls = new List<string>();
        var original = new PlatformModeSelection(PlatformMode.TurboQuiet);
        var platform = new RestorePointPlatformController(original, calls)
        {
            ConfirmedAfterRestore = strategyStayedOn ? new(PlatformMode.TurboHigh) : original
        };
        var zero = ProcessorFrequencyLimitPolicy.Uniform(0);
        var frequency = new FakeFrequencyController(zero, calls) { RejectNextTarget = ProcessorFrequencyLimitPolicy.Uniform(4100) };
        var target = new PerformanceSchedule(new(PlatformMode.Balanced), null,
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(4100));

        var result = await new PerformanceScheduleController(platform, new FakeCpuController(null, calls),
                new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls), frequency)
            .ApplyAsync(target, false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(new PlatformRestorePoint(original, false), platform.Restored);
        Assert.Equal(strategyStayedOn, result.Reason.Contains("子策略未回到原状态", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyAsync_CompletesThePlFromTheTargetsReadAfterSelectingIt()
    {
        // Custom 5 is in effect at 60/79 and only PL1 is set. Selecting it again before the write brings PL2 to 115:
        // the write keeps 115, not the 79 read before.
        var calls = new List<string>();
        var custom = new PlatformModeSelection(PlatformMode.Custom, 5);
        var cpu = new FakeCpuController(new(60, 79, null), calls);
        var platform = new FakePlatformController(custom, calls) { AfterSet = () => cpu.SetOemCurrent(new(60, 115, null)) };
        var target = new PerformanceSchedule(custom, new(55, 65, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), null);
        CpuPolicy? seen = null;

        var result = await new PerformanceScheduleController(platform, cpu,
                new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls),
                new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls))
            .ApplyAsync(target, true, CancellationToken.None,
                completeCpu: live => new CpuPolicy(55, (seen = live).Pl2Watts, null));

        Assert.True(result.Succeeded);
        Assert.Equal(new CpuPolicy(60, 115, null), seen);
        Assert.Equal(1, cpu.ApplyCount);
        Assert.Equal(new CpuPolicy(55, 115, null), await cpu.ReadCpuPolicyAsync(CancellationToken.None));
        Assert.Equal(new CpuPolicy(55, 115, null), result.Readback!.Cpu);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_WhenThePlCannotBeCompleted_LeavesItOutOfTheWriteAndTheRollback(bool unreadable)
    {
        // No pair comes of the read made after selecting the target, then the frequency fails: the rest is put back,
        // and PL is neither written nor put back.
        var calls = new List<string>();
        var custom = new PlatformModeSelection(PlatformMode.Custom, 5);
        var cpu = new FakeCpuController(unreadable ? null : new(60, 50, null), calls);
        var boost = new FakeBoostController(new(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled), calls);
        var target = new PerformanceSchedule(custom, new(55, 65, null),
            new(ProcessorBoostMode.Aggressive, ProcessorBoostMode.Aggressive), ProcessorFrequencyLimitPolicy.Uniform(3400));
        var asked = false;

        var result = await new PerformanceScheduleController(new FakePlatformController(custom, calls), cpu, boost,
                new FakeFrequencyController(ProcessorFrequencyLimitPolicy.Uniform(0), calls)
                {
                    RejectNextTarget = ProcessorFrequencyLimitPolicy.Uniform(3400)
                })
            .ApplyAsync(target, true, CancellationToken.None, completeCpu: _ =>
            {
                asked = true;
                return null;
            });

        Assert.False(result.Succeeded);
        Assert.Contains("已恢复", result.Reason, StringComparison.Ordinal);
        Assert.Equal(!unreadable, asked);
        Assert.Equal(0, cpu.ApplyCount);
        Assert.Equal(new ProcessorBoostPolicy(ProcessorBoostMode.EfficientEnabled, ProcessorBoostMode.EfficientEnabled),
            await boost.ReadAsync(CancellationToken.None));
    }

    private sealed class RestorePointPlatformController(PlatformModeSelection current, List<string> calls) : IPlatformModeController
    {
        public PlatformModeSelection? ConfirmedAfterRestore { get; init; }
        public PlatformRestorePoint? Restored { get; private set; }

        public ValueTask<PlatformModeSelection?> ReadPlatformModeAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<PlatformModeSelection?>(current);

        public ValueTask<PlatformRestorePoint?> CaptureRestorePointAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<PlatformRestorePoint?>(new(current, false));

        public ValueTask<ControlResult> SetPlatformModeAsync(PlatformModeSelection selection, CancellationToken cancellationToken)
        {
            calls.Add("set-platform");
            current = selection;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }

        public ValueTask<ControlResult> RestorePlatformModeAsync(PlatformRestorePoint point, CancellationToken cancellationToken)
        {
            calls.Add("restore-platform");
            Restored = point;
            current = point.Selection;
            return ValueTask.FromResult(new ControlResult(true, "ok") { ConfirmedPlatform = ConfirmedAfterRestore });
        }
    }

    private sealed class FakePlatformController(PlatformModeSelection current, List<string> calls) : IPlatformModeController
    {
        public PlatformModeSelection Current => current;
        public Action? AfterSet { get; set; }
        public PlatformModeSelection? RejectedButConfirmedPlatform { get; init; }
        public bool RejectFirstSet { get; set; }
        public PlatformRestorePoint? RestoredAfterRejection { get; init; }
        public ValueTask<PlatformModeSelection?> ReadPlatformModeAsync(CancellationToken cancellationToken)
        {
            calls.Add("read-platform");
            return ValueTask.FromResult<PlatformModeSelection?>(current);
        }

        public ValueTask<ControlResult> SetPlatformModeAsync(PlatformModeSelection selection, CancellationToken cancellationToken)
        {
            calls.Add("set-platform");
            if (RejectFirstSet)
            {
                RejectFirstSet = false;
                AfterSet?.Invoke();
                current = RestoredAfterRejection?.Selection ?? current;
                return ValueTask.FromResult(ControlResult.Rejected("模式超时，已恢复原档位") with { RestoredTo = RestoredAfterRejection });
            }
            if (RejectedButConfirmedPlatform is { } actual)
            {
                current = actual;
                return ValueTask.FromResult(new ControlResult(false, "strategy unconfirmed; basic mode retained")
                {
                    ConfirmedPlatform = actual
                });
            }
            current = selection;
            AfterSet?.Invoke();
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class FakeBoostController(ProcessorBoostPolicy current, List<string> calls) : IProcessorBoostController
    {
        public ProcessorBoostPolicy? RejectNextTarget { get; init; }

        public void SetOemCurrent(ProcessorBoostPolicy policy) => current = policy;

        public ValueTask<ProcessorBoostPolicy> ReadAsync(CancellationToken cancellationToken)
        {
            calls.Add("read-boost");
            return ValueTask.FromResult(current);
        }

        public ValueTask<ControlResult> ApplyAsync(ProcessorBoostPolicy policy, CancellationToken cancellationToken)
        {
            calls.Add("set-boost");
            if (policy == RejectNextTarget)
                return ValueTask.FromResult(ControlResult.Rejected("simulated boost failure"));
            current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class FakeCpuController(CpuPolicy? current, List<string> calls) : ICpuPolicyController
    {
        public CpuPolicy? RejectNextTarget { get; init; }
        public int ApplyCount { get; private set; }

        public void SetOemCurrent(CpuPolicy policy) => current = policy;

        public ValueTask<CpuPolicy?> ReadCpuPolicyAsync(CancellationToken cancellationToken)
        {
            calls.Add("read-cpu");
            return ValueTask.FromResult<CpuPolicy?>(current);
        }

        public ValueTask<ControlResult> ApplyCpuPolicyAsync(CpuPolicy policy, CancellationToken cancellationToken)
        {
            calls.Add("set-cpu");
            ApplyCount++;
            if (policy == RejectNextTarget)
            {
                return ValueTask.FromResult(ControlResult.Rejected("simulated power failure"));
            }
            current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class ProfileIndexedFakeCpuController(
        Func<PlatformModeSelection> currentPlatform,
        Dictionary<int, CpuPolicy> values,
        List<string> calls) : ICpuPolicyController
    {
        public IReadOnlyDictionary<int, CpuPolicy> Values => values;

        public ValueTask<CpuPolicy?> ReadCpuPolicyAsync(CancellationToken cancellationToken)
        {
            var profile = currentPlatform().ProfileIndex;
            calls.Add($"read-cpu:{profile}");
            return ValueTask.FromResult<CpuPolicy?>(values[profile]);
        }

        public ValueTask<ControlResult> ApplyCpuPolicyAsync(
            CpuPolicy policy,
            CancellationToken cancellationToken)
        {
            var profile = currentPlatform().ProfileIndex;
            calls.Add($"set-cpu:{profile}");
            values[profile] = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }

    private sealed class FakeFrequencyController(
        ProcessorFrequencyLimitPolicy current,
        List<string> calls) : IProcessorFrequencyLimitController
    {
        public ProcessorFrequencyLimitPolicy? RejectNextTarget { get; init; }
        // What Windows held before this app wrote; a release puts it back. Null when this app holds nothing.
        public ProcessorFrequencyLimitPolicy? Original { get; init; }
        public ControlResult ReleaseResult { get; init; } = new(true, "ok");

        public void SetOemCurrent(ProcessorFrequencyLimitPolicy policy) => current = policy;

        public ValueTask<ControlResult> ReleaseOwnedAsync(CancellationToken cancellationToken)
        {
            calls.Add("release-frequency");
            if (ReleaseResult.Succeeded && Original is { } original) current = original;
            return ValueTask.FromResult(ReleaseResult);
        }

        public ValueTask<ProcessorFrequencyLimitPolicy> ReadAsync(CancellationToken cancellationToken)
        {
            calls.Add("read-frequency");
            return ValueTask.FromResult(current);
        }

        public ValueTask<ControlResult> ApplyAsync(
            ProcessorFrequencyLimitPolicy policy,
            CancellationToken cancellationToken)
        {
            calls.Add("set-frequency");
            if (policy == RejectNextTarget)
            {
                return ValueTask.FromResult(ControlResult.Rejected("simulated frequency failure"));
            }
            current = policy;
            return ValueTask.FromResult(new ControlResult(true, "ok"));
        }
    }
}
