using System.Diagnostics;
using System.Globalization;
using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.Discovery;

namespace RevoHelper.Hardware.Windows.CpuPower;

/// <summary>Opens the two signed AMD modules on demand. Only these two fixed resources are ever loaded.</summary>
public interface IAmdCurveModules
{
    IPawnIoModule OpenSmu();

    IPawnIoModule OpenSmn();
}

public sealed class SignedAmdCurveModules : IAmdCurveModules
{
    public IPawnIoModule OpenSmu() => WindowsPawnIoModule.LoadSignedRyzenSmuModule();

    public IPawnIoModule OpenSmn() => WindowsPawnIoModule.LoadSignedAmdFamily17Module();
}

/// <summary>
/// AMD curve Beta controller: reads the per-core curve, and on an explicit user request sends exactly one
/// all-core 0x07 request, then reads back twice. It never retries, never writes per core, never writes on its
/// own, and never treats a module "success" as proof. Ownership lasts only as long as this process.
/// </summary>
public sealed class AmdCurveController : IAmdCurveControl
{
    public static readonly TimeSpan LockTimeout = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan OperationBudget = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan ReadbackInterval = TimeSpan.FromMilliseconds(150);
    public const string ModuleDescription = "RyzenSMU/AMDFamily17 0.2.2 (LHM 0.9.6)";

    private readonly MachineIdentity machine;
    private readonly IAmdCurveModules modules;
    private readonly IPciBusLock pciLock;
    private readonly Func<ProcessorTopologySnapshot?> readWindowsTopology;
    private readonly IAmdCurveJournal journal;
    private readonly Func<TimeSpan> clock;
    private readonly Action<TimeSpan> pause;
    private readonly object gate = new();
    private AmdCurveOwnership ownership = AmdCurveOwnership.None;
    private int busy;

    public AmdCurveController(
        MachineIdentity machine,
        IAmdCurveModules modules,
        IPciBusLock pciLock,
        Func<ProcessorTopologySnapshot?> readWindowsTopology,
        IAmdCurveJournal journal,
        Guid processSessionId,
        Func<TimeSpan>? clock = null,
        Action<TimeSpan>? pause = null)
    {
        this.machine = machine ?? throw new ArgumentNullException(nameof(machine));
        this.modules = modules ?? throw new ArgumentNullException(nameof(modules));
        this.pciLock = pciLock ?? throw new ArgumentNullException(nameof(pciLock));
        this.readWindowsTopology = readWindowsTopology ?? throw new ArgumentNullException(nameof(readWindowsTopology));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        ProcessSessionId = processSessionId;
        Eligibility = AmdCurveCatalog.Evaluate(machine);
        if (clock is null)
        {
            var stopwatch = Stopwatch.StartNew();
            clock = () => stopwatch.Elapsed;
        }
        this.clock = clock;
        this.pause = pause ?? Thread.Sleep;
    }

    public AmdCurveEligibility Eligibility { get; }

    public Guid ProcessSessionId { get; }

    public bool IsBusy => Volatile.Read(ref busy) != 0;

    public AmdCurveOwnership Ownership
    {
        get
        {
            lock (gate) return ownership;
        }
    }

