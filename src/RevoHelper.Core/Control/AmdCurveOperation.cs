using RevoHelper.Core.Hardware;

namespace RevoHelper.Core.Control;

public enum AmdCurveOperationKind
{
    Read,
    Apply
}

/// <summary>The only two things the curve card can ask for: read the current value, or apply one all-core step count.</summary>
public sealed record AmdCurveRequest(AmdCurveOperationKind Kind, int TargetSteps)
{
    public static AmdCurveRequest Read() => new(AmdCurveOperationKind.Read, 0);

    public static AmdCurveRequest Apply(int steps) => new(AmdCurveOperationKind.Apply, steps);
}

/// <summary>One core's decoded curve step count. Steps is null when the reading was missing or not recognizable.</summary>
public sealed record AmdCurveCoreValue(int Ccd, int Slot, int? Steps, string? Problem = null)
{
    public string Label => $"C{Ccd}.{Slot}";
}

/// <summary>Two complete rounds of per-core readings, combined position by position.</summary>
public sealed class AmdCurveReadSummary
{
    private AmdCurveReadSummary(IReadOnlyList<AmdCurveCoreValue> cores, bool positionsUnique)
    {
        Cores = cores;
        PositionsUnique = positionsUnique;
        ConsistentCores = positionsUnique ? cores.Count(core => core.Steps.HasValue) : 0;
        var distinct = cores.Select(core => core.Steps).Distinct().ToList();
        UniformSteps = IsComplete && distinct.Count == 1 ? distinct[0] : null;
    }

    /// <summary>One entry per expected core, in topology order. Steps is set only when both rounds agree.</summary>
    public IReadOnlyList<AmdCurveCoreValue> Cores { get; }

    public bool PositionsUnique { get; }

    public int TotalCores => Cores.Count;

    public int ConsistentCores { get; }

    public bool IsComplete => PositionsUnique && TotalCores > 0 && ConsistentCores == TotalCores;

    public int? UniformSteps { get; }

    public bool IsPerCoreDifferent => IsComplete && UniformSteps is null;

    public int CountMatching(int steps) =>
        PositionsUnique ? Cores.Count(core => core.Steps == steps) : 0;

    public string ProblemSummary(int limit = 4) => string.Join(
        " ",
        Cores.Where(core => !core.Steps.HasValue)
            .Take(limit)
            .Select(core => $"{core.Label}={core.Problem ?? "缺少"}"));

    /// <summary>
    /// Combines two rounds for the expected positions. A position counts only when it appears exactly once in
    /// each round, both readings are recognizable and they are equal.
    /// </summary>
    public static AmdCurveReadSummary Combine(
        IReadOnlyList<(int Ccd, int Slot)> positions,
        IReadOnlyList<AmdCurveCoreValue> first,
        IReadOnlyList<AmdCurveCoreValue>? second)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(first);
        var expected = positions.ToHashSet();
        var unique = expected.Count == positions.Count &&
            IsUniqueSubset(first, expected) &&
            (second is null || IsUniqueSubset(second, expected));

        var cores = positions.Select(position =>
        {
            var a = first.Where(core => core.Ccd == position.Ccd && core.Slot == position.Slot).ToList();
            var b = second?.Where(core => core.Ccd == position.Ccd && core.Slot == position.Slot).ToList() ?? [];
            if (a.Count != 1 || b.Count != 1)
                return new AmdCurveCoreValue(position.Ccd, position.Slot, null,
                    a.Count == 1 ? a[0].Problem ?? "第二轮缺少" : a.FirstOrDefault()?.Problem ?? "缺少");
            if (a[0].Steps is null || b[0].Steps is null)
                return new AmdCurveCoreValue(position.Ccd, position.Slot, null, a[0].Problem ?? b[0].Problem ?? "缺少");
            return a[0].Steps == b[0].Steps
                ? new AmdCurveCoreValue(position.Ccd, position.Slot, a[0].Steps)
                : new AmdCurveCoreValue(position.Ccd, position.Slot, null, "两轮不同");
        }).ToList();
        return new AmdCurveReadSummary(cores, unique);
    }

    private static bool IsUniqueSubset(IReadOnlyList<AmdCurveCoreValue> round, HashSet<(int Ccd, int Slot)> expected)
    {
        var seen = new HashSet<(int, int)>();
        return round.All(core => expected.Contains((core.Ccd, core.Slot)) && seen.Add((core.Ccd, core.Slot)));
    }
}

/// <summary>The hardware a claim was proved on: module code name, SMU version, both CCD fuse words and the core map.</summary>
public sealed record AmdCurveFingerprint(int CodeName, uint SmuVersion, uint FuseWord1, uint FuseWord2, string CoreMap);

