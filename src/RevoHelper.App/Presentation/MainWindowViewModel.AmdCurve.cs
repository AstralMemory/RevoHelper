using System.Globalization;
using RevoHelper.App.Lifecycle;
using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Presentation;

/// <summary>
/// The AMD Curve Optimizer Beta card. Nothing here reads or writes the processor by itself: only the two buttons
/// do, once per click, through the performance gate. Opening the drawer, sleep, a desktop return, profile, power
/// and identity changes only mark the last reading as old.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private const string AmdCurveNotRead = "尚未读取当前值。";
    private const string AmdCurveStaleSuffix = "（之后状态可能已变化，需重新读取）";
    private readonly Func<MachineIdentity, IAmdCurveControl>? amdCurveFactory;
    private readonly IAmdCurveSessionLog? amdCurveSession;
    private readonly CancellationTokenSource amdCurveLifetime = new();
    private IAmdCurveControl? amdCurve;
    private MachineIdentity? amdCurveIdentity;
    private MachineIdentity? amdCurveEligibilityIdentity;
    private AmdCurveEligibility? amdCurveEligibility;
    private int amdCurveDraftSteps;
    private bool amdCurveRiskAcknowledged;
    private bool isAmdCurveBusy;
    private string amdCurveStatusText = AmdCurveNotRead;
    private string amdCurveLastCheckText = string.Empty;
    private volatile bool amdCurveReadingStale;
    // Counts every change after which a reading may no longer hold. A reading that comes back after it moved is
    // history: it is shown as old and never clears a reminder.
    private long amdCurveConditionRevision;
    private CancellationTokenSource? amdCurveOperation;
    private AmdCurveStartupNotice amdCurveNotice;
    private bool amdCurveNoticeInspected;

    /// <summary>Only on the listed Mechrevo models and processors, and only in the main process.</summary>
    public bool IsAmdCurveCardVisible => amdCurveFactory is not null && AmdCurveEligibilityNow.IsEligible;

    private AmdCurveEligibility AmdCurveEligibilityNow
    {
        get
        {
            var identity = Dashboard.Identity;
            if (amdCurveEligibility is null || !Equals(identity, amdCurveEligibilityIdentity))
            {
                amdCurveEligibility = AmdCurveCatalog.Evaluate(identity);
                amdCurveEligibilityIdentity = identity;
            }
            return amdCurveEligibility;
        }
    }

    public string PerformanceApplyHintText => IsAmdCurveCardVisible
        ? "其他设置自动应用，AMD 曲线需手动应用"
        : "调整后自动应用";

    public int AmdCurveDraftSteps
    {
        get => amdCurveDraftSteps;
        set
        {
            var steps = Math.Clamp(value, AmdCurveRules.MinimumSteps, AmdCurveRules.MaximumSteps);
            if (steps == amdCurveDraftSteps) return;
            amdCurveDraftSteps = steps;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AmdCurveDraftText));
            OnPropertyChanged(nameof(AmdCurveRiskText));
            OnPropertyChanged(nameof(CanApplyAmdCurve));
        }
    }

    public string AmdCurveDraftText => $"{AmdCurveRules.FormatSteps(amdCurveDraftSteps)} 步";

    public string AmdCurveRiskText => amdCurveDraftSteps == 0
        ? "请求零偏移。不能保证恢复 BIOS 原来的曲线。"
        : $"未在 AMD 笔记本上实测。当前请求 {AmdCurveRules.FormatSteps(amdCurveDraftSteps)} 步。可能死机、重启或丢失未保存的数据。请先保存工作。";

    /// <summary>Required for a negative request, not for zero. Kept only for this run.</summary>
    public bool AmdCurveRiskAcknowledged
    {
        get => amdCurveRiskAcknowledged;
        set
        {
            if (value == amdCurveRiskAcknowledged) return;
            amdCurveRiskAcknowledged = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyAmdCurve));
        }
    }

    public bool IsAmdCurveBusy => isAmdCurveBusy;

    public bool CanEditAmdCurve => !isAmdCurveBusy;

    public bool CanReadAmdCurve => !isAmdCurveBusy && !isShuttingDown;

    public bool CanApplyAmdCurve => CanReadAmdCurve && (amdCurveDraftSteps == 0 || amdCurveRiskAcknowledged);

    public string AmdCurveStatusText => amdCurveStatusText;

    public string AmdCurveLastCheckText => amdCurveLastCheckText.Length == 0 || !amdCurveReadingStale
        ? amdCurveLastCheckText
        : amdCurveLastCheckText + AmdCurveStaleSuffix;

    public bool HasAmdCurveLastCheck => amdCurveLastCheckText.Length > 0;

    public string AmdCurveNoticeText => amdCurveNotice switch
    {
        AmdCurveStartupNotice.AbnormalExit => "上次调校后未正常退出，原因未知。未自动重试，请先检查当前值。",
        AmdCurveStartupNotice.UnfinishedRecord => "上次调校的结果没有记录完整。未自动重试，请先检查当前值。",
        AmdCurveStartupNotice.Unreadable => "上次的曲线调校记录无法读取。未自动重试，请先检查当前值。",
        _ => string.Empty
    };

    public bool HasAmdCurveNotice => amdCurveNotice != AmdCurveStartupNotice.None;

    public Task ApplyAmdCurveAsync() => RunAmdCurveAsync(AmdCurveRequest.Apply(amdCurveDraftSteps));

    public Task ReadAmdCurveAsync() => RunAmdCurveAsync(AmdCurveRequest.Read());

    /// <summary>Only moves the slider; nothing is sent until Apply.</summary>
    public void ResetAmdCurveDraft()
    {
        if (isAmdCurveBusy) return;
        AmdCurveDraftSteps = 0;
        SetAmdCurveStatus("滑块已归零，再点“应用”才生效。");
    }

    private async Task RunAmdCurveAsync(AmdCurveRequest request)
    {
        if (amdCurveFactory is null || isShuttingDown || !IsAmdCurveCardVisible) return;
        if (isAmdCurveBusy)
        {
            SetAmdCurveStatus("上一项曲线操作还在进行，未重复发送。");
            return;
        }
        var apply = request.Kind == AmdCurveOperationKind.Apply;
        if (apply && request.TargetSteps < 0 && !amdCurveRiskAcknowledged)
        {
            SetAmdCurveStatus("请先打开“我已保存工作，了解可能死机或丢失数据”开关。");
            return;
        }
        // Never queued behind a profile switch: the user is told right away.
        if (!performanceTransitionGate.Wait(0))
        {
            SetAmdCurveStatus("其他性能设置正在应用，未发送。请稍后再试。");
            return;
        }

        SetAmdCurveBusy(true);
        SetAmdCurveStatus(apply ? "正在发送并回读…" : "正在读取处理器的曲线值…");
        // The conditions and identity this click was made under, and a stop of its own: a new identity cancels
        // an operation that has not sent yet.
        var revision = Interlocked.Read(ref amdCurveConditionRevision);
        var identity = Dashboard.Identity;
        var operation = CancellationTokenSource.CreateLinkedTokenSource(amdCurveLifetime.Token);
        amdCurveOperation = operation;
        try
        {
            if (isShuttingDown) return;
            var control = AmdCurveControlFor(identity);
            if (apply && Volatile.Read(ref activeAmdRecording) is { } recording) recording.ConditionsChanged = true;
            var outcome = await control.RunAsync(request, operation.Token);
            ObserveAmdCurveOutcome(outcome,
                current: revision == Interlocked.Read(ref amdCurveConditionRevision) && Equals(identity, Dashboard.Identity));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            TraceControl("amd-co", $"op={request.Kind} unexpected {exception.GetType().Name}");
            SetAmdCurveStatus(apply ? "发送结果不明，未重发。请先读取当前值。" : "读取没有完成，结果未确认。");
        }
        finally
        {
            if (ReferenceEquals(amdCurveOperation, operation)) amdCurveOperation = null;
            operation.Dispose();
            // Released only after the controller has returned: a hung driver call keeps every performance
            // change, this card included, from starting.
            performanceTransitionGate.Release();
            SetAmdCurveBusy(false);
        }
    }

    /// <summary>A controller belongs to one machine identity; a new identity starts with nothing owned.</summary>
    private IAmdCurveControl AmdCurveControlFor(MachineIdentity identity)
    {
        if (amdCurve is null || !Equals(identity, amdCurveIdentity))
        {
            amdCurve = amdCurveFactory!(identity);
            amdCurveIdentity = identity;
        }
        return amdCurve;
    }

    /// <summary>
    /// Shows what the controller found. When sleep, a profile, power or identity change, or a desktop return came
    /// while it ran (current is false), the reading is kept only as an old one and the reminder stays.
    /// </summary>
    private void ObserveAmdCurveOutcome(AmdCurveOutcome outcome, bool current)
    {
        TraceControl("amd-co", current ? outcome.Diagnostics : outcome.Diagnostics + " conditions=changed");
        SetAmdCurveStatus(outcome.Reason);
        if (outcome.Reading is { IsComplete: true } reading)
        {
            var time = utcNow().ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            amdCurveLastCheckText = reading.UniformSteps is { } steps
                ? FormattableString.Invariant($"上次核对 {reading.TotalCores}/{reading.TotalCores} 核返回 {AmdCurveRules.FormatSteps(steps)} 步 {time}")
                : $"上次核对：各核心返回的值不同 {time}";
            amdCurveReadingStale = !current;
            OnPropertyChanged(nameof(AmdCurveLastCheckText));
            OnPropertyChanged(nameof(HasAmdCurveLastCheck));
        }

        if (amdCurveNotice == AmdCurveStartupNotice.None) return;
        if (current && outcome.Result == AmdCurveOutcomeKind.ReadCompleted)
        {
            try { amdCurveSession?.MarkAcknowledged(); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { /* Only an extra reminder. */ }
            SetAmdCurveNotice(AmdCurveStartupNotice.None);
        }
        else if (outcome.WriteStarted)
        {
            // The local record now belongs to this run.
            SetAmdCurveNotice(AmdCurveStartupNotice.None);
        }
    }

    /// <summary>
    /// Sleep, a desktop return, a profile, power or identity change: the last reading, and any reading still on its
    /// way, may no longer hold. Nothing is read or written.
    /// </summary>
    private void NoteAmdCurveConditionsChanged()
    {
        Interlocked.Increment(ref amdCurveConditionRevision);
        if (amdCurveReadingStale || amdCurveLastCheckText.Length == 0) return;
        amdCurveReadingStale = true;
        OnPropertyChanged(nameof(AmdCurveLastCheckText));
    }

    private void RefreshAmdCurveCard()
    {
        if (amdCurveIdentity is not null && !Equals(Dashboard.Identity, amdCurveIdentity))
        {
            // A controller and what it proved belong to one identity. An operation that has not sent yet is
            // stopped; one that has is never repeated and keeps the gate until the driver returns.
            amdCurve = null;
            amdCurveIdentity = null;
            CancelAmdCurveOperation();
            NoteAmdCurveConditionsChanged();
        }
        if (!amdCurveNoticeInspected && IsAmdCurveCardVisible) InspectAmdCurveNotice();
        OnPropertyChanged(nameof(IsAmdCurveCardVisible));
        OnPropertyChanged(nameof(PerformanceApplyHintText));
    }

    private void InspectAmdCurveNotice()
    {
        amdCurveNoticeInspected = true;
        if (amdCurveSession is null || AmdCurveEligibilityNow.Sku is not { } sku) return;
        try
        {
            SetAmdCurveNotice(amdCurveSession.Inspect(sku.Name, AmdCurveJournalEntry.SignatureOf(Dashboard.Identity.Cpu)));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            TraceControl("amd-co", $"session record not inspected: {exception.GetType().Name}");
        }
    }

    private void CancelAmdCurveOperation()
    {
        try { amdCurveOperation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void CancelAmdCurveOperations()
    {
        try { amdCurveLifetime.Cancel(); }
        catch (ObjectDisposedException) { }
        OnPropertyChanged(nameof(CanReadAmdCurve));
        OnPropertyChanged(nameof(CanApplyAmdCurve));
    }

    private void SetAmdCurveNotice(AmdCurveStartupNotice notice)
    {
        if (notice == amdCurveNotice) return;
        amdCurveNotice = notice;
        OnPropertyChanged(nameof(AmdCurveNoticeText));
        OnPropertyChanged(nameof(HasAmdCurveNotice));
    }

    private void SetAmdCurveStatus(string text)
    {
        if (text == amdCurveStatusText) return;
        amdCurveStatusText = text;
        OnPropertyChanged(nameof(AmdCurveStatusText));
    }

    private void SetAmdCurveBusy(bool busy)
    {
        if (busy == isAmdCurveBusy) return;
        isAmdCurveBusy = busy;
        OnPropertyChanged(nameof(IsAmdCurveBusy));
        OnPropertyChanged(nameof(CanEditAmdCurve));
        OnPropertyChanged(nameof(CanReadAmdCurve));
        OnPropertyChanged(nameof(CanApplyAmdCurve));
    }
}