    /// <summary>
    /// Runs on one dedicated background thread, which holds the PCI lock and calls the driver synchronously.
    /// A second request while one runs is refused, not queued. If a driver call never returns, the task never
    /// completes and the controller stays busy: nothing is released, unloaded or started behind it.
    /// </summary>
    public Task<AmdCurveOutcome> RunAsync(AmdCurveRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return Task.FromResult(BusyOutcome(request));

        var completion = new TaskCompletionSource<AmdCurveOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var outcome = Execute(request, cancellation);
            Volatile.Write(ref busy, 0);
            completion.SetResult(outcome);
        })
        {
            IsBackground = true,
            Name = "RevoHelper AMD curve"
        };

        try
        {
            thread.Start();
        }
        catch (Exception exception) when (exception is OutOfMemoryException or ThreadStartException)
        {
            Volatile.Write(ref busy, 0);
            return Task.FromResult(new Attempt(this, request, cancellation).NotStarted(exception));
        }

        return completion.Task;
    }

    /// <summary>Synchronous form for a caller already on its own dedicated thread.</summary>
    public AmdCurveOutcome Run(AmdCurveRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return BusyOutcome(request);
        try
        {
            return Execute(request, cancellation);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }

    private AmdCurveOutcome Execute(AmdCurveRequest request, CancellationToken cancellation)
    {
        var attempt = new Attempt(this, request, cancellation);
        try
        {
            return attempt.Execute();
        }
        catch (Exception exception)
        {
            return attempt.Fault(exception);
        }
        finally
        {
            attempt.Dispose();
        }
    }

    private AmdCurveOutcome BusyOutcome(AmdCurveRequest request) => new(
        request.Kind,
        AmdCurveOutcomeKind.NotSent,
        AmdCurveStage.Busy,
        request.Kind == AmdCurveOperationKind.Apply ? request.TargetSteps : null,
        false,
        false,
        0,
        0,
        null,
        "上一项曲线操作还在进行，未重复发送。",
        null,
        Ownership,
        $"amd-co op={Op(request)} result=NotSent stage=Busy");

    private void SetOwnership(AmdCurveOwnership value)
    {
        lock (gate) ownership = value;
    }

    private static string Op(AmdCurveRequest request) =>
        request.Kind == AmdCurveOperationKind.Apply ? "apply" : "read";

    private sealed class Attempt : IDisposable
    {
        private readonly AmdCurveController owner;
        private readonly AmdCurveRequest request;
        private readonly CancellationToken cancellation;
        private readonly TimeSpan started;
        private IPawnIoModule? smu;
        private IPawnIoModule? smn;
        private AmdCurveTopology? topology;
        private uint smuVersion;
        private int codeName = -1;
        private int lastError;
        private bool writeStarted;
        private bool moduleAccepted;
        private int? baselineSteps;
        private AmdCurveJournalEntry? journalEntry;
        private string journalState = "none";
        private string detail = string.Empty;
        private AmdCurveFingerprint? fingerprint;
        private string? voided;
        private AmdCurveStage stage = AmdCurveStage.Request;

        public Attempt(AmdCurveController owner, AmdCurveRequest request, CancellationToken cancellation)
        {
            this.owner = owner;
            this.request = request;
            this.cancellation = cancellation;
            started = owner.clock();
        }

        private int Target => request.TargetSteps;

        private bool IsApply => request.Kind == AmdCurveOperationKind.Apply;

        public AmdCurveOutcome Execute()
        {
            if (IsApply && !AmdCurveRules.IsValidSteps(Target))
                return NotSent(AmdCurveStage.Request, "请求超出 −30 到 0 步，未发送。", $"target={Target}");
            var sku = owner.Eligibility.Sku;
            if (!owner.Eligibility.IsEligible || sku is null)
                return NotSent(AmdCurveStage.Identity, "未通过机型和处理器识别，未发送。", owner.Eligibility.Status.ToString());
            if (cancellation.IsCancellationRequested)
                return NotSent(AmdCurveStage.Cancelled, "操作已取消，未发送。");

            stage = AmdCurveStage.WindowsTopology;
            var windows = ReadWindowsTopology();

            var lockFailure = TryEnterLock(out var holder);
            if (lockFailure != PciBusLockFailure.None)
                return NotSent(AmdCurveStage.Lock, LockNotSentReason(lockFailure), LockProblem(lockFailure));

            AmdCurveReadSummary baseline;
            List<AmdCurveCoreValue> afterFirst;
            try
            {
                if (Preflight(sku, windows) is { } preflightFailure) return preflightFailure;

                // Ownership belongs to the hardware it was proved on. The preflight already voided it part by part;
                // this compares the whole fingerprint once more.
                fingerprint = new AmdCurveFingerprint(
                    codeName, smuVersion, topology!.FuseWord1, topology.FuseWord2, topology.Summary);
                VoidOwnershipIf(Claimed is { } claimed && claimed != fingerprint, "fingerprint");

                stage = AmdCurveStage.Baseline;
                var first = ReadRound(forward: true);
                var second = ReadRound(forward: false);
                baseline = AmdCurveReadSummary.Combine(topology.Positions, first, second);
                baselineSteps = baseline.UniformSteps;
                if (!IsApply) return CompleteRead(baseline);

                stage = AmdCurveStage.Ownership;
                var decision = AmdCurveRules.DecideApply(baseline, Target, owner.Ownership);
                owner.SetOwnership(Stamp(decision.Ownership));
                if (decision.Verdict != AmdCurveApplyVerdict.Proceed) return Blocked(decision, baseline);

                stage = AmdCurveStage.Journal;
                var entry = CreateEntry(sku, baseline);
                if (!TryRecordPending(entry))
                    return NotSent(AmdCurveStage.Journal, "无法写入本地操作记录，未发送。");
                journalEntry = entry;

                // The disk write may have taken a while and another tool may ignore the PCI lock: confirm the
                // identity, the core map and every core's value again before deciding to send.
                stage = AmdCurveStage.Baseline;
                var drift = RecheckBeforeSend(sku, baseline.UniformSteps!.Value);

                // Final checks. Nothing between them and the single request touches the driver or the disk.
                (AmdCurveStage Stage, string Reason)? stop =
                    cancellation.IsCancellationRequested ? (AmdCurveStage.Cancelled, "操作已取消，未发送。")
                    : OverBudget() ? (AmdCurveStage.Budget, "操作超出时间预算，未发送。")
                    : drift is { } changed ? changed
                    : !AmdCurveRules.IsValidSteps(Target) ? (AmdCurveStage.Request, "请求超出 −30 到 0 步，未发送。")
                    : null;
                if (stop is { } halt)
                {
                    RevertPending();
                    return NotSent(halt.Stage, halt.Reason);
                }

                owner.SetOwnership(Stamp(owner.Ownership with { PendingSteps = Target }));
                stage = AmdCurveStage.Send;
                writeStarted = true;
                moduleAccepted = TryExecute(
                    smu!,
                    AmdCurveProtocol.SendFunction,
                    AmdCurveProtocol.AllCoreRequest(Target),
                    AmdCurveProtocol.SendOutputLength,
                    out var sendOutput) && sendOutput.Length == AmdCurveProtocol.SendOutputLength;

                stage = AmdCurveStage.Readback;
                afterFirst = ReadRound(forward: true);
            }
            finally
            {
                holder.Dispose();
            }

            List<AmdCurveCoreValue>? afterSecond = null;
            string? readbackNote = null;
            var identityChanged = false;
            if (cancellation.IsCancellationRequested)
            {
                readbackNote = "已取消，停止回读";
            }
            else if (OverBudget(ReadbackInterval))
            {
                readbackNote = "超出时间预算，停止回读";
            }
            else
            {
                owner.pause(ReadbackInterval);
                var relockFailure = TryEnterLock(out var relock);
                if (relockFailure == PciBusLockFailure.None)
                {
                    try
                    {
                        if (RecheckIdentity(sku) is { } recheck)
                        {
                            readbackNote = recheck.Note;
                            identityChanged = recheck.Changed;
                        }
                        else
                        {
                            afterSecond = ReadRound(forward: false);
                        }
                    }
                    finally
                    {
                        relock.Dispose();
                    }
                }
                else
                {
                    readbackNote = $"回读中断：{LockProblem(relockFailure)}";
                }
            }

            var readback = AmdCurveReadSummary.Combine(topology!.Positions, afterFirst, afterSecond);
            var result = AmdCurveRules.ClassifyApply(Target, moduleAccepted, readback);
            if (identityChanged)
            {
                VoidOwnershipIf(true, "identity-recheck");
            }
            else
            {
                // A complete readback that contradicts the request gives the claim up for good, so the same
                // numbers set later by another tool are never taken for this program's.
                var claim = AmdCurveRules.AfterApply(result, Target, baselineSteps!.Value, readback, owner.Ownership);
                if (result != AmdCurveOutcomeKind.Verified && claim.IsEmpty) voided ??= "readback";
                owner.SetOwnership(Stamp(claim));
            }
            var matched = readback.CountMatching(Target);
            RecordOutcome(result, matched);
            stage = AmdCurveStage.Completed;
            return Outcome(result, stage, ApplyReason(result, matched, readbackNote), readback, matched);
        }

        /// <summary>
        /// After the pending record: the same code name, SMU version and core map, and one more full round in
        /// which every core still returns the approved baseline. A clear change voids ownership.
        /// </summary>
        private (AmdCurveStage, string)? RecheckBeforeSend(AmdCurveSku sku, int baselineValue)
        {
            if (RecheckIdentity(sku) is { } recheck)
            {
                detail = $"before send: {recheck.Note}";
                if (!recheck.Changed) return (AmdCurveStage.CodeName, "无法再次确认处理器识别，未发送。");
                VoidOwnershipIf(true, "identity-recheck");
                return (AmdCurveStage.CodeName, "处理器识别在操作中发生变化，未发送。");
            }

            var check = ReadRound(forward: true);
            if (cancellation.IsCancellationRequested || OverBudget()) return null;
            var unreadable = check.Count != topology!.Cores.Count || check.Any(core => core.Steps is null);
            var different = check.Where(core => core.Steps is { } value && value != baselineValue).ToList();
            if (different.Count > 0)
            {
                VoidOwnershipIf(true, "drift");
                detail = $"drift before send: {string.Join(' ', different.Take(4).Select(core => $"{core.Label}={core.Steps}"))}";
                return (AmdCurveStage.Baseline, "准备期间曲线读数发生变化，未发送。");
            }
            if (unreadable)
            {
                detail = "unreadable core before send";
                return (AmdCurveStage.Baseline, "有核心没有返回可辨认的读数，未发送。");
            }
            return null;
        }

        public AmdCurveOutcome Fault(Exception exception)
        {
            lastError = exception.HResult;
            if (!writeStarted)
            {
                if (journalEntry is not null) RevertPending();
                return NotSent(stage, "内部错误，未发送。", exception.GetType().Name);
            }

            // The request may have reached the SMU. Never resend; leave it pending for the user to read.
            var result = Target == 0 ? AmdCurveOutcomeKind.RestoreUnconfirmed : AmdCurveOutcomeKind.SendUncertain;
            owner.SetOwnership(Stamp(owner.Ownership with { PendingSteps = Target }));
            RecordOutcome(result, 0);
            detail = exception.GetType().Name;
            return Outcome(result, stage, "发送后出现内部错误，结果不明，未重发。请先读取当前值。", null, 0);
        }

        public AmdCurveOutcome NotStarted(Exception exception)
        {
            lastError = exception.HResult;
            return NotSent(AmdCurveStage.Request, "无法启动后台操作，未发送。", exception.GetType().Name);
        }

        public void Dispose()
        {
            try
            {
                smu?.Dispose();
            }
            catch (Exception)
            {
            }

            try
            {
                smn?.Dispose();
            }
            catch (Exception)
            {
            }
        }

        private AmdCurveOutcome? Preflight(AmdCurveSku sku, ProcessorTopologySnapshot? windows)
        {
            // Logs carry the module's fixed code only: its message can name local paths.
            stage = AmdCurveStage.Module;
            smu = owner.modules.OpenSmu();
            if (!smu.IsAvailable)
                return NotSent(AmdCurveStage.Module, "无法加载 PawnIO 的 RyzenSMU 模块，未发送。", smu.AvailabilityCode);

            // Each part of the identity that is read and differs from the one a claim was proved on voids the claim
            // right away, whatever stops this operation next and whatever later reads fail. A part that cannot be
            // read proves nothing either way.
            stage = AmdCurveStage.CodeName;
            var expected = AmdCurveProtocol.ExpectedCodeName(sku.Platform);
            var codeNameRead = TryReadCodeName(out codeName);
            if (codeNameRead) VoidOwnershipIf(Claimed is { } byCodeName && byCodeName.CodeName != codeName, "fingerprint/code-name");
            if (!codeNameRead || codeName != expected)
                return NotSent(AmdCurveStage.CodeName, "驱动识别的处理器与型号不符，未发送。",
                    codeName < 0 ? "codename unreadable" : $"expected={expected}");

            stage = AmdCurveStage.SmuVersion;
            if (!TryReadSmuVersion(out smuVersion))
                return NotSent(AmdCurveStage.SmuVersion, "处理器固件版本无效，未发送。");
            VoidOwnershipIf(Claimed is { } byVersion && byVersion.SmuVersion != smuVersion, "fingerprint/smu-version");

            stage = AmdCurveStage.Module;
            smn = owner.modules.OpenSmn();
            if (!smn.IsAvailable)
                return NotSent(AmdCurveStage.Module, "无法加载 PawnIO 的 AMDFamily17 模块，未发送。", smn.AvailabilityCode);

            stage = AmdCurveStage.Topology;
            if (!TryReadTopology(sku, out topology, out var problem) || topology is null)
                return NotSent(AmdCurveStage.Topology, "无法确认核心映射，未发送。", problem);
            VoidOwnershipIf(Claimed is { } byMap &&
                (byMap.FuseWord1 != topology.FuseWord1 || byMap.FuseWord2 != topology.FuseWord2 || byMap.CoreMap != topology.Summary),
                "fingerprint/core-map");
            var conflict = topology.Validate(sku, windows, owner.machine.ProcessorCoreCount);
            if (conflict is not null)
                return NotSent(AmdCurveStage.Topology, "核心映射与处理器型号或 Windows 不符，未发送。", conflict);
            return null;
        }

        private AmdCurveOutcome CompleteRead(AmdCurveReadSummary reading)
        {
            owner.SetOwnership(Stamp(AmdCurveRules.AfterRead(reading, owner.Ownership)));
            stage = AmdCurveStage.Completed;
            if (!reading.IsComplete)
                return Outcome(AmdCurveOutcomeKind.ReadIncomplete, stage,
                    FormattableString.Invariant($"{reading.ConsistentCores}/{reading.TotalCores} 核返回可辨认且两轮一致的读数，结果未确认。"), reading, 0);
            return reading.UniformSteps is { } steps
                ? Outcome(AmdCurveOutcomeKind.ReadCompleted, stage,
                    FormattableString.Invariant($"{reading.TotalCores}/{reading.TotalCores} 核返回 {AmdCurveRules.FormatSteps(steps)} 步。"), reading, reading.TotalCores)
                : Outcome(AmdCurveOutcomeKind.ReadCompleted, stage, "各核心返回的值不同（逐核设置）。", reading, 0);
        }

        private AmdCurveOutcome Blocked(AmdCurveApplyDecision decision, AmdCurveReadSummary baseline)
        {
            var stopsRestore = Target == 0 && decision.Verdict is
                AmdCurveApplyVerdict.ExternalChange or AmdCurveApplyVerdict.ExternalCurve or AmdCurveApplyVerdict.PerCoreCurve;
            var exitStage = decision.Verdict switch
            {
                AmdCurveApplyVerdict.AlreadyAtTarget => AmdCurveStage.AlreadyAtTarget,
                AmdCurveApplyVerdict.BaselineUnreadable => AmdCurveStage.Baseline,
                _ => AmdCurveStage.Ownership
            };
            var matched = decision.Verdict == AmdCurveApplyVerdict.AlreadyAtTarget ? baseline.TotalCores : 0;
            return Outcome(
                stopsRestore ? AmdCurveOutcomeKind.RestoreUnconfirmed : AmdCurveOutcomeKind.NotSent,
                exitStage,
                stopsRestore ? "无法确认曲线由本程序设置，归零未发送。请完整重启后再读取，并检查 BIOS 或其他调校工具。" : decision.Reason,
                baseline,
                matched);
        }

        private string ApplyReason(AmdCurveOutcomeKind result, int matched, string? readbackNote)
        {
            var total = topology?.Cores.Count ?? 0;
            if (!string.IsNullOrEmpty(readbackNote)) detail = readbackNote;
            return result switch
            {
                AmdCurveOutcomeKind.Verified => Target == 0
                    ? FormattableString.Invariant($"已核对零偏移：{total}/{total} 核两轮均返回 0 步。不代表已恢复 BIOS 原来的曲线。")
                    : FormattableString.Invariant($"已核对：{total}/{total} 核两轮均返回 {AmdCurveRules.FormatSteps(Target)} 步。只确认处理器返回的步数，不代表实际降压或稳定。"),
                AmdCurveOutcomeKind.RestoreUnconfirmed => moduleAccepted
                    ? FormattableString.Invariant($"已请求零偏移，但只有 {matched}/{total} 核两轮返回 0 步，恢复未确认。未自动重试。")
                    : FormattableString.Invariant($"零偏移请求的发送结果不明，{matched}/{total} 核两轮返回 0 步，恢复未确认。未重发。"),
                AmdCurveOutcomeKind.SendUncertain =>
                    FormattableString.Invariant($"发送结果不明：{matched}/{total} 核两轮返回 {AmdCurveRules.FormatSteps(Target)} 步。未重发，请先读取当前值。"),
                _ => FormattableString.Invariant($"已接收，未核对：{matched}/{total} 核两轮返回 {AmdCurveRules.FormatSteps(Target)} 步。未重发，请先读取当前值。")
            };
        }

        private AmdCurveOutcome NotSent(AmdCurveStage exitStage, string reason, string? why = null)
        {
            stage = exitStage;
            if (!string.IsNullOrEmpty(why)) detail = why;
            return Outcome(AmdCurveOutcomeKind.NotSent, exitStage, reason, null, 0);
        }

        private AmdCurveOutcome Outcome(
            AmdCurveOutcomeKind result,
            AmdCurveStage exitStage,
            string reason,
            AmdCurveReadSummary? reading,
            int matched)
        {
            var total = topology?.Cores.Count ?? 0;
            return new AmdCurveOutcome(
                request.Kind,
                result,
                exitStage,
                IsApply ? Target : null,
                writeStarted,
                moduleAccepted,
                matched,
                total,
                baselineSteps,
                reason,
                reading,
                owner.Ownership,
                Diagnostics(result, exitStage, matched, total, reading));
        }

        private string Diagnostics(
            AmdCurveOutcomeKind result,
            AmdCurveStage exitStage,
            int matched,
            int total,
            AmdCurveReadSummary? reading)
        {
            var cpu = owner.machine.Cpu;
            var sku = owner.Eligibility.Sku;
            var elapsed = (owner.clock() - started).TotalMilliseconds;
            var abnormal = reading?.ProblemSummary() ?? string.Empty;
            var parts = new[]
            {
                FormattableString.Invariant($"amd-co op={Op(request)} target={(IsApply ? Target.ToString(CultureInfo.InvariantCulture) : "-")}"),
                FormattableString.Invariant($"result={result} stage={exitStage} sku={sku?.Name ?? "-"}"),
                FormattableString.Invariant($"fms={cpu.Family:X2}h/{cpu.Model:X2}h/{cpu.Stepping} pkg={(cpu.PackageType?.ToString(CultureInfo.InvariantCulture) ?? "?")}"),
                FormattableString.Invariant($"codename={codeName} smu={(smuVersion == 0 ? "-" : AmdCurveProtocol.FormatSmuVersion(smuVersion))}"),
                FormattableString.Invariant($"module={ModuleDescription} cores={total} map={topology?.Summary ?? "-"}"),
                FormattableString.Invariant($"baseline={(baselineSteps?.ToString(CultureInfo.InvariantCulture) ?? "-")}"),
                FormattableString.Invariant($"write={(writeStarted ? "started" : "no")} accepted={(moduleAccepted ? "yes" : "no")}"),
                FormattableString.Invariant($"matched={matched}/{total} elapsed={elapsed:0}ms err={lastError} journal={journalState}"),
                abnormal.Length == 0 ? string.Empty : $"abnormal={abnormal}",
                voided is null ? string.Empty : $"ownership-void={voided}",
                detail.Length == 0 ? string.Empty : $"detail={detail.ReplaceLineEndings(" ")}"
            };
            return string.Join(' ', parts.Where(part => part.Length > 0));
        }

        private AmdCurveJournalEntry CreateEntry(AmdCurveSku sku, AmdCurveReadSummary baseline)
        {
            return new AmdCurveJournalEntry(
                Guid.NewGuid(),
                owner.ProcessSessionId,
                sku.Name,
                sku.Platform.ToString(),
                AmdCurveJournalEntry.SignatureOf(owner.machine.Cpu),
                AmdCurveProtocol.FormatSmuVersion(smuVersion),
                owner.machine.BiosVersion ?? string.Empty,
                topology!.Summary,
                baseline.UniformSteps == 0,
                baseline.UniformSteps ?? 0,
                Target,
                DateTimeOffset.UtcNow);
        }

        private bool TryRecordPending(AmdCurveJournalEntry entry)
        {
            try
            {
                var recorded = owner.journal.TryRecordPending(entry);
                journalState = recorded ? "pending" : "pending-failed";
                return recorded;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                journalState = "pending-failed";
                return false;
            }
        }

        private void RevertPending()
        {
            if (journalEntry is null) return;
            try
            {
                journalState = owner.journal.TryRevertPending(journalEntry) ? "reverted" : "revert-failed";
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                journalState = "revert-failed";
            }
        }

        private void RecordOutcome(AmdCurveOutcomeKind result, int matched)
        {
            if (journalEntry is null) return;
            var state = result switch
            {
                AmdCurveOutcomeKind.Verified => AmdCurveJournalState.Verified,
                AmdCurveOutcomeKind.RestoreUnconfirmed => AmdCurveJournalState.RestoreUnconfirmed,
                AmdCurveOutcomeKind.SendUncertain => AmdCurveJournalState.Uncertain,
                _ => AmdCurveJournalState.Unverified
            };
            try
            {
                journalState = owner.journal.TryRecordOutcome(journalEntry, state, matched, topology?.Cores.Count ?? 0)
                    ? state.ToString().ToLowerInvariant()
                    : "update-failed";
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                journalState = "update-failed";
            }
        }

        private ProcessorTopologySnapshot? ReadWindowsTopology()
        {
            try
            {
                return owner.readWindowsTopology();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return null;
            }
        }

        private PciBusLockFailure TryEnterLock(out IDisposable holder)
        {
            PciBusLockFailure failure;
            IDisposable? acquired;
            try
            {
                failure = owner.pciLock.TryEnter(LockTimeout, out acquired);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                lastError = exception.HResult;
                failure = PciBusLockFailure.Unavailable;
                acquired = null;
            }

            if (failure == PciBusLockFailure.None && acquired is not null)
            {
                holder = acquired;
                return PciBusLockFailure.None;
            }

            holder = NoLock.Instance;
            return failure == PciBusLockFailure.None ? PciBusLockFailure.Unavailable : failure;
        }

        /// <summary>Neutral wording; callers say whether anything was sent.</summary>
        private static string LockProblem(PciBusLockFailure failure) => failure switch
        {
            PciBusLockFailure.Timeout => "其他硬件工具正在使用 PCI 总线",
            PciBusLockFailure.Abandoned => "PCI 总线锁曾被异常释放",
            _ => "无法取得 PCI 总线锁"
        };

        private static string LockNotSentReason(PciBusLockFailure failure) => failure switch
        {
            PciBusLockFailure.Timeout => "其他硬件工具正在使用 PCI 总线，未发送。请稍后再试。",
            PciBusLockFailure.Abandoned => "PCI 总线锁曾被异常释放，为安全起见放弃了本次操作，未发送。",
            _ => "无法取得 PCI 总线锁，未发送。"
        };

        private AmdCurveOwnership Stamp(AmdCurveOwnership value) =>
            value.VerifiedSteps is null && value.PendingSteps is null
                ? AmdCurveOwnership.None
                : value with { Fingerprint = fingerprint };

        /// <summary>The hardware the current claim was proved on, if anything is claimed.</summary>
        private AmdCurveFingerprint? Claimed => owner.Ownership.Fingerprint;

        private void VoidOwnershipIf(bool differs, string what)
        {
            if (!differs) return;
            owner.SetOwnership(AmdCurveOwnership.None);
            voided ??= what;
        }

        /// <summary>
        /// Code name, SMU version and core map read again. Changed is true only when a value was read and differs;
        /// a failed read only means the identity could not be confirmed.
        /// </summary>
        private (string Note, bool Changed)? RecheckIdentity(AmdCurveSku sku)
        {
            if (!TryReadCodeName(out var codeNameNow)) return ("无法再次读取模块代号", false);
            if (codeNameNow != codeName) return ("模块代号变化", true);
            if (!TryReadSmuVersion(out var versionNow)) return ("无法再次读取 SMU 版本", false);
            if (versionNow != smuVersion) return ("SMU 版本变化", true);
            if (!TryReadTopology(sku, out var map, out _) || map is null) return ("无法再次读取核心映射", false);
            if (!map.SameAs(topology!)) return ("核心映射变化", true);
            return null;
        }

        private List<AmdCurveCoreValue> ReadRound(bool forward)
        {
            var cores = forward ? topology!.Cores : topology!.Cores.Reverse().ToList();
            var values = new List<AmdCurveCoreValue>(cores.Count);
            foreach (var core in cores)
            {
                if (cancellation.IsCancellationRequested || OverBudget()) break;
                values.Add(ReadCore(core));
            }
            return values;
        }

        private AmdCurveCoreValue ReadCore(AmdCurveCorePosition core)
        {
            var selector = core.Selector;
            if (!TryExecute(
                    smu!,
                    AmdCurveProtocol.SendFunction,
                    AmdCurveProtocol.CoreReadRequest(selector),
                    AmdCurveProtocol.SendOutputLength,
                    out var output) ||
                output.Length != AmdCurveProtocol.SendOutputLength)
            {
                return new(core.Ccd, core.Slot, null, AmdCurveProtocol.Describe(AmdCurveReadProblem.CallFailed));
            }

            var problem = AmdCurveProtocol.DecodeCoreReading(output[0], selector, out var steps);
            return problem == AmdCurveReadProblem.None
                ? new(core.Ccd, core.Slot, steps)
                : new(core.Ccd, core.Slot, null, AmdCurveProtocol.Describe(problem));
        }

        private bool TryReadCodeName(out int value)
        {
            value = -1;
            if (!TryExecute(smu!, AmdCurveProtocol.CodeNameFunction, [], 1, out var output) || output.Length != 1) return false;
            if (output[0] > 255) return false;
            value = (int)output[0];
            return true;
        }

        private bool TryReadSmuVersion(out uint version)
        {
            version = 0;
            return TryExecute(smu!, AmdCurveProtocol.SmuVersionFunction, [], 1, out var output) &&
                output.Length == 1 &&
                AmdCurveProtocol.TryValidateSmuVersion(output[0], out version);
        }

        private bool TryReadTopology(AmdCurveSku sku, out AmdCurveTopology? map, out string problem)
        {
            map = null;
            if (!TryReadSmn(AmdCurveProtocol.CcdFuseWord1, out var fuse1) ||
                !TryReadSmn(AmdCurveProtocol.CcdFuseWord2, out var fuse2))
            {
                problem = "CCD 熔丝信息读取失败";
                return false;
            }

            return AmdCurveTopology.TryDecode(
                fuse1,
                fuse2,
                ccd => TryReadSmn(AmdCurveProtocol.CoreDisableAddress(sku.Platform, ccd), out var word) ? word : null,
                out map,
                out problem);
        }

        private bool TryReadSmn(uint address, out uint value)
        {
            value = 0;
            if (!TryExecute(smn!, AmdCurveProtocol.ReadSmnFunction, [address], 1, out var output) ||
                output.Length != 1 ||
                (output[0] >> 32) != 0)
                return false;
            value = (uint)output[0];
            return true;
        }

        private bool TryExecute(IPawnIoModule module, string function, ulong[] input, int outputLength, out ulong[] output)
        {
            try
            {
                if (module.TryExecute(function, input, outputLength, out output)) return true;
                if (module.LastErrorCode != 0) lastError = module.LastErrorCode;
                return false;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                lastError = exception.HResult;
                output = [];
                return false;
            }
        }

        private bool OverBudget(TimeSpan reserve = default) =>
            owner.clock() - started + reserve > OperationBudget;
    }

    private sealed class NoLock : IDisposable
    {
        public static NoLock Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