/// <summary>
/// What this process can prove it set. Ownership never comes from a file: it lives only as long as the process.
/// VerifiedSteps is null when nothing non-zero is owned. PendingSteps blocks applies until a read settles it.
/// Fingerprint identifies the hardware the claim was made on; the controller voids the claim as soon as any part
/// of it is read and differs.
/// </summary>
public sealed record AmdCurveOwnership(int? VerifiedSteps, int? PendingSteps, AmdCurveFingerprint? Fingerprint = null)
{
    public static AmdCurveOwnership None { get; } = new(null, null);

    public bool IsEmpty => VerifiedSteps is null && PendingSteps is null;
}

public enum AmdCurveApplyVerdict
{
    Proceed,
    AlreadyAtTarget,
    PendingUnresolved,
    BaselineUnreadable,
    PerCoreCurve,
    ExternalCurve,
    ExternalChange
}

public sealed record AmdCurveApplyDecision(AmdCurveApplyVerdict Verdict, AmdCurveOwnership Ownership, string Reason);

public enum AmdCurveOutcomeKind
{
    NotSent,
    AcceptedUnverified,
    SendUncertain,
    Verified,
    RestoreUnconfirmed,
    ReadCompleted,
    ReadIncomplete
}

public enum AmdCurveStage
{
    Request,
    Busy,
    Identity,
    Cancelled,
    WindowsTopology,
    Lock,
    Module,
    CodeName,
    SmuVersion,
    Topology,
    Baseline,
    Ownership,
    AlreadyAtTarget,
    Journal,
    Budget,
    Send,
    Readback,
    Completed
}

public sealed record AmdCurveOutcome(
    AmdCurveOperationKind Kind,
    AmdCurveOutcomeKind Result,
    AmdCurveStage Stage,
    int? TargetSteps,
    bool WriteStarted,
    bool ModuleAccepted,
    int MatchedCores,
    int TotalCores,
    int? BaselineSteps,
    string Reason,
    AmdCurveReadSummary? Reading,
    AmdCurveOwnership Ownership,
    string Diagnostics);

/// <summary>Input checks, baseline decisions and result classification. No I/O.</summary>
public static class AmdCurveRules
{
    public const int MinimumSteps = -30;
    public const int MaximumSteps = 0;

    public static bool IsValidSteps(int steps) => steps is >= MinimumSteps and <= MaximumSteps;

    /// <summary>Steps as shown to the user, with a typographic minus and no culture-specific signs.</summary>
    public static string FormatSteps(int steps) =>
        steps < 0
            ? "\u2212" + (-(long)steps).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : steps.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static AmdCurveApplyDecision DecideApply(AmdCurveReadSummary baseline, int target, AmdCurveOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(ownership);
        if (ownership.PendingSteps is { } pending)
        {
            // This click's baseline settles the unconfirmed request as a read would, but a click that found one
            // never sends: whatever the baseline showed, the user sees it first.
            if (!baseline.IsComplete)
                return new(AmdCurveApplyVerdict.PendingUnresolved, ownership,
                    "上一次请求还没有核对结果。请先点“读取当前值”。");
            return Contradicts(baseline, pending, ownership.VerifiedSteps ?? 0)
                ? new(AmdCurveApplyVerdict.PendingUnresolved, AmdCurveOwnership.None,
                    "曲线读数与上一次请求不符，已停止接管，未发送。")
                : new(AmdCurveApplyVerdict.PendingUnresolved, AfterRead(baseline, ownership),
                    "上一次请求已按当前读数核对，本次未发送。请再点一次“应用”。");
        }
        if (!baseline.IsComplete)
            return new(AmdCurveApplyVerdict.BaselineUnreadable, ownership,
                "有核心没有返回可辨认的读数，未发送。");
        if (baseline.UniformSteps is not { } current)
            return new(AmdCurveApplyVerdict.PerCoreCurve, AmdCurveOwnership.None,
                "各核心的曲线值不同，可能是 BIOS 或其他工具的逐核设置，未发送。");

        var observed = Observe(ownership, current);
        if (current == target)
            return new(AmdCurveApplyVerdict.AlreadyAtTarget, observed,
                target == 0 ? "所有核心已返回 0 步，未发送。" : $"所有核心已返回 {FormatSteps(target)} 步，当前已是该值，未发送。");
        if (current == 0 || ownership.VerifiedSteps == current)
            return new(AmdCurveApplyVerdict.Proceed, observed, string.Empty);
        return ownership.VerifiedSteps is not null
            ? new(AmdCurveApplyVerdict.ExternalChange, AmdCurveOwnership.None,
                "曲线已被改动，不是本程序上次设置的值。已停止接管，未发送。")
            : new(AmdCurveApplyVerdict.ExternalCurve, observed,
                "当前曲线不是零，且不是本次运行设置的（可能来自 BIOS、其他工具或程序重启前的设置），未发送。完整重启后再试。");
    }

