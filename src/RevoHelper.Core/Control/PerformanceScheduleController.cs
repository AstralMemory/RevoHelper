namespace RevoHelper.Core.Control;

public sealed class PerformanceScheduleController(
    IPlatformModeController platformController,
    ICpuPolicyController cpuController,
    IProcessorBoostController boostController,
    IProcessorFrequencyLimitController frequencyController,
    Action<string, string>? diagnostic = null)
{
    private readonly SemaphoreSlim operationLock = new(1, 1);

    private void Trace(string message)
    {
        try { diagnostic?.Invoke("performance-schedule", message); }
        catch (Exception) { /* Diagnostics must not change control outcomes. */ }
    }

    /// <param name="admitFirstWrite">Asked once, after the baseline reads and right before the first write, with
    /// the mode the baseline read found. When it refuses, nothing is written. It may run on a thread-pool thread.</param>
    /// <param name="completeCpu">For a target already in effect whose PL is set only in part. Given the target's PL as
    /// read right after the target was selected, it returns the PL to write in place of
    /// <see cref="PerformanceSchedule.Cpu"/>, or null to leave PL out of this schedule. When that read gives nothing,
    /// PL is left out without asking. It may run on a thread-pool thread.</param>
    public async ValueTask<PerformanceScheduleResult> ApplyAsync(
        PerformanceSchedule target,
        bool platformAlreadySelected,
        CancellationToken cancellationToken,
        bool retainSelectedPlatformOnFailure = false,
        Func<PlatformModeSelection, bool>? admitFirstWrite = null,
        Func<CpuPolicy, CpuPolicy?>? completeCpu = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        await operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        var stage = "baseline-platform-read";
        try
        {
            Trace($"stage=request target=({Describe(target)}) platformAlreadySelected={platformAlreadySelected}" +
                (completeCpu is null ? "" : " cpu=completed-after-selection"));
            var baselineRestorePoint = await platformController.CaptureRestorePointAsync(cancellationToken).ConfigureAwait(false);
            var baselinePlatform = baselineRestorePoint?.Selection;
            Trace($"stage={stage} result=success actual={Mode(baselinePlatform)} restoreStrategy={baselineRestorePoint?.RestoreStrategy}");
            stage = "baseline-boost-read";
            var baselineBoost = await boostController.ReadAsync(cancellationToken).ConfigureAwait(false);
            Trace($"stage={stage} result=success actual={baselineBoost.AcMode}/{baselineBoost.DcMode}");
            stage = "baseline-cpu-read";
            var baselineCpu = target.Cpu is null
                ? null
                : await CpuPolicyRestorePoint.CaptureAsync(cpuController, cancellationToken).ConfigureAwait(false);
            Trace($"stage={stage} result={(target.Cpu is null ? "skipped" : "complete")} actual={Cpu(baselineCpu?.Policy)}");
            stage = "baseline-frequency-read";
            var baselineFrequency = await frequencyController.ReadAsync(cancellationToken).ConfigureAwait(false);
            Trace($"stage={stage} result=success actual=({Frequency(baselineFrequency)})");
            if (baselineRestorePoint is null || baselinePlatform is null)
            {
                Trace("stage=baseline result=rejected reason=当前整机模式不可读");
                return new(false, "无法读取当前整机模式，未执行调度。");
            }
            if (retainSelectedPlatformOnFailure && baselinePlatform != target.Platform)
            {
                Trace($"stage=baseline result=rejected reason=已确认档位发生变化 actual={Mode(baselinePlatform)}");
                return new(false, "整机档位确认后已发生变化，未应用后续策略。") { ConfirmedPlatform = baselinePlatform };
            }
            if (admitFirstWrite is not null && !admitFirstWrite(baselinePlatform))
            {
                Trace("stage=admission result=withdrawn");
                return new(false, "档位请求已撤回，未写入任何设置。");
            }

            var cpuWriteAttempted = false;
            var modeAlreadyRestored = false;
            CpuPolicyRestorePoint? targetCpuBaseline = null;
            var cpuTarget = target.Cpu;
            var targetPlatformSelected = platformAlreadySelected && baselinePlatform == target.Platform;
            try
            {
                // The official GCU client always selects the target custom profile
                // immediately before editing its PL fields. Repeat that selection even
                // when the UI already shows Custom, because the UI slot and the live
                // firmware slot can drift after an external/profile change.
                if (!platformAlreadySelected ||
                    baselinePlatform != target.Platform ||
                    target.Platform.Mode == PlatformMode.Custom)
                {
                    stage = "platform-apply";
                    Trace($"stage={stage} result=begin target={Mode(target.Platform)}");
                    var platformResult = await platformController
                        .SetPlatformModeAsync(target.Platform, cancellationToken)
                        .ConfigureAwait(false);
                    Trace($"stage={stage} result={(platformResult.Succeeded ? "success" : "rejected")} reason={platformResult.Reason}");
                    if (!platformResult.Succeeded)
                    {
                        if (platformResult.ConfirmedPlatform is { } confirmedPlatform)
                        {
                            // A rejected optional sub-strategy must not undo a
                            // basic mode already confirmed by the platform. No
                            // associated policy has been written at this stage.
                            Trace($"stage=platform-apply result=partial actual={Mode(confirmedPlatform)}");
                            return new(false, platformResult.Reason) { ConfirmedPlatform = confirmedPlatform };
                        }
                        // The hardware layer may have restored the mode already. Only a match with
                        // this baseline, sub-strategy state included, spares the repeated mode command.
                        // Firmware can change Boost, power or frequency during the attempt, so those
                        // are still restored below.
                        modeAlreadyRestored = platformResult.RestoredTo == baselineRestorePoint;
                        Trace($"stage=platform-apply result=rollback-needed restored={Mode(platformResult.RestoredTo?.Selection)} restoredStrategy={platformResult.RestoredTo?.RestoreStrategy} modeAlreadyRestored={modeAlreadyRestored}");
                        throw new TransitionException(platformResult.Reason);
                    }
                    targetPlatformSelected = true;
                }
                else
                {
                    targetPlatformSelected = true;
                    Trace($"stage=platform-apply result=skipped actual={Mode(baselinePlatform)}");
                }

                if (target.Cpu is not null)
                {
                    stage = "target-cpu-baseline-read";
                    if (completeCpu is null)
                    {
                        targetCpuBaseline = await CpuPolicyRestorePoint
                            .CaptureAsync(cpuController, cancellationToken)
                            .ConfigureAwait(false)
                            ?? throw new TransitionException("无法读取目标档案的 CPU 功耗基线，未写入功耗限制。");
                        Trace($"stage={stage} result=success actual={Cpu(targetCpuBaseline.Policy)}");
                    }
                    else
                    {
                        // The part not set comes from this read, made after the target was selected: a value the
                        // firmware or another program set before then is kept, not one read earlier.
                        targetCpuBaseline = await TryCaptureCpuAsync(stage, cancellationToken).ConfigureAwait(false);
                        cpuTarget = targetCpuBaseline is null ? null : completeCpu(targetCpuBaseline.Policy);
                        Trace($"stage={stage} result={(targetCpuBaseline is null ? "unavailable" : "success")} actual={Cpu(targetCpuBaseline?.Policy)} completed={Cpu(cpuTarget)}");
                        if (cpuTarget is null)
                        {
                            // PL is left out: none of it is written, so none of it is put back either.
                            targetCpuBaseline = null;
                            baselineCpu = null;
                        }
                    }
                }

                stage = "boost-apply";
                Trace($"stage={stage} result=begin target={target.Boost.AcMode}/{target.Boost.DcMode}");
                var boostResult = await boostController.ApplyAsync(target.Boost, cancellationToken).ConfigureAwait(false);
                Trace($"stage={stage} result={(boostResult.Succeeded ? "success" : "rejected")} reason={boostResult.Reason}");
                if (!boostResult.Succeeded) throw new TransitionException(boostResult.Reason);

                if (cpuTarget is not null)
                {
                    stage = "cpu-apply";
                    Trace($"stage={stage} result=begin target={Cpu(cpuTarget)}");
                    cpuWriteAttempted = true;
                    var cpuResult = await cpuController.ApplyCpuPolicyAsync(cpuTarget, cancellationToken).ConfigureAwait(false);
                    Trace($"stage={stage} result={(cpuResult.Succeeded ? "success" : "rejected")} reason={cpuResult.Reason}");
                    if (!cpuResult.Succeeded) throw new TransitionException(cpuResult.Reason);

                }

                if (target.Frequency is { } frequencyTarget)
                {
                    stage = "frequency-apply";
                    Trace($"stage={stage} result=begin target=({Frequency(frequencyTarget)})");
                    var frequencyResult = await frequencyController.ApplyAsync(frequencyTarget, cancellationToken).ConfigureAwait(false);
                    Trace($"stage={stage} result={(frequencyResult.Succeeded ? "success" : "rejected")} target=({Frequency(frequencyTarget)}) reason={frequencyResult.Reason}");
                    if (!frequencyResult.Succeeded) throw new TransitionException(frequencyResult.Reason);
                }

                stage = "final-readback";
                Trace($"stage={stage} result=begin");
                var readback = await ReadbackAsync(cpuTarget is not null, cancellationToken).ConfigureAwait(false);
                Trace($"stage={stage} result=observed actual=({Describe(readback)})");
                if (readback.Platform != target.Platform || readback.Boost != target.Boost ||
                    (target.Frequency is not null && readback.Frequency != target.Frequency) ||
                    (cpuTarget is not null && readback.Cpu != cpuTarget))
                {
                    Trace($"stage={stage} result=unconfirmed");
                    throw new TransitionException("最终回读与目标调度方案不一致。");
                }

                string? releaseFailure = null;
                if (target.Frequency is null)
                {
                    // A profile without a cap of its own only gives back what this app still holds. That comes last,
                    // once everything else is confirmed: a failure before it leaves the frequency untouched, and
                    // nothing after it can fail, so the frequency is never rolled back over a value set elsewhere.
                    // A failed release rolls nothing back either; the caller's frequency check tries it again.
                    stage = "frequency-release";
                    Trace($"stage={stage} result=begin");
                    var (released, reason) = await ReleaseOwnedFrequencyAsync(cancellationToken).ConfigureAwait(false);
                    Trace($"stage={stage} result={(released is null ? "rejected" : "success")} actual=({Frequency(released)}) reason={reason}");
                    if (released is null) releaseFailure = reason;
                    else readback = readback with { Frequency = released };
                }

                var successReason = cpuTarget is null
                    ? "整机模式、Boost 与 Windows 频率策略已应用并回读；OEM 预设 PL 未写入。"
                    : "整机模式、Boost、PL1/PL2 与 Windows 频率策略已应用并回读。";
                Trace($"stage=complete result=success{(releaseFailure is null ? "" : " frequency-release=pending")}");
                return new(true, successReason, readback)
                {
                    ConfirmedPlatform = readback.Platform,
                    FrequencyReleaseFailure = releaseFailure
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Trace($"stage={stage} result=exception type={exception.GetType().Name} reason={exception.Message}");
                if (retainSelectedPlatformOnFailure)
                {
                    // The baselines were read after the caller's mode switch, so they hold the
                    // previous profile's Boost and frequency. Writing them back would pin those
                    // onto the new mode; the caller reconciles from the actual mode instead.
                    stage = "retain-platform";
                    var retained = await RetainSelectedPlatformAsync(
                        target.Platform,
                        cpuWriteAttempted ? targetCpuBaseline : null,
                        exception.Message,
                        cancellationToken).ConfigureAwait(false);
                    Trace($"stage={stage} result=retained actual={Mode(retained.ConfirmedPlatform)} reason={retained.Reason}");
                    return retained;
                }
                stage = "rollback";
                Trace($"stage={stage} result=begin original={Mode(baselinePlatform)} targetWasSelected={targetPlatformSelected}");
                // Without a cap of its own the target never got to its release, so the frequency is left as it is.
                var rollback = await RollbackAsync(
                    new(baselinePlatform, baselineCpu?.Policy, baselineBoost,
                        target.Frequency is null ? null : baselineFrequency),
                    baselineRestorePoint,
                    baselineCpu,
                    target.Platform,
                    targetCpuBaseline,
                    targetPlatformSelected,
                    modeAlreadyRestored,
                    cancellationToken).ConfigureAwait(false);
                Trace($"stage={stage} result={(rollback.Succeeded ? "success" : "rejected")} reason={rollback.Reason}");
                return rollback.Succeeded
                    ? new(false, $"调度失败，已恢复原整机模式、睿频策略和功耗：{exception.Message}")
                    : new(false, $"调度失败且恢复不完整：{exception.Message}；{rollback.Reason}");
            }
        }
        catch (Exception exception)
        {
            Trace($"stage={stage} result=exception type={exception.GetType().Name} reason={exception.Message}");
            throw;
        }
        finally
        {
            operationLock.Release();
        }
    }

    /// <returns>Null when the read gives nothing or fails.</returns>
    private async ValueTask<CpuPolicyRestorePoint?> TryCaptureCpuAsync(string stage, CancellationToken cancellationToken)
    {
        try
        {
            return await CpuPolicyRestorePoint.CaptureAsync(cpuController, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Trace($"stage={stage} result=exception type={exception.GetType().Name} reason={exception.Message}");
            return null;
        }
    }

    /// <returns>The frequency read after the release, or null with the reason when the release or that read failed.</returns>
    private async ValueTask<(ProcessorFrequencyLimitPolicy? Released, string Reason)> ReleaseOwnedFrequencyAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var released = await frequencyController.ReleaseOwnedAsync(cancellationToken).ConfigureAwait(false);
            if (!released.Succeeded) return (null, released.Reason);
            return (await frequencyController.ReadAsync(cancellationToken).ConfigureAwait(false), released.Reason);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, exception.Message);
        }
    }

    private async ValueTask<PerformanceSchedule> ReadbackAsync(
        bool requireCpu,
        CancellationToken cancellationToken)
    {
        var platform = await platformController.ReadPlatformModeAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new TransitionException("整机模式回读不可用。");
        var boost = await boostController.ReadAsync(cancellationToken).ConfigureAwait(false);
        var cpu = await cpuController.ReadCpuPolicyAsync(cancellationToken).ConfigureAwait(false);
        if (requireCpu && cpu is null)
        {
            throw new TransitionException("CPU 功耗回读不可用。");
        }
        var frequency = await frequencyController.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new(platform, cpu, boost, frequency);
    }

    private async ValueTask<PerformanceScheduleResult> RetainSelectedPlatformAsync(
        PlatformModeSelection target,
        CpuPolicyRestorePoint? writtenCpuBaseline,
        string failure,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        if (writtenCpuBaseline is not null)
        {
            await RestoreAsync(() => writtenCpuBaseline.RestoreAsync(cancellationToken), failures).ConfigureAwait(false);
        }

        PlatformModeSelection? actual = null;
        try { actual = await platformController.ReadPlatformModeAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failures.Add($"整机模式回读失败：{exception.Message}");
        }

        var suffix = failures.Count == 0 ? "" : $"；{string.Join("；", failures)}";
        return new(false, $"已保留当前整机档位，后续策略未完全应用：{failure}{suffix}")
        {
            ConfirmedPlatform = actual ?? target
        };
    }

    private async ValueTask<ControlResult> RollbackAsync(
        PerformanceSchedule baseline,
        PlatformRestorePoint baselineRestorePoint,
        CpuPolicyRestorePoint? baselineCpu,
        PlatformModeSelection targetPlatform,
        CpuPolicyRestorePoint? targetCpuBaseline,
        bool targetPlatformSelected,
        bool modeAlreadyRestored,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        if (targetPlatformSelected && targetCpuBaseline is not null)
        {
            // Reselecting the same mode for a PL restore must not add a sub-strategy either.
            var targetSelectionRestored = await RestoreAsync(
                () => targetPlatform == baselineRestorePoint.Selection
                    ? platformController.RestorePlatformModeAsync(baselineRestorePoint, cancellationToken)
                    : platformController.SetPlatformModeAsync(targetPlatform, cancellationToken),
                failures).ConfigureAwait(false);
            if (targetSelectionRestored)
            {
                await RestoreAsync(
                    () => targetCpuBaseline.RestoreAsync(cancellationToken),
                    failures).ConfigureAwait(false);
            }
        }

        ControlResult? platformRestore = null;
        var originalPlatformRestored = modeAlreadyRestored || await RestoreAsync(
            async () => platformRestore = await platformController
                .RestorePlatformModeAsync(baselineRestorePoint, cancellationToken).ConfigureAwait(false),
            failures).ConfigureAwait(false);
        // The mode can return while a strategy written by this attempt stays on. There is
        // no known command to clear it, so report the difference instead of claiming success.
        if (originalPlatformRestored && platformRestore?.ConfirmedPlatform is { } restoredPlatform &&
            restoredPlatform != baselineRestorePoint.Selection)
        {
            failures.Add($"整机模式已恢复，但狂暴子策略未回到原状态（当前回读 {Mode(restoredPlatform)}）。");
        }
        if (originalPlatformRestored && baselineCpu is not null)
        {
            await RestoreAsync(
                () => baselineCpu.RestoreAsync(cancellationToken),
                failures).ConfigureAwait(false);
        }
        await RestoreAsync(
            () => boostController.ApplyAsync(baseline.Boost, cancellationToken),
            failures).ConfigureAwait(false);
        // Null: this attempt did not touch the frequency.
        if (baseline.Frequency is { } frequency)
        {
            await RestoreAsync(
                () => frequencyController.ApplyAsync(frequency, cancellationToken),
                failures).ConfigureAwait(false);
        }
        return failures.Count == 0
            ? new(true, "已恢复")
            : ControlResult.Rejected(string.Join("；", failures));
    }

    private static async ValueTask<bool> RestoreAsync(
        Func<ValueTask<ControlResult>> restore,
        List<string> failures)
    {
        try
        {
            var result = await restore().ConfigureAwait(false);
            if (!result.Succeeded) failures.Add(result.Reason);
            return result.Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failures.Add(exception.Message);
            return false;
        }
    }

    private sealed class TransitionException(string message) : Exception(message);

    private static string Mode(PlatformModeSelection? value) =>
        value is null ? "null" : $"{value.Mode}/{value.ProfileIndex}";

    private static string Cpu(CpuPolicy? value) =>
        value is null ? "null" : $"PL1={value.Pl1Watts},PL2={value.Pl2Watts},MaxMHz={value.MaxFrequencyMhz}";

    private static string Frequency(ProcessorFrequencyLimitPolicy? value) => value is null
        ? "release-own"
        : $"AC={value.AcMaximumMhz},DC={value.DcMaximumMhz},AC1={value.AcClass1MaximumMhz},DC1={value.DcClass1MaximumMhz},AC2={value.AcClass2MaximumMhz},DC2={value.DcClass2MaximumMhz}";

    private static string Describe(PerformanceSchedule value) =>
        $"platform={Mode(value.Platform)} cpu=({Cpu(value.Cpu)}) boost={value.Boost.AcMode}/{value.Boost.DcMode} frequency=({Frequency(value.Frequency)})";
}
