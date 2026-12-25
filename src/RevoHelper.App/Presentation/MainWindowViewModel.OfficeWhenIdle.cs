using RevoHelper.Core.Control;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Presentation;

// Puts a machine that was left alone into Office mode. The samples arrive on the telemetry thread and only decide
// whether it is time; the switch is the one a click on the Office card makes, on the window's thread, read back as ever.
// Until its first command it is withdrawn as soon as the machine is in use again.
public sealed partial class MainWindowViewModel
{
    // A sample comes every second. When none came for this long, nobody knows whether the machine is still idle.
    private const long LeftAloneLastsMilliseconds = 5000;
    // How long a withdrawn switch leaves the machine in peace before the samples may ask again.
    private const long RetryAfterMilliseconds = 30_000;
    private const long Never = long.MinValue;

    private readonly IdleWatch idleWatch = new();
    private readonly Func<TimeSpan> sinceLastInput;
    private readonly Func<bool> isScreenFilled;
    private IdleReading? idleReading;
    // Set once this absence was dealt with. Using the mouse or keyboard again clears it.
    private volatile bool absenceHandled;
    // When a sample last found the machine left alone, by clickClock. Written on the telemetry thread, read by any.
    private long leftAloneAt = Never;
    private long withdrawnAt = Never;
    private string officeWhenIdleResult = "";

    public bool OfficeWhenIdle
    {
        get => applicationSettings.OfficeWhenIdle;
        set
        {
            if (value != OfficeWhenIdle) TrySaveSettings(applicationSettings with { OfficeWhenIdle = value });
            Volatile.Write(ref leftAloneAt, Never);
            Volatile.Write(ref idleReading, null);
            OnPropertyChanged();
            OnPropertyChanged(nameof(OfficeWhenIdleProgress));
        }
    }

    /// <summary>What was seen so far. It lets the user check whether their usual background programs count as idle.</summary>
    public string OfficeWhenIdleProgress => Volatile.Read(ref idleReading) is { } reading
        ? $"已观察 {(int)reading.Observed.TotalMinutes} 分钟 · 空闲 {reading.IdlePercent}%（需要 5 分钟、90% 以上）"
        : "刚开始观察（需要 5 分钟、90% 以上）";

    /// <summary>What the last automatic switch did; empty until there was one.</summary>
    public string OfficeWhenIdleResult
    {
        get => officeWhenIdleResult;
        private set
        {
            officeWhenIdleResult = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasOfficeWhenIdleResult));
        }
    }

    public bool HasOfficeWhenIdleResult => officeWhenIdleResult.Length > 0;

    /// <summary>Takes one sample, on the telemetry thread. True while Office mode is due.</summary>
    public bool IsOfficeDue(HardwareTelemetrySnapshot sample)
    {
        if (!OfficeWhenIdle)
        {
            idleWatch.Reset();
            Volatile.Write(ref leftAloneAt, Never);
            return false;
        }
        var reading = idleWatch.Add(sample);
        Volatile.Write(ref idleReading, reading);
        if (sinceLastInput() < IdleWatch.Period)
        {
            absenceHandled = false;
            Volatile.Write(ref leftAloneAt, Never);
            return false;
        }
        // Someone watching a film or playing with a controller does not touch the mouse either.
        var alone = reading.IsIdle && !isScreenFilled();
        Volatile.Write(ref leftAloneAt, alone ? clickClock() : Never);
        return alone && !absenceHandled;
    }

    /// <summary>Whether the machine is left alone at this moment. The switch asks until its first command, which the
    /// scheduler may send from another thread, so this only reads flags and Windows' own input time.</summary>
    private bool IsLeftAlone()
    {
        var at = Volatile.Read(ref leftAloneAt);
        return at != Never && clickClock() - at <= LeftAloneLastsMilliseconds &&
            OfficeWhenIdle && sinceLastInput() >= IdleWatch.Period;
    }

    /// <summary>Switches to Office, once for each time the machine is left alone. It is not switched back: which mode
    /// is wanted on return is the user's to say.</summary>
    public async Task SwitchToOfficeWhenIdleAsync()
    {
        if (absenceHandled || isShuttingDown || !IsLeftAlone()) return;
        if (withdrawnAt != Never && clickClock() - withdrawnAt < RetryAfterMilliseconds) return;
        // Something is still under way, or the mode is not known: the next sample asks again. An old charge session that
        // still owes its recovery waits for the user; only a click may settle it.
        if (isApplyingPlatformMode || isAmdCurveBusy || Volatile.Read(ref activeAmdRecording) is not null ||
            Experiments.Charge.IsBusy || Experiments.Charge.RecoveryPending || performanceTransitionGate.CurrentCount == 0 ||
            confirmedPlatformSelection is not { } before) return;
        absenceHandled = true;
        if (before.Mode is PlatformMode.Office || !CanUseOfficeMode) return;

        var left = before.Mode is PlatformMode.Custom ? $"自定义模式 {before.ProfileIndex}" : PlatformSelectionTitle(before, isBasicTurboActive);
        var reading = Volatile.Read(ref idleReading);
        TraceControl("office-when-idle", $"from={before.Mode}:{before.ProfileIndex} idle={reading?.IdlePercent}% input={sinceLastInput().TotalSeconds:0}s");
        var shown = StatusMessage;
        var request = Volatile.Read(ref platformRequestRevision) + 1;
        var automatic = new AutomaticSwitch(IsLeftAlone);
        var complete = await ApplyPlatformSelectionAsync(new(PlatformMode.Office), CancellationToken.None, automatic: automatic);
        if (!automatic.Started)
        {
            // Nothing was sent. A mode somebody chose meanwhile stays; otherwise later samples ask again.
            absenceHandled = confirmedPlatformSelection is not { } now || !SameProfile(now, before);
            withdrawnAt = clickClock();
            if (!absenceHandled && request == Volatile.Read(ref platformRequestRevision)) StatusMessage = shown;
            TraceControl("office-when-idle", $"withdrawn confirmed={confirmedPlatformSelection?.Mode} input={sinceLastInput().TotalSeconds:0}s");
            return;
        }
        var time = $"{utcNow().ToLocalTime():HH:mm}";
        if (confirmedPlatformSelection?.Mode is not PlatformMode.Office)
            OfficeWhenIdleResult = $"{time} 自动切换没有成功：{StatusMessage}";
        else
        {
            OfficeWhenIdleResult = $"{time} 已自动切到办公模式，原来是{left}。";
            // A switch that left something unfinished says so itself.
            if (complete) StatusMessage = $"电脑空闲，已自动切到办公模式；原来是{left}。";
        }
        TraceControl("office-when-idle", $"complete={complete} confirmed={confirmedPlatformSelection?.Mode} message={StatusMessage}");
    }

    private void NotifyOfficeWhenIdleIfOpen()
    {
        if (ActiveDrawer is HomeDrawer.MoreProfiles && OfficeWhenIdle) OnPropertyChanged(nameof(OfficeWhenIdleProgress));
    }
}