    /// <summary>
    /// The one rule for giving a claim up. A complete reading contradicts an unconfirmed request when the cores
    /// differ, or when every core returns a value that is neither the request nor the value before it. It applies
    /// to the readback right after the request, to the baseline of a later click and to every read; once given up,
    /// the same numbers coming back later never restore the claim. An incomplete reading contradicts nothing.
    /// </summary>
    public static bool Contradicts(AmdCurveReadSummary reading, int request, int before)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.IsComplete && (reading.UniformSteps is not { } current || current != request && current != before);
    }

    /// <summary>
    /// A completed read may settle an unconfirmed request, but only by what every core now returns. An incomplete
    /// read changes nothing; a complete read that contradicts the claim gives it up for good.
    /// </summary>
    public static AmdCurveOwnership AfterRead(AmdCurveReadSummary reading, AmdCurveOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(ownership);
        if (!reading.IsComplete) return ownership;
        if (ownership.PendingSteps is { } pending)
        {
            // Every core returns the request: confirm it from the reading. Every core still returns the previous
            // value: the request did not take. Anything else (including a reset to zero) leaves nothing owned.
            if (Contradicts(reading, pending, ownership.VerifiedSteps ?? 0)) return AmdCurveOwnership.None;
            return Normalize(ownership with { VerifiedSteps = NonZero(reading.UniformSteps!.Value), PendingSteps = null });
        }
        return reading.UniformSteps is { } current ? Observe(ownership, current) : AmdCurveOwnership.None;
    }

    public static AmdCurveOutcomeKind ClassifyApply(int target, bool moduleAccepted, AmdCurveReadSummary? readback)
    {
        if (readback is { IsComplete: true } && readback.UniformSteps == target) return AmdCurveOutcomeKind.Verified;
        if (target == 0) return AmdCurveOutcomeKind.RestoreUnconfirmed;
        return moduleAccepted ? AmdCurveOutcomeKind.AcceptedUnverified : AmdCurveOutcomeKind.SendUncertain;
    }

    /// <summary>
    /// After the single request. A verified readback confirms it; a complete readback that contradicts it (see
    /// <see cref="Contradicts"/>) gives the claim up for good; anything else leaves it unconfirmed until a read
    /// settles it.
    /// </summary>
    public static AmdCurveOwnership AfterApply(
        AmdCurveOutcomeKind result,
        int target,
        int before,
        AmdCurveReadSummary? readback,
        AmdCurveOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(ownership);
        if (result == AmdCurveOutcomeKind.Verified)
            return Normalize(ownership with { VerifiedSteps = NonZero(target), PendingSteps = null });
        return readback is not null && Contradicts(readback, target, before)
            ? AmdCurveOwnership.None
            : ownership with { PendingSteps = target };
    }

    private static AmdCurveOwnership Observe(AmdCurveOwnership ownership, int current) =>
        ownership.VerifiedSteps == current ? ownership : Normalize(ownership with { VerifiedSteps = null });

    private static AmdCurveOwnership Normalize(AmdCurveOwnership ownership) =>
        ownership.IsEmpty ? AmdCurveOwnership.None : ownership;

    private static int? NonZero(int steps) => steps == 0 ? null : steps;
}

public enum AmdCurveJournalState
{
    Pending,
    Verified,
    Unverified,
    Uncertain,
    RestoreUnconfirmed
}

/// <summary>
/// The local record written before the single all-core request. It is a reminder only: nothing in it is ever
/// sent back to the hardware, and it does not prove ownership after a restart.
/// </summary>
public sealed record AmdCurveJournalEntry(
    Guid OperationId,
    Guid ProcessSessionId,
    string Sku,
    string Platform,
    string CpuSignature,
    string SmuVersion,
    string BiosVersion,
    string CoreMap,
    bool BaselineAllZero,
    int BaselineSteps,
    int TargetSteps,
    DateTimeOffset CreatedUtc)
{
    public const int FormatVersion = 1;

    /// <summary>Family, model, stepping and package type, as recorded with every request.</summary>
    public static string SignatureOf(CpuIdentity cpu)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{cpu.Family:X2}h/{cpu.Model:X2}h/{cpu.Stepping} pkg{(cpu.PackageType is { } package ? package.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?")}");
    }
}

/// <summary>What the window needs from the curve controller. Each call reads or sends at most once.</summary>
public interface IAmdCurveControl
{
    AmdCurveEligibility Eligibility { get; }

    bool IsBusy { get; }

    Task<AmdCurveOutcome> RunAsync(AmdCurveRequest request, CancellationToken cancellation = default);
}

public interface IAmdCurveJournal
{
    /// <summary>Durably records that a write is about to start. False means the write must not start.</summary>
    bool TryRecordPending(AmdCurveJournalEntry entry);

    /// <summary>
    /// The write was explicitly not sent; restore the record that existed before. False when the record could not
    /// be restored and the pending record may still be there.
    /// </summary>
    bool TryRevertPending(AmdCurveJournalEntry entry);

    /// <summary>Replaces the pending record with what is known. False keeps the conservative pending record.</summary>
    bool TryRecordOutcome(AmdCurveJournalEntry entry, AmdCurveJournalState state, int matchedCores, int totalCores);
}
