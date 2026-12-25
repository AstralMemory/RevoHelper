using System.Runtime.ExceptionServices;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;

namespace RevoHelper.App.Presentation;

// Everything that happens after a performance mode is clicked or changes externally.
// Flow: queue -> prepare -> mode (with or without the schedule) -> recheck frequency.
public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan ChargeWaitPoll = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ChargeWaitLimit = TimeSpan.FromSeconds(60);
    private const string PowerChangedBeforeSwitchMessage = "供电状态变了，这次档位切换已取消，请重新选择。";
    private const string ChangedElsewhereBeforeSwitchMessage = "档位已在别处切换，这次档位切换已取消。";
    private const string UnconfirmedBeforeSwitchMessage = "无法确认当前档位，这次档位切换已取消，请重新选择。";
    private const string NoLongerIdleBeforeSwitchMessage = "电脑又在使用了，没有自动切换档位。";
    private const string ChargeWaitTimedOutMessage = "限充等待超过一分钟，这次档位切换已取消，请重新选择。";

    // A frequency check of the confirmed mode that failed, was overwritten, or was cut short by a newer click or
    // report. The next report of the mode does it, once: a failed retry owes nothing more. It ends when a check of
    // the mode succeeds or another mode is confirmed. Otherwise a report of the mode already shown starts no check.
    private PlatformModeSelection? frequencyRetryOwed;

    // Counts switches between mains and battery. A click is dropped when one happens before it starts.
    private long powerSourceRevision;

    // Milliseconds for a click's deadline.
    private readonly Func<long> clickClock;

    // The latest mode report set aside while a switch or a policy was pending, and how many there were. A click
    // that waited gives way to a different mode reported meanwhile, and a read taken before such a report no
    // longer stands for the live mode.
    private PlatformModeSelection? lastSetAsideReport;
    private long setAsideReportRevision;

    // Counts every mode report, set aside or observed.
    private long platformReportRevision;

    private enum ChargeWaitOutcome { Ready, Superseded, PowerChanged, TimedOut }

    // One deadline for everything a click waits for. The clock (Environment.TickCount64 outside tests) also counts
    // sleep and a busy dispatcher; the sum of the polls ends a run of instant ones.
    private sealed class ClickDeadline(Func<long> milliseconds)
    {
        private readonly long started = milliseconds();
        public TimeSpan Polled { get; set; }
        public bool Expired => Polled >= ChargeWaitLimit ||
            milliseconds() - started >= (long)ChargeWaitLimit.TotalMilliseconds;
    }

    // A switch nobody clicked: it goes ahead only while its reason holds, and gives way to everything else.
    private sealed class AutomaticSwitch(Func<bool> stillWanted)
    {
        /// <summary>Asked from any thread, so the answer may only read flags.</summary>
        public bool StillWanted => stillWanted();
        /// <summary>Its first command went to the hardware layer. From there it runs to its end like any switch.</summary>
        public bool Started { get; set; }
    }

    /// <summary>The latest report set aside after <paramref name="count"/> reports had been, or null.</summary>
    private PlatformModeSelection? SetAsideSince(long count) =>
        Interlocked.Read(ref setAsideReportRevision) != count ? Volatile.Read(ref lastSetAsideReport) : null;

    /// <summary>The same profile: the mode, and for Custom its slot. The profile shown carries no other index.</summary>
    private static bool SameProfile(PlatformModeSelection a, PlatformModeSelection b) =>
        a.Mode == b.Mode && (a.Mode != PlatformMode.Custom || a.ProfileIndex == b.ProfileIndex);

    private const int SetAsideLogLimit = 64;
    private const string OtherProfileReportedMessage = "收到其他档位报告，正在核对当前档位…";
    private const string OtherProfileUnreadableMessage = "收到其他档位报告，但实际档位暂时无法回读，已保留上次确认的档位。";
    // Reports set aside, oldest first, with the count each reached: whether any since a point named another profile,
    // even when an echo of the first came after it.
    private readonly Queue<(long Count, PlatformModeSelection Mode)> setAsideLog = new();
    private readonly object setAsideLogSync = new();
    // How many reports had been set aside when a profile was last confirmed. A report after it is newer than that
    // confirmation; one before it, even during the same click, says nothing about it.
    private long confirmationSetAsideCount;

    /// <summary>Whether a report set aside after <paramref name="count"/> reports named another profile than
    /// <paramref name="mode"/>. A later echo of <paramref name="mode"/> does not undo it.</summary>
    private bool SetAsideOtherSince(long count, PlatformModeSelection mode)
    {
        lock (setAsideLogSync)
        {
            // Reports older than the log keeps were dropped: what they said is unknown, which counts as another profile.
            if (setAsideLog.Count == SetAsideLogLimit && setAsideLog.Peek().Count > count + 1) return true;
            return setAsideLog.Any(entry => entry.Count > count && !SameProfile(entry.Mode, mode));
        }
    }

    /// <summary>The latest report set aside after <paramref name="count"/> reports, when it names another profile than
    /// <paramref name="mode"/>. Null when there is none, or when it is an echo of <paramref name="mode"/>, which leaves
    /// the evidence split.</summary>
    private PlatformModeSelection? LatestSetAsideOtherThan(long count, PlatformModeSelection mode) =>
        SetAsideSince(count) is { } latest && !SameProfile(latest, mode) ? latest : null;

    /// <summary>Called when the machine switches between mains and battery, before the charge limit reacts.</summary>
    public void NotePowerSourceChanged() => Interlocked.Increment(ref powerSourceRevision);

    public async Task<bool> InitializePlatformModeAsync(CancellationToken cancellationToken)
    {
        if (platformModeController is null || isApplyingPlatformMode) return false;
        var requestRevision = Volatile.Read(ref platformRequestRevision);
        try
        {
            var live = await platformModeController.ReadPlatformModeAsync(cancellationToken);
            if (live is null || isApplyingPlatformMode ||
                requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
            ConfirmPlatformSelection(live);
            ApplyLivePlatformSelection(live);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            StatusMessage = $"整机档位读取失败 · {exception.Message}";
            return false;
        }
    }

    public async Task<bool> ApplyPlatformProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        if (platformModeController is null) return false;
        var selection = profileId switch
        {
            "office" => new PlatformModeSelection(PlatformMode.Office),
            "balanced" => new PlatformModeSelection(PlatformMode.Balanced),
            "turbo" => new PlatformModeSelection(PlatformMode.TurboQuiet),
            "custom" => new PlatformModeSelection(PlatformMode.Custom, SelectedCustomProfileIndex),
            _ => null
        };
        if (selection is null) return false;
        return await ApplyPlatformSelectionAsync(selection, cancellationToken, basicTurbo: profileId == "turbo");
    }

    public Task<bool> ApplyTurboStrategyAsync(TurboStrategy strategy, CancellationToken cancellationToken) =>
        ApplyPlatformSelectionAsync(
            new(strategy is TurboStrategy.HighEfficiency ? PlatformMode.TurboHigh : PlatformMode.TurboQuiet),
            cancellationToken);

    public Task<bool> ApplyCustomProfileAsync(int profileIndex, CancellationToken cancellationToken)
    {
        if (profileIndex is < 1 or > PlatformModeSelection.CustomSlotCount) return Task.FromResult(false);
        return ApplyPlatformSelectionAsync(new(PlatformMode.Custom, profileIndex), cancellationToken);
    }

    public Task<bool> ApplyPlatformSelectionFromTrayAsync(
        PlatformModeSelection selection,
        CancellationToken cancellationToken) =>
        ApplyPlatformSelectionAsync(selection, cancellationToken);

    private async Task<bool> ApplyPlatformSelectionAsync(
        PlatformModeSelection selection,
        CancellationToken cancellationToken,
        bool basicTurbo = false,
        AutomaticSwitch? automatic = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (isShuttingDown || platformModeController is null) return false;
        if (!CanAttemptPlatformMode(selection.Mode))
        {
            StatusMessage = "当前控制接口尚未确认支持该狂暴子策略；未发送指令。";
            return false;
        }
        // An AMD curve request keeps the performance gate until the driver returns. A switch is not queued
        // behind it: a driver that returns late would otherwise run an old click long after it was made.
        if (isAmdCurveBusy)
        {
            StatusMessage = "AMD 曲线操作还在进行，未切换档位。请稍后再试。";
            return false;
        }

        var previousPresentation = confirmedPlatformSelection ?? CurrentPlatformSelection();
        // Taken at the click itself: a power change from here until the switch starts cancels it.
        var powerAtClick = Volatile.Read(ref powerSourceRevision);
        // Reports set aside from here on came during this click.
        var setAsideAtClick = Interlocked.Read(ref setAsideReportRevision);
        var requestRevision = Interlocked.Increment(ref platformRequestRevision);
        TraceControl("performance-request", $"request={requestRevision} target={selection.Mode}:{selection.ProfileIndex} confirmed={confirmedPlatformSelection?.Mode} chargePending={Experiments.Charge.RecoveryPending} chargeBusy={Experiments.Charge.IsBusy} dynamicPending={Experiments.HasRecoveryPending}");
        Interlocked.Increment(ref platformObservationRevision);
        var earlierSwitchPending = isApplyingPlatformMode;
        isApplyingPlatformMode = true;
        OnPropertyChanged(nameof(IsPlatformSwitchPending));
        // A request may first reconcile an orphaned session. Keep the previous
        // selection and do not advertise a GCU switch before preparation succeeds.
        // Behind an unfinished switch, say so: one "preparing" line for every phase
        // looked as if the program had hung.
        StatusMessage = Experiments.Charge.RecoveryPending
            ? "正在核对并恢复上次控制状态，尚未发送档位指令…"
            : earlierSwitchPending
                ? $"上一次切换还没完成，完成后切换到{PlatformSelectionTitle(selection, basicTurbo)}…"
                : "正在准备切换整机档位…";
        NotifyCustomPerformanceAvailability();
        RefreshPerformanceProperties();
        // An older request's post-switch wait holds the gate and its result would be discarded.
        Interlocked.Exchange(ref newerPlatformRequest, new()).Cancel();
        var deadline = new ClickDeadline(clickClock);
        var gateHeld = false;
        // Set when the click ends with the mode it found, and that mode still needs an observation: the click sent
        // nothing, or its switch failed with a check of that mode owed from before. With the mode, if it was read,
        // and the count of set-aside reports from before that read.
        var resume = false;
        PlatformModeSelection? resumeWith = null;
        long setAsideBeforeResume = 0;
        var succeeded = false;
        // Set when another profile was reported after the click's last confirmation, counted from then: the profile
        // it followed then speaks for itself.
        var followElsewhere = false;
        long followSince = 0;
        // A cancelled click ends like the others, its observation included, and only then rethrows.
        ExceptionDispatchInfo? cancelled = null;
        try
        {
            succeeded = await AdmitAndApplyAsync();
            // Another profile reported after the click's last confirmation may have been selected elsewhere: the mode
            // is observed after the gate, so the profile shown and its cap follow it. A report from before that
            // confirmation, such as one from the switch under way, says nothing about it.
            var confirmedAt = Interlocked.Read(ref confirmationSetAsideCount);
            if (!resume && confirmedPlatformSelection is { } switched && SetAsideOtherSince(confirmedAt, switched))
            {
                resume = true;
                resumeWith = null;
                followElsewhere = true;
                followSince = confirmedAt;
            }
        }
        catch (OperationCanceledException exception)
        {
            cancelled = ExceptionDispatchInfo.Capture(exception);
            // Cancellation while queued must first let the in-flight switch finish;
            // otherwise an old confirmation could arrive after the fallback was shown.
            if (!gateHeld)
            {
                await performanceTransitionGate.WaitAsync(CancellationToken.None);
                gateHeld = true;
            }
            if (requestRevision == Volatile.Read(ref platformRequestRevision))
            {
                StatusMessage = "档位切换已取消，正在同步实际档位。";
                // A report set aside during that read is newer and decides: the mode is observed after the gate.
                if ((await RestorePlatformPresentationAsync(requestRevision, previousPresentation)).Overtaken)
                {
                    resume = true;
                    resumeWith = null;
                }
            }
        }
        finally
        {
            TraceControl("performance-request", $"request={requestRevision} finished confirmed={confirmedPlatformSelection?.Mode}:{confirmedPlatformSelection?.ProfileIndex} latest={requestRevision == Volatile.Read(ref platformRequestRevision)} message={StatusMessage}");
            if (requestRevision == Volatile.Read(ref platformRequestRevision))
            {
                isApplyingPlatformMode = false;
                OnPropertyChanged(nameof(IsPlatformSwitchPending));
                NotifyCustomPerformanceAvailability();
                RefreshPerformanceProperties();
            }
            if (gateHeld) performanceTransitionGate.Release();
        }
        // Reports were set aside while the click was pending. Observe the mode once: one changed elsewhere is
        // synced like any external change (it is still unconfirmed, so it counts as one), and a check the click
        // cut short or left owed is done. A newer click takes over instead.
        if (resume && !isShuttingDown && requestRevision == Volatile.Read(ref platformRequestRevision))
        {
            var shown = StatusMessage;
            var confirmedBeforeResume = confirmedPlatformSelection;
            // A read taken while reports were set aside is out of date once one came after it: read again.
            var live = SetAsideSince(setAsideBeforeResume) is null ? resumeWith : null;
            // Reports are observed again from here. One observed while this read is out is newer, and decides.
            var observed = Volatile.Read(ref platformObservationRevision);
            var reports = Interlocked.Read(ref platformReportRevision);
            live ??= await ReadPlatformModeWithinAsync(TimeSpan.FromSeconds(2));
            // A read that finds nothing leaves the newest report set aside during the click, when no report has come
            // since: it is the latest word on the mode.
            if (live is null && reports == Interlocked.Read(ref platformReportRevision))
                live = !followElsewhere
                    ? SetAsideSince(setAsideAtClick)
                    // After a confirmed switch only a newer report counts, and only one naming another profile: an
                    // echo of the confirmed one after it leaves the evidence split.
                    : confirmedBeforeResume is { } before ? LatestSetAsideOtherThan(followSince, before) : null;
            if (live is null && followElsewhere && !isShuttingDown && reports == Interlocked.Read(ref platformReportRevision) &&
                requestRevision == Volatile.Read(ref platformRequestRevision) &&
                observed == Volatile.Read(ref platformObservationRevision))
            {
                // Nothing tells which profile holds now: the confirmed one stays, and its check stays owed.
                OweFrequencyCheck(confirmedPlatformSelection);
                StatusMessage = OtherProfileUnreadableMessage;
            }
            // An echo of the confirmed mode is observed without a count of its own, but it is newer than the read
            // too: a different mode read before it is not taken.
            if (live is not null && !isShuttingDown && requestRevision == Volatile.Read(ref platformRequestRevision) &&
                observed == Volatile.Read(ref platformObservationRevision) &&
                (live == confirmedPlatformSelection || reports == Interlocked.Read(ref platformReportRevision)) &&
                await ObservePlatformModeAsync(live, cancelled is null ? cancellationToken : CancellationToken.None) &&
                requestRevision == Volatile.Read(ref platformRequestRevision) &&
                // Followed elsewhere: what the observation said stays, even about the profile confirmed before. So does
                // what it said after an automatic switch that was withdrawn: nobody waits to hear about that one.
                !followElsewhere && automatic is null)
            {
                StatusMessage = shown;
            }
        }
        // A click that ended without reading the frequency for the profile it left on screen reads it once.
        if (!isShuttingDown && requestRevision == Volatile.Read(ref platformRequestRevision))
            await SettleFrequencyReadbackAsync();
        cancelled?.Throw();
        return succeeded;

        async Task<bool> AdmitAndApplyAsync()
        {
            await performanceTransitionGate.WaitAsync(cancellationToken);
            gateHeld = true;
            // A newer click supersedes requests that have not started writing yet.
            if (isShuttingDown || requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
            TraceControl("performance-request", $"request={requestRevision} gate-acquired");
            // No switch can run while this click is the latest, so the mode confirmed now stays its baseline.
            var baseline = confirmedPlatformSelection;
            // An automatic switch answers for the mode it was made in as a click that waited does. It waits for
            // nothing itself: a later sample asks again.
            var waited = automatic is not null;
            while (automatic is null && Experiments.Charge.IsBusy && !Experiments.Charge.RecoveryPending)
            {
                // The wait sends nothing, so it happens outside the gate: exit recovery and other work never
                // queue behind it. Without a confirmed mode, one read before waiting gives the baseline.
                performanceTransitionGate.Release();
                gateHeld = false;
                if (!waited && baseline is null) baseline = await ReadPlatformModeWithinAsync(TimeSpan.FromSeconds(2));
                var outcome = await WaitForChargeOperationAsync(
                    selection, basicTurbo, requestRevision, powerAtClick, deadline, cancellationToken);
                if (outcome is ChargeWaitOutcome.Superseded) return false;
                await performanceTransitionGate.WaitAsync(cancellationToken);
                gateHeld = true;
                if (isShuttingDown || requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
                waited = true;
                if (outcome is not ChargeWaitOutcome.Ready) break;
            }
            // Checked after the last wait, before preparing. A click that waited is an older intent: it runs
            // only within its deadline and when a read shows the mode it was made in.
            string? dropReason = null;
            PlatformModeSelection? live = null;
            long setAsideBeforeLive = 0;
            if (Volatile.Read(ref powerSourceRevision) != powerAtClick) dropReason = PowerChangedBeforeSwitchMessage;
            else if (waited && deadline.Expired) dropReason = ChargeWaitTimedOutMessage;
            // Before preparing: that already ends a temporary cap, and would settle an old charge session.
            else if (automatic is not null &&
                (Experiments.Charge.IsBusy || Experiments.Charge.RecoveryPending || !automatic.StillWanted))
                dropReason = NoLongerIdleBeforeSwitchMessage;
            else if (waited)
            {
                setAsideBeforeLive = Interlocked.Read(ref setAsideReportRevision);
                live = await ReadPlatformModeWithinAsync(TimeSpan.FromSeconds(2));
                if (isShuttingDown || requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
                // The read takes time too: the power source and the deadline still count until it ends.
                if (Volatile.Read(ref powerSourceRevision) != powerAtClick) dropReason = PowerChangedBeforeSwitchMessage;
                else if (deadline.Expired) dropReason = ChargeWaitTimedOutMessage;
                else if (live is null || baseline is null) dropReason = UnconfirmedBeforeSwitchMessage;
                else if (live != baseline) dropReason = ChangedElsewhereBeforeSwitchMessage;
                else if (automatic?.StillWanted == false) dropReason = NoLongerIdleBeforeSwitchMessage;
            }
            if (dropReason is not null)
            {
                resume = true;
                resumeWith = live;
                setAsideBeforeResume = setAsideBeforeLive;
                StatusMessage = dropReason;
                TraceControl("performance-request", $"request={requestRevision} dropped waited={waited} live={live?.Mode}:{live?.ProfileIndex} message={dropReason}");
                return false;
            }
            // Nothing is sent until this agrees, right before a route hands its first command to the hardware
            // layer. From there the switch runs to completion, including the layer's own reads before it writes.
            // On the schedule route this runs inside the scheduler after its baseline reads, possibly off the UI
            // thread, so it only reads and sets flags. A route passes the mode its own last read found, if any.
            var switchStarted = false;
            string? droppedAtCommand = null;
            bool AdmitFirstCommand(PlatformModeSelection? found)
            {
                if (isShuttingDown || requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
                if (Volatile.Read(ref powerSourceRevision) != powerAtClick) droppedAtCommand = PowerChangedBeforeSwitchMessage;
                // A click that waited still answers to its deadline, and to the mode it was made in against the
                // newest evidence: the route's own read, and a report set aside since the read after the wait.
                else if (waited && deadline.Expired) droppedAtCommand = ChargeWaitTimedOutMessage;
                else if (waited && ((found is not null && found != live) ||
                    (SetAsideSince(setAsideBeforeLive) is { } report && report != live)))
                    droppedAtCommand = ChangedElsewhereBeforeSwitchMessage;
                else if (automatic?.StillWanted == false) droppedAtCommand = NoLongerIdleBeforeSwitchMessage;
                if (droppedAtCommand is not null) return false;
                switchStarted = true;
                if (automatic is not null) automatic.Started = true;
                return true;
            }
            var owedBeforeCommand = frequencyRetryOwed;
            var applied = await ApplyPlatformSelectionCoreAsync(
                selection, requestRevision, AdmitFirstCommand, cancellationToken, basicTurbo);
            if (!applied && requestRevision == Volatile.Read(ref platformRequestRevision))
            {
                if (switchStarted)
                {
                    var setAsideBeforeRestore = Interlocked.Read(ref setAsideReportRevision);
                    var (restored, overtaken) = await RestorePlatformPresentationAsync(requestRevision, previousPresentation);
                    // A report set aside during that read is newer and decides: the mode is observed after the gate.
                    if (overtaken)
                    {
                        resume = true;
                        resumeWith = null;
                    }
                    // The failed switch left the mode it found, whose check was owed from before and has not
                    // run since: do it now rather than wait for a report.
                    else if (restored is not null && restored == owedBeforeCommand && frequencyRetryOwed == restored)
                    {
                        resume = true;
                        resumeWith = restored;
                        setAsideBeforeResume = setAsideBeforeRestore;
                    }
                }
                else
                {
                    // Stopped before its first command: show the confirmed mode again and observe the live one
                    // after the gate.
                    resume = true;
                    if (droppedAtCommand is not null)
                    {
                        StatusMessage = droppedAtCommand;
                        TraceControl("performance-request", $"request={requestRevision} dropped before-command message={droppedAtCommand}");
                    }
                    ApplyLivePlatformSelection(confirmedPlatformSelection ?? previousPresentation);
                }
            }
            return applied;
        }
    }

    private async Task<bool> ApplyPlatformSelectionCoreAsync(
        PlatformModeSelection selection,
        long requestRevision,
        Func<PlatformModeSelection?, bool> admitFirstCommand,
        CancellationToken cancellationToken,
        bool basicTurbo)
    {
        if (platformModeController is null) return false;
        bool IsLatestRequest() => requestRevision == Volatile.Read(ref platformRequestRevision);
        var previousConfirmed = confirmedPlatformSelection;
        PlatformModeSelection? retainedBasicTurbo = null;
        try
        {
            if (!await PauseDynamicForManualControlAsync(cancellationToken))
            {
                TraceControl("performance-request", $"request={requestRevision} prepare-blocked reason={StatusMessage} dynamic={Experiments.DynamicMessage}");
                return false;
            }
            TraceControl("performance-request", $"request={requestRevision} prepared");
            if (!IsLatestRequest() || isShuttingDown) return false;
            if (!CanAttemptPlatformMode(selection.Mode))
            {
                StatusMessage = "当前控制接口尚未确认支持该狂暴子策略；未发送指令。";
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Optimistic presentation is allowed only after preparation. Hardware
            // confirmation remains separate, and failures still read back/restore it.
            ApplyLivePlatformSelection(selection);
            StatusMessage = "正在切换整机档位并等待 GCU 回读…";
            // An explicit typed mode command can be verified without knowing the
            // starting mode or a capability list. Keep an unobserved target out
            // of the combined PL/Boost/frequency scheduler and its prerequisites.
            // The routes without the scheduler pass this read to admitFirstCommand as the mode they found.
            PlatformModeSelection? routeRead = null;
            var modeOnly = scheduleController is null || !SupportsPlatformMode(selection.Mode) ||
                (routeRead = await platformModeController.ReadPlatformModeAsync(cancellationToken)) is null;
            TraceControl("performance-request", $"request={requestRevision} route={(modeOnly ? "mode-only" : "schedule")}");
            if (!IsLatestRequest() || isShuttingDown) return false;
            // The switch is under way, and the hint that it can take a few seconds shows from here. Each route
            // still asks admitFirstCommand right before handing its first command to the hardware layer; until
            // it agrees, nothing is sent.
            Volatile.Write(ref platformCommandRevision, requestRevision);
            OnPropertyChanged(nameof(IsPlatformSwitchPending));
            ControlResult? basicResult = null;
            if (basicTurbo)
            {
                if (!admitFirstCommand(routeRead)) return false;
                basicResult = await platformModeController.SetBasicTurboModeAsync(selection.ProfileIndex, cancellationToken);
                TraceControl("performance-request", $"request={requestRevision} basic-turbo={basicResult.Succeeded} reason={basicResult.Reason}");
                if (basicResult.ConfirmedPlatform is { } confirmed)
                {
                    ConfirmPlatformSelection(confirmed);
                    if (IsLatestRequest()) ApplyLivePlatformSelection(confirmed);
                }
                if (!basicResult.Succeeded)
                {
                    if (IsLatestRequest()) StatusMessage = basicResult.Reason;
                    return false;
                }
                // The base command can preserve either firmware Turbo strategy. Use
                // its actual mode for the saved Boost/frequency policy, and do not
                // turn a base-card click into a subsequent strategy write.
                selection = basicResult.ConfirmedPlatform ??
                    await platformModeController.ReadPlatformModeAsync(cancellationToken) ?? selection;
                if (selection.Mode is not (PlatformMode.TurboQuiet or PlatformMode.TurboHigh))
                {
                    if (IsLatestRequest()) StatusMessage = "基础狂暴档位未确认，未应用后续策略。";
                    return false;
                }
                ConfirmPlatformSelection(selection);
                retainedBasicTurbo = selection;
                if (IsLatestRequest()) ApplyLivePlatformSelection(selection);
                if (!IsLatestRequest() || isShuttingDown)
                {
                    // Superseded before its policy and recheck: the check stays owed for the mode it confirmed.
                    OweFrequencyCheck(selection);
                    return true;
                }
            }
            if (modeOnly)
            {
                if (basicResult is null && !admitFirstCommand(routeRead)) return false;
                var modeResult = basicResult ?? await platformModeController.SetPlatformModeAsync(selection, cancellationToken);
                TraceControl("performance-request", $"request={requestRevision} mode-result={modeResult.Succeeded} reason={modeResult.Reason}");
                if (modeResult.ConfirmedPlatform is { } confirmed)
                {
                    ConfirmPlatformSelection(confirmed);
                    if (IsLatestRequest()) ApplyLivePlatformSelection(confirmed);
                }
                if (!modeResult.Succeeded)
                {
                    await ReconcileRetainedPlatformAsync(modeResult.ConfirmedPlatform, modeResult.Reason,
                        requestRevision, cancellationToken);
                    return false;
                }
                ConfirmPlatformSelection(selection);
                modeOnlyPlatformSelection = selection;
                modeOnlyFrequencySyncOwed = null;
                if (IsLatestRequest()) StatusMessage = modeResult.Reason;
                // Runs even when superseded: the next request only compares against this
                // mode, so a cap left by the previous profile has to be removed here.
                if (frequencyLimitController is null) return true;
                var modeOnlySettlement = ShouldSyncFrequencyAfterModeOnly(previousConfirmed, selection)
                    ? await TrySettleFrequencyAsync(CreateFrequencyPolicy(selection), selection, requestRevision, cancellationToken)
                    // Neither profile sets a cap, but one this app set may still be held: its release failed for a
                    // mode confirmed before, whose owed check went with it. Without a record nothing is written.
                    : await ReleaseOwnedFrequencyAsync(cancellationToken);
                TraceControl("performance-request", $"request={requestRevision} mode-only-frequency={modeOnlySettlement.Succeeded} reason={modeOnlySettlement.Reason}");
                if (!modeOnlySettlement.Succeeded && IsLatestRequest() &&
                    FrequencyWriteGate.IsStartupRecoveryDeferral(modeOnlySettlement.Reason))
                {
                    // Reports of this mode are echoes of a verified mode-only switch and change
                    // nothing, so without this the sync would wait for the next manual switch.
                    modeOnlyFrequencySyncOwed = selection;
                }
                else if (!modeOnlySettlement.Succeeded) OweFrequencyCheck(selection);
                if (!IsLatestRequest()) return true;
                if (!modeOnlySettlement.Succeeded)
                    StatusMessage = $"{modeResult.Reason} · {modeOnlySettlement.Reason}";
                return modeOnlySettlement.Succeeded;
            }

            var schedule = CreateSchedule(selection);
            var result = await scheduleController!.ApplyAsync(
                schedule, platformAlreadySelected: basicTurbo, cancellationToken,
                retainSelectedPlatformOnFailure: basicTurbo,
                admitFirstWrite: basicTurbo ? null : admitFirstCommand);
            TraceControl("performance-request", $"request={requestRevision} schedule-result={result.Succeeded} reason={result.Reason}");
            if (!result.Succeeded)
            {
                await ReconcileRetainedPlatformAsync(result.ConfirmedPlatform ?? retainedBasicTurbo, result.Reason,
                    requestRevision, cancellationToken);
                return false;
            }
            modeOnlyPlatformSelection = null;
            modeOnlyFrequencySyncOwed = null;
            ConfirmPlatformSelection(result.Readback?.Platform ?? selection);
            var setAsideAtConfirm = Interlocked.Read(ref setAsideReportRevision);
            if (!IsLatestRequest())
            {
                // Superseded before its recheck, which stays owed for the mode it confirmed.
                OweFrequencyCheck(confirmedPlatformSelection);
                return true;
            }
            // After a failed release the cap read is the profile before's: the readback line keeps waiting for the
            // recheck below, which releases it again, and shows "未确认" if that fails too.
            UpdatePerformanceReadback(result.FrequencyReleaseFailure is null
                ? result.Readback
                : result.Readback! with { Frequency = null });
            StatusMessage = "档位已切换，正在复查 Windows 频率策略…";
            var frequencySettlement = await SettleFrequencyAfterPlatformSwitchAsync(
                schedule.Frequency, confirmedPlatformSelection, requestRevision, cancellationToken, setAsideAtConfirm);
            TraceControl("performance-request", $"request={requestRevision} frequency-settlement={frequencySettlement.Succeeded} reason={frequencySettlement.Reason}");
            if (!frequencySettlement.Succeeded) OweFrequencyCheck(confirmedPlatformSelection);
            if (!IsLatestRequest()) return true;
            var saved = SavePerformanceProfile(selection);
            var outcome = frequencySettlement.Succeeded
                ? frequencySettlement.Reason
                : $"{result.Reason} · {frequencySettlement.Reason}";
            // A failed check is said as it is; a save that failed too goes in front of it, so neither hides the other.
            StatusMessage = saved ? outcome
                : frequencySettlement.Succeeded ? PerformanceSaveFailedMessage
                : $"{SettingsNotSavedPrefix} · {outcome}";
            return frequencySettlement.Succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            TraceControl("performance-request", $"request={requestRevision} exception={exception.GetType().Name}: {exception.Message}");
            if (retainedBasicTurbo is not null)
            {
                // The basic mode was already confirmed, so an unrelated policy read
                // failure must not leave the previous profile's frequency cap behind.
                await ReconcileRetainedPlatformAsync(retainedBasicTurbo,
                    $"已保留当前整机档位，后续策略未完全应用：{exception.Message}",
                    requestRevision, cancellationToken);
                return false;
            }
            if (IsLatestRequest()) StatusMessage = $"整机档位切换异常 · {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// Starting or stopping the charge limit takes several seconds: every start carries the limit on, and a
    /// power change pauses or resumes it. A click in that time used to be refused; it now waits, outside the
    /// performance gate, and then runs. A newer click or exit ends the wait, and so do a power change and the
    /// click's one-minute deadline. An old session that still owes its recovery is not waited out:
    /// preparation recovers it first, as before.
    /// </summary>
    private async Task<ChargeWaitOutcome> WaitForChargeOperationAsync(
        PlatformModeSelection selection,
        bool basicTurbo,
        long requestRevision,
        long powerAtClick,
        ClickDeadline deadline,
        CancellationToken cancellationToken)
    {
        var charge = Experiments.Charge;
        bool IsLatestRequest() => requestRevision == Volatile.Read(ref platformRequestRevision);
        TraceControl("performance-request", $"request={requestRevision} charge-wait begin");
        if (IsLatestRequest())
            StatusMessage = $"限充正在启动或切换，完成后切换到{PlatformSelectionTitle(selection, basicTurbo)}…";
        var started = Environment.TickCount64;
        var outcome = ChargeWaitOutcome.Ready;
        while (charge.IsBusy && !charge.RecoveryPending)
        {
            if (isShuttingDown || !IsLatestRequest()) outcome = ChargeWaitOutcome.Superseded;
            else if (Volatile.Read(ref powerSourceRevision) != powerAtClick) outcome = ChargeWaitOutcome.PowerChanged;
            else if (deadline.Expired) outcome = ChargeWaitOutcome.TimedOut;
            if (outcome is not ChargeWaitOutcome.Ready) break;
            await WaitUnlessSupersededAsync(ChargeWaitPoll, requestRevision, cancellationToken);
            deadline.Polled += ChargeWaitPoll;
        }
        if (outcome is ChargeWaitOutcome.Ready && (isShuttingDown || !IsLatestRequest()))
            outcome = ChargeWaitOutcome.Superseded;
        TraceControl("performance-request", $"request={requestRevision} charge-wait end outcome={outcome} waitedMs={Environment.TickCount64 - started}");
        return outcome;
    }

    // Chinese source names, which the catalog translates inside status messages.
    private string PlatformSelectionTitle(PlatformModeSelection selection, bool basicTurbo) => selection.Mode switch
    {
        PlatformMode.Office => "办公模式",
        PlatformMode.Balanced => "平衡模式",
        PlatformMode.TurboQuiet or PlatformMode.TurboHigh when basicTurbo || !ShowTurboStrategies => "狂暴模式",
        PlatformMode.TurboHigh => "狂暴模式 · 高能",
        PlatformMode.TurboQuiet => "狂暴模式 · 静音",
        PlatformMode.Custom => "自定义模式",
        _ => "所选档位"
    };

    private async Task ReconcileRetainedPlatformAsync(PlatformModeSelection? actual, string reason,
        long requestRevision, CancellationToken cancellationToken)
    {
        if (actual is not null)
        {
            ConfirmPlatformSelection(actual);
            if (isShuttingDown) return;
            if (requestRevision == Volatile.Read(ref platformRequestRevision)) ApplyLivePlatformSelection(actual);
            // Keep the failed strategy's PL/Boost draft out of this path, while
            // removing a prior Office cap or restoring the actual mode's saved cap.
            // A check of this mode owed from before is this one: failing again owes nothing more.
            var retry = frequencyRetryOwed == actual;
            var frequencyResult = await TrySettleFrequencyAsync(
                CreateFrequencyPolicy(actual), actual, requestRevision, cancellationToken);
            if (!frequencyResult.Succeeded)
            {
                reason += $" · {frequencyResult.Reason}";
                if (retry) frequencyRetryOwed = null;
                else OweFrequencyCheck(actual);
            }
        }
        if (requestRevision == Volatile.Read(ref platformRequestRevision)) StatusMessage = reason;
    }

    /// <summary>
    /// Writes the frequency now and rechecks it afterwards, like the schedule route, so a
    /// newer click that ends the recheck wait can never skip the write itself.
    /// </summary>
    /// <param name="expected">Null for a profile without a cap of its own: only what this app holds is released.</param>
    private async Task<ControlResult> TrySettleFrequencyAsync(
        ProcessorFrequencyLimitPolicy? expected,
        PlatformModeSelection? settledMode,
        long requestRevision,
        CancellationToken cancellationToken)
    {
        var setAsideAtStart = Interlocked.Read(ref setAsideReportRevision);
        try
        {
            if (frequencyLimitController is not null && expected is null)
            {
                var released = await frequencyLimitController.ReleaseOwnedAsync(cancellationToken);
                if (!released.Succeeded) return released;
            }
            else if (frequencyLimitController is not null &&
                await frequencyLimitController.ReadAsync(cancellationToken) != expected)
            {
                var written = await frequencyLimitController.ApplyAsync(expected!, cancellationToken);
                if (!written.Succeeded) return written;
            }
            return await SettleFrequencyAfterPlatformSwitchAsync(expected, settledMode, requestRevision, cancellationToken,
                setAsideAtStart);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ControlResult.Rejected($"频率策略同步失败：{exception.Message}");
        }
    }

    private async Task<ControlResult> ReleaseOwnedFrequencyAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await frequencyLimitController!.ReleaseOwnedAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ControlResult.Rejected($"频率策略同步失败：{exception.Message}");
        }
    }

    /// <summary>
    /// A mode-only switch still must not leave a cap this app applied for the previous
    /// profile. Without a saved setting on either side it only releases what this app holds,
    /// so an unknown or externally set Windows value is never replaced by a default.
    /// </summary>
    private bool ShouldSyncFrequencyAfterModeOnly(PlatformModeSelection? previous, PlatformModeSelection target) =>
        frequencyLimitController is not null &&
        (CreateFrequencyPolicy(target) is not null ||
         previous is not null && previous != target && CreateFrequencyPolicy(previous) is not null);

    private void ConfirmPlatformSelection(PlatformModeSelection selection)
    {
        // Reports set aside from here on came after this confirmation, even when it confirms the mode shown.
        Interlocked.Exchange(ref confirmationSetAsideCount, Interlocked.Read(ref setAsideReportRevision));
        if (confirmedPlatformSelection == selection) return;
        NoteAmdTestConditionChange();
        confirmedPlatformSelection = selection;
        // A check owed for the mode left behind no longer applies: a change back is checked as a change.
        if (frequencyRetryOwed is not null && frequencyRetryOwed != selection) frequencyRetryOwed = null;
        OnPropertyChanged(nameof(ConfirmedPlatformSelection));
    }

    // Only for the mode confirmed now, so a late or stale caller cannot replace or outlive the current one.
    private void OweFrequencyCheck(PlatformModeSelection? mode)
    {
        if (mode is not null && !isShuttingDown && confirmedPlatformSelection == mode) frequencyRetryOwed = mode;
    }

    /// <summary>A failed or slow read is null, never an exception.</summary>
    private async Task<PlatformModeSelection?> ReadPlatformModeWithinAsync(TimeSpan timeout)
    {
        try
        {
            using var readTimeout = new CancellationTokenSource(timeout);
            return await platformModeController!.ReadPlatformModeAsync(readTimeout.Token);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <returns>The mode read, or null when the read failed, a newer click took over or the read was overtaken;
    /// and whether a report set aside while the read was out overtook it.</returns>
    private async Task<(PlatformModeSelection? Mode, bool Overtaken)> RestorePlatformPresentationAsync(
        long requestRevision, PlatformModeSelection fallback)
    {
        var setAsideBefore = Interlocked.Read(ref setAsideReportRevision);
        // A failed read must not keep the optimistic target displayed as confirmed.
        var live = await ReadPlatformModeWithinAsync(TimeSpan.FromSeconds(2));
        if (requestRevision != Volatile.Read(ref platformRequestRevision)) return (null, false);
        // Such a report is newer than the read, which confirms nothing then. The caller observes the mode again.
        if (SetAsideSince(setAsideBefore) is not null)
        {
            ApplyLivePlatformSelection(confirmedPlatformSelection ?? fallback);
            return (null, true);
        }
        var actual = live ?? confirmedPlatformSelection ?? fallback;
        if (live is not null) ConfirmPlatformSelection(actual);
        ApplyLivePlatformSelection(actual);
        if (live is null) StatusMessage = $"{StatusMessage} · 实际档位暂时无法回读，已恢复上次显示。";
        return (live, false);
    }

    /// <param name="resynchronize">
    /// Start-up or resume: the frequency must be brought in line even though the mode itself
    /// may not have changed. Without it, a report of the mode already shown is only an echo.
    /// </param>
    public async Task<bool> ObservePlatformModeAsync(
        PlatformModeSelection selection,
        CancellationToken cancellationToken,
        bool resynchronize = false)
    {
        var observed = await ObservePlatformModeCoreAsync(selection, cancellationToken, resynchronize);
        // A report that changed the profile on screen without reading the frequency still ends with a value. A
        // switch under way does that itself when it ends, and a check still pending reads when it ends.
        if (!isApplyingPlatformMode) await SettleFrequencyReadbackAsync();
        return observed;
    }

    private async Task<bool> ObservePlatformModeCoreAsync(
        PlatformModeSelection selection,
        CancellationToken cancellationToken,
        bool resynchronize)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!isShuttingDown) Interlocked.Increment(ref platformReportRevision);
        if (isShuttingDown || isApplyingPlatformMode || isApplyingPerformancePolicy)
        {
            if (!isShuttingDown)
            {
                // Set aside: the report first, then its count, so whoever sees the count sees it or a newer one.
                Volatile.Write(ref lastSetAsideReport, selection);
                var count = Interlocked.Increment(ref setAsideReportRevision);
                lock (setAsideLogSync)
                {
                    setAsideLog.Enqueue((count, selection));
                    while (setAsideLog.Count > SetAsideLogLimit) setAsideLog.Dequeue();
                }
            }
            return false;
        }
        // A pending check of this mode that a newer click or report cut short ends without checking, and owes
        // the check while the mode is still confirmed. Wait for that and look again, rather than join it. When
        // something newer happened meanwhile, this report is out of date and the newer one decides.
        if (pendingFrequencyObservation == selection && pendingFrequencyObservationResult is { } stale &&
            pendingFrequencyObservationRevision != Volatile.Read(ref platformObservationRevision))
        {
            var seen = Volatile.Read(ref platformObservationRevision);
            await stale.Task;
            if (seen != Volatile.Read(ref platformObservationRevision)) return false;
            return await ObservePlatformModeAsync(selection, cancellationToken, resynchronize);
        }
        var modeChanged = confirmedPlatformSelection != selection;
        var owedSync = modeOnlyFrequencySyncOwed == selection;
        var retryOwed = frequencyRetryOwed == selection;

        if (modeOnlyPlatformSelection is { } modeOnly)
        {
            if (modeOnly == selection && !owedSync && !retryOwed)
            {
                // Status echoes/reconnects must not turn a verified mode-only
                // request into an unsolicited application of old/default limits.
                ConfirmPlatformSelection(selection);
                ApplyLivePlatformSelection(selection);
                return true;
            }
            if (modeOnly != selection)
            {
                // A genuinely different externally selected mode follows the existing
                // per-profile frequency reconciliation path.
                modeOnlyPlatformSelection = null;
                modeOnlyFrequencySyncOwed = null;
            }
            // Otherwise the switch's own sync was deferred by the start-up recovery: do it now,
            // like the switch would have, and treat it as the mode change it was.
        }

        // Repeated notifications for the same mode share the existing settle window. The pending one
        // does the full check, and a resync waits for its real outcome, so a start-up retry is not
        // ended by a sync that fails.
        if (pendingFrequencyObservation == selection)
        {
            if (!resynchronize) return true;
            return pendingFrequencyObservationResult is { } pending ? await pending.Task : true;
        }

        // Opening a drawer asks the OEM for its status, and the answer reports the mode already shown.
        // Such an echo starts no check, which could even write. A check belongs to a real mode change,
        // a start-up or resume sync, and a check of this mode owed after a failure or an overwrite.
        if (!modeChanged && !resynchronize && !owedSync && !retryOwed)
        {
            ApplyLivePlatformSelection(selection);
            return true;
        }

        // The check below covers a retry owed for this mode; one owed for another mode no longer applies.
        frequencyRetryOwed = null;
        var observationRevision = Interlocked.Increment(ref platformObservationRevision);
        var previousMode = confirmedPlatformSelection;
        ConfirmPlatformSelection(selection);
        ApplyLivePlatformSelection(selection);
        if (frequencyLimitController is null)
        {
            StatusMessage = "已同步显示当前 OEM 档位；未向硬件追加写入。";
            return true;
        }

        pendingFrequencyObservation = selection;
        pendingFrequencyObservationRevision = observationRevision;
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingFrequencyObservationResult = result;
        var outcome = false;
        var trigger = resynchronize ? "resync" : retryOwed ? "retry" : owedSync ? "deferred-sync" : "report";
        try
        {
            outcome = await ObserveFrequencyAsync(selection, observationRevision, isRetry: retryOwed, cancellationToken,
                trigger, previousMode);
            return outcome;
        }
        finally
        {
            // Cleared before the result is set, so a report waiting on it finds this check gone.
            if (pendingFrequencyObservationRevision == observationRevision)
            {
                pendingFrequencyObservation = null;
                pendingFrequencyObservationResult = null;
            }
            result.TrySetResult(outcome);
        }
    }

    /// <param name="isRetry">The check retries one owed after a failure. Failing again owes nothing more,
    /// so reports of the mode cannot keep writing; the next switch or resync checks it again.</param>
    /// <param name="trigger">What started the check, and <paramref name="previousMode"/> the mode confirmed before:
    /// both for the one log line a change or a failure leaves.</param>
    private async Task<bool> ObserveFrequencyAsync(
        PlatformModeSelection selection,
        long observationRevision,
        bool isRetry,
        CancellationToken cancellationToken,
        string trigger = "report",
        PlatformModeSelection? previousMode = null)
    {
        var gateHeld = false;
        ProcessorFrequencyLimitPolicy? target = null;
        void LogSync(string result, string detail = "") => TraceControl("frequency-sync",
            $"trigger={trigger} previous={ModeText(previousMode)} actual={ModeText(selection)} " +
            $"target=({FrequencyTargetText(target ?? CreateFrequencyPolicy(selection))}) result={result}" +
            (detail.Length == 0 ? "" : $" detail={detail}"));
        // A failure is retried once. Only the start-up deferral of a mode-only switch keeps its own
        // retry for every report; once the write is refused for another reason, it gets the single one.
        void OweRetry(string reason)
        {
            if (modeOnlyFrequencySyncOwed == selection && !FrequencyWriteGate.IsStartupRecoveryDeferral(reason))
                modeOnlyFrequencySyncOwed = null;
            if (!isRetry) OweFrequencyCheck(selection);
        }
        // A newer click or report took over before the check finished. It stays owed while the mode is still
        // the confirmed one: the next report of it does it, or the click itself when it ends without a switch.
        bool Interrupted()
        {
            if (isShuttingDown) return true;
            if (observationRevision == Volatile.Read(ref platformObservationRevision)) return false;
            OweFrequencyCheck(selection);
            return true;
        }
        try
        {
            StatusMessage = "已同步当前 OEM 档位，正在核对对应的 Windows 频率策略…";
            await verificationDelay(TimeSpan.FromSeconds(2), cancellationToken);
            await performanceTransitionGate.WaitAsync(cancellationToken);
            gateHeld = true;
            if (Interrupted()) return true;

            if (Experiments.IsDynamicEngaged)
            {
                // Its cap or an owed restore would otherwise look like a value to overwrite, and
                // the manual layer would keep that cap as the original to restore at exit.
                if (!await Experiments.PrepareDynamicForManualWriteAsync(cancellationToken))
                {
                    OweRetry("");
                    LogSync("failed", "dynamic restore pending");
                    StatusMessage = "动态频率恢复未完成，暂不同步 Windows 频率策略。";
                    return false;
                }
                if (Interrupted()) return true;
            }

            target = CreateFrequencyPolicy(selection);
            var check = await RecheckFrequencyAsync(
                target,
                Interrupted,
                delay => verificationDelay(delay, cancellationToken),
                cancellationToken);
            if (check.Outcome is FrequencyRecheckOutcome.Matched or FrequencyRecheckOutcome.Reapplied)
            {
                if (modeOnlyFrequencySyncOwed == selection) modeOnlyFrequencySyncOwed = null;
                if (frequencyRetryOwed == selection) frequencyRetryOwed = null;
            }
            switch (check.Outcome)
            {
                case FrequencyRecheckOutcome.Matched:
                    StatusMessage = "OEM 档位与对应的 Windows 频率策略已同步。";
                    return true;
                case FrequencyRecheckOutcome.Reapplied:
                    LogSync(target is null ? "released" : "reapplied");
                    StatusMessage = "检测到上一档位遗留的频率限制，已按当前 OEM 档位恢复。";
                    return true;
                case FrequencyRecheckOutcome.Failed:
                    OweRetry(check.Detail);
                    LogSync("failed", check.Detail);
                    StatusMessage = $"已同步 OEM 档位，但频率策略恢复失败：{check.Detail}";
                    return false;
                default:
                    return true;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            OweRetry(exception.Message);
            LogSync("failed", $"{exception.GetType().Name}: {exception.Message}");
            StatusMessage = $"已同步 OEM 档位，但核对频率策略时发生异常：{exception.Message}";
            return false;
        }
        finally
        {
            if (gateHeld) performanceTransitionGate.Release();
        }
    }

    private static string ModeText(PlatformModeSelection? mode) =>
        mode is null ? "unknown" : $"{mode.Mode}:{mode.ProfileIndex}";

    // The six Windows values, AC and battery for classes 0–2.
    private static string FrequencyTargetText(ProcessorFrequencyLimitPolicy? policy) => policy is null
        ? "release-own"
        : $"AC={policy.AcMaximumMhz},DC={policy.DcMaximumMhz},AC1={policy.AcClass1MaximumMhz}," +
          $"DC1={policy.DcClass1MaximumMhz},AC2={policy.AcClass2MaximumMhz},DC2={policy.DcClass2MaximumMhz}";

    public async Task<bool> SynchronizeControlSessionAsync(CancellationToken cancellationToken)
    {
        if (platformModeController is null || isApplyingPlatformMode) return false;
        var requestRevision = Volatile.Read(ref platformRequestRevision);
        try
        {
            var live = await platformModeController.ReadPlatformModeAsync(cancellationToken);
            if (live is null || isApplyingPlatformMode ||
                requestRevision != Volatile.Read(ref platformRequestRevision)) return false;
            return await ObservePlatformModeAsync(live, cancellationToken, resynchronize: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            StatusMessage = $"控制会话恢复同步失败 · {exception.Message}";
            return false;
        }
    }

    private void ApplyLivePlatformSelection(PlatformModeSelection selection)
    {
        var profileBefore = CurrentPowerLimitKey;
        ShowLivePlatformSelection(selection);
        // The frequency shown was read for the profile before; it waits for a read of its own.
        if (CurrentPowerLimitKey != profileBefore) OweFrequencyReadback();
    }

    private void ShowLivePlatformSelection(PlatformModeSelection selection)
    {
        if (selection.Mode is PlatformMode.Custom && selection.ProfileIndex is >= 1 and <= PlatformModeSelection.CustomSlotCount)
        {
            if (selectedCustomProfileIndex != selection.ProfileIndex)
                InvalidateGpuRangesForProfileChange();
            selectedCustomProfileIndex = selection.ProfileIndex;
            OnPropertyChanged(nameof(SelectedCustomProfileIndex));
        }

        if (selection.Mode is PlatformMode.TurboQuiet or PlatformMode.TurboHigh)
        {
            SelectedTurboStrategy = selection.Mode is PlatformMode.TurboHigh
                ? TurboStrategy.HighEfficiency
                : TurboStrategy.Quiet;
        }

        var basicTurbo = selection.IsBasicTurbo && selection.Mode is PlatformMode.TurboQuiet;
        if (isBasicTurboActive != basicTurbo)
        {
            isBasicTurboActive = basicTurbo;
            OnPropertyChanged(nameof(IsBasicTurboActive));
            OnPropertyChanged(nameof(CurrentFanProfileLabel));
        }

        ShowProfile(selection.Mode switch
        {
            PlatformMode.Office => "office",
            PlatformMode.Balanced => "balanced",
            PlatformMode.TurboQuiet or PlatformMode.TurboHigh => "turbo",
            PlatformMode.Custom => "custom",
            _ => selectedProfileId
        });
    }

    private PerformanceSchedule CreateSchedule(PlatformModeSelection selection)
    {
        var key = PerformanceProfileKey(selection);
        var draft = GetPowerDraft(key);
        var boost = boostDraftsByProfile.TryGetValue(key, out var savedBoost)
            ? savedBoost
            : ProcessorBoostMode.Aggressive;
        return new(
            selection,
            // The placeholder nobody edited is not this profile's PL: the official one stays.
            CanEditPowerLimitsFor(selection) && !IsPowerPlaceholder(key)
                ? new CpuPolicy(draft.Pl1Watts, draft.Pl2Watts, null)
                : null,
            new ProcessorBoostPolicy(boost, boost),
            CreateFrequencyPolicy(key));
    }

    private ProcessorFrequencyLimitPolicy? CreateFrequencyPolicy(PlatformModeSelection selection) =>
        CreateFrequencyPolicy(PerformanceProfileKey(selection));

    private static string PerformanceProfileKey(PlatformModeSelection selection) => selection.Mode switch
    {
        PlatformMode.Office => "office:1",
        PlatformMode.Balanced => "balanced:1",
        PlatformMode.TurboQuiet => "turbo:Quiet",
        PlatformMode.TurboHigh => "turbo:HighEfficiency",
        PlatformMode.Custom => $"custom:{Math.Clamp(selection.ProfileIndex, 1, PlatformModeSelection.CustomSlotCount)}",
        _ => throw new ArgumentOutOfRangeException(nameof(selection))
    };

    /// <summary>
    /// What the profile asks of Windows. Null: it sets no cap of its own, because the cap was never switched in it or
    /// is on at "不限". Then only a cap this app still holds is released, and one set by anything else stays. A cap
    /// switched off is written as 0, as before.
    /// </summary>
    private ProcessorFrequencyLimitPolicy? CreateFrequencyPolicy(string key)
    {
        var draft = FrequencyDraftFor(key);
        if (!draft.Configured) return null;
        if (!draft.Enabled) return ProcessorFrequencyLimitPolicy.Uniform(0);
        if (draft.PerformanceMhz is not { } performance) return null;
        if (draft.Separate && draft.EfficiencyMhz is { } efficiency &&
            processorCoreClasses is { CanLimitSeparately: true } classes)
        {
            return ProcessorFrequencyLimitPolicy.ForCoreTypes(
                (uint)performance,
                (uint)efficiency,
                classes.PerformanceClass);
        }
        return ProcessorFrequencyLimitPolicy.Uniform((uint)performance);
    }

    private PlatformModeSelection CurrentPlatformSelection() => SelectedProfileId switch
    {
        "office" => new(PlatformMode.Office),
        "balanced" => new(PlatformMode.Balanced),
        "turbo" => new(SelectedTurboStrategy is TurboStrategy.HighEfficiency
            ? PlatformMode.TurboHigh
            : PlatformMode.TurboQuiet),
        "custom" => new(PlatformMode.Custom, SelectedCustomProfileIndex),
        _ => throw new InvalidOperationException($"未知性能档位：{SelectedProfileId}")
    };

    /// <summary>Ends early when a newer click arrives. Only waits end early, never hardware writes.</summary>
    private async Task WaitUnlessSupersededAsync(
        TimeSpan delay,
        long requestRevision,
        CancellationToken cancellationToken)
    {
        // Read the signal first: a request numbered after this check cancels the signal read here.
        var newerRequest = Volatile.Read(ref newerPlatformRequest);
        if (requestRevision != Volatile.Read(ref platformRequestRevision)) return;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, newerRequest.Token);
        try
        {
            await verificationDelay(delay, wait.Token);
        }
        catch (OperationCanceledException) when (
            newerRequest.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <param name="settledMode">The mode this policy belongs to. A newer click that cuts the recheck short
    /// leaves it owed, until another mode is confirmed or a check of this one succeeds.</param>
    private async Task<ControlResult> SettleFrequencyAfterPlatformSwitchAsync(
        ProcessorFrequencyLimitPolicy? expected,
        PlatformModeSelection? settledMode,
        long requestRevision,
        CancellationToken cancellationToken,
        long? setAsideSinceSwitch = null)
    {
        if (frequencyLimitController is null)
        {
            return new(true, "整机档位已应用并回读。");
        }

        // A switch made elsewhere during the wait was set aside. That profile has a cap of its own, so this one's is
        // neither written nor released any more: the click observes that profile once it ends.
        var setAsideCount = setAsideSinceSwitch ?? Interlocked.Read(ref setAsideReportRevision);
        // Any report of another profile since the switch counts, even when an echo of this one came after it: the old
        // profile's cap is then neither written nor released, and its check stays owed.
        bool Superseded() => requestRevision != Volatile.Read(ref platformRequestRevision) ||
            (settledMode is { } settled && SetAsideOtherSince(setAsideCount, settled));
        await WaitUnlessSupersededAsync(TimeSpan.FromSeconds(2), requestRevision, cancellationToken);
        (FrequencyRecheckOutcome Outcome, string Detail) check;
        try
        {
            check = await RecheckFrequencyAsync(
                expected,
                Superseded,
                delay => WaitUnlessSupersededAsync(delay, requestRevision, cancellationToken),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A read or write that throws is a failed check, which the callers owe like any other.
            return ControlResult.Rejected($"频率策略同步失败：{exception.Message}");
        }
        if (check.Outcome is FrequencyRecheckOutcome.Superseded) OweFrequencyCheck(settledMode);
        else if (check.Outcome is not FrequencyRecheckOutcome.Failed && settledMode is not null &&
                 frequencyRetryOwed == settledMode)
            frequencyRetryOwed = null;
        return check.Outcome switch
        {
            // Cut short by another profile's report rather than a click: the click observes the mode once it ends.
            FrequencyRecheckOutcome.Superseded => new(true, requestRevision == Volatile.Read(ref platformRequestRevision)
                ? OtherProfileReportedMessage
                : "已有更新的档位请求，跳过旧档位复查。"),
            FrequencyRecheckOutcome.Matched => new(true, "整机档位与 Windows 频率策略已应用，并在延迟复查后保持一致。"),
            FrequencyRecheckOutcome.Reapplied => new(true, "检测到 OEM 延迟覆盖，已重新应用 Windows 频率策略并回读确认。"),
            _ => ControlResult.Rejected($"检测到 OEM 延迟覆盖，但恢复失败：{check.Detail}")
        };
    }

    private enum FrequencyRecheckOutcome { Superseded, Matched, Reapplied, Failed }

    /// <summary>
    /// The one recheck after any mode change: compare, rewrite if something overwrote the
    /// value, wait, then confirm. A rewrite only counts once a readback confirms it.
    /// A profile without a cap of its own (null) has nothing to compare: what this app still holds is released,
    /// and a value set by anything else stays.
    /// Right after a switch the readback line waits for the new profile's value. A first read that is about to be
    /// released or rewritten would show the profile before for a moment, so only a read that stays is shown;
    /// a check that fails first leaves the line "未确认".
    /// </summary>
    private async Task<(FrequencyRecheckOutcome Outcome, string Detail)> RecheckFrequencyAsync(
        ProcessorFrequencyLimitPolicy? expected,
        Func<bool> isSuperseded,
        Func<TimeSpan, Task> wait,
        CancellationToken cancellationToken)
    {
        try
        {
            var check = await RecheckFrequencyOnceAsync(expected, isSuperseded, wait, cancellationToken);
            if (check.Outcome is FrequencyRecheckOutcome.Failed) ShowFrequencyReadbackUnconfirmedIfOwed();
            return check;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowFrequencyReadbackUnconfirmedIfOwed();
            throw;
        }
    }

    private async Task<(FrequencyRecheckOutcome Outcome, string Detail)> RecheckFrequencyOnceAsync(
        ProcessorFrequencyLimitPolicy? expected,
        Func<bool> isSuperseded,
        Func<TimeSpan, Task> wait,
        CancellationToken cancellationToken)
    {
        if (isSuperseded()) return (FrequencyRecheckOutcome.Superseded, "");
        var settled = await frequencyLimitController!.ReadAsync(cancellationToken);
        if (isSuperseded()) return (FrequencyRecheckOutcome.Superseded, "");
        if (!frequencyReadbackOwed || settled == expected) ShowFrequencyReadback(settled);
        if (expected is null)
        {
            var released = await frequencyLimitController.ReleaseOwnedAsync(cancellationToken);
            if (!released.Succeeded) return (FrequencyRecheckOutcome.Failed, released.Reason);
            var after = await frequencyLimitController.ReadAsync(cancellationToken);
            if (isSuperseded()) return (FrequencyRecheckOutcome.Superseded, "");
            ShowFrequencyReadback(after);
            return (after == settled ? FrequencyRecheckOutcome.Matched : FrequencyRecheckOutcome.Reapplied, "");
        }
        if (settled == expected) return (FrequencyRecheckOutcome.Matched, "");

        var reapplied = await frequencyLimitController.ApplyAsync(expected, cancellationToken);
        if (!reapplied.Succeeded) return (FrequencyRecheckOutcome.Failed, reapplied.Reason);

        await wait(TimeSpan.FromSeconds(1));
        if (isSuperseded()) return (FrequencyRecheckOutcome.Superseded, "");
        var confirmed = await frequencyLimitController.ReadAsync(cancellationToken);
        if (isSuperseded()) return (FrequencyRecheckOutcome.Superseded, "");
        ShowFrequencyReadback(confirmed);
        return confirmed == expected
            ? (FrequencyRecheckOutcome.Reapplied, "")
            : (FrequencyRecheckOutcome.Failed,
                $"频率仍被覆盖：期望 {FormatFrequencyReadback(expected)}，实际 {FormatFrequencyReadback(confirmed)}");
    }
}
