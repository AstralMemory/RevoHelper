using RevoHelper.App.Lifecycle;

namespace RevoHelper.App.Presentation;

/// <summary>
/// Settings for closing the official frontend once or at startup, and watching its tray
/// after desktop or service events. Modes, fans and lighting continue using the background service.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly OfficialFrontendExit? officialFrontendExit;
    private CancellationTokenSource? officialConsoleWatchCancellation;
    private OfficialFrontendStartupWatch? officialConsoleWatch;
    // The last watch started, kept after it ends: a reconnect of the same service continues its tray budget.
    private OfficialFrontendStartupWatch? lastOfficialConsoleWatch;
    private CancellationTokenSource? officialConsoleCloseCancellation;
    private bool closeStartedByLongTerm;
    private bool? officialFrontendRunning = false;

    /// <summary>
    /// Closes the official frontend at startup and checks for its tray after desktop or service events.
    /// </summary>
    public bool ExitOfficialConsole
    {
        get => applicationSettings.ExitOfficialConsole;
        set
        {
            if (value == applicationSettings.ExitOfficialConsole) return;
            if (!TrySaveSettings(applicationSettings with { ExitOfficialConsole = value })) return;
            OnPropertyChanged();
            if (value)
            {
                _ = ExitOfficialConsoleAsync(longTerm: true);
                return;
            }
            StopOfficialConsoleWatch();
            lastOfficialConsoleWatch = null;
            if (closeStartedByLongTerm) officialConsoleCloseCancellation?.Cancel();
            StatusMessage = "长期退出已关闭";
        }
    }

    /// <summary>
    /// Whether the official window or tray runs: read when settings open, when the window comes back
    /// to the front with settings open, and after each exit. Never on a timer.
    /// </summary>
    public bool IsOfficialFrontendRunning => officialFrontendRunning == true;

    private void SetOfficialFrontendRunning(bool? running)
    {
        if (officialFrontendRunning == running) return;
        officialFrontendRunning = running;
        OnPropertyChanged(nameof(IsOfficialFrontendRunning));
        OnOfficialConsoleExitButtonChanged();
    }

    /// <summary>The line under the row's title: whether the official window or tray runs now.</summary>
    public string OfficialConsoleExitStateText =>
        officialConsoleCloseCancellation is not null ? "正在退出…" : officialFrontendRunning switch
        {
            true => "正在运行", false => "已退出", null => "状态未知"
        };

    /// <summary>The button exits once, or reads again when Windows did not tell. With nothing to exit there is none.</summary>
    public string OfficialConsoleExitButtonText => officialFrontendRunning is null ? "重查" : "退出";

    public bool CanExitOfficialConsoleNow =>
        officialFrontendExit is not null && officialFrontendRunning != false && officialConsoleCloseCancellation is null;

    /// <summary>The button's click: closes the official window and tray this once.</summary>
    public Task ExitOfficialConsoleNowAsync()
    {
        if (officialFrontendRunning is null && !isShuttingDown)
        {
            RefreshOfficialConsoleStatus();
            StatusMessage = officialFrontendRunning.HasValue ? "已刷新官方控制台状态" : "未能确认官方控制台状态";
            return Task.CompletedTask;
        }
        return ExitOfficialConsoleAsync(longTerm: false);
    }

    /// <summary>
    /// For the window coming back to the front: someone who opened the official console meanwhile
    /// finds the button there again. Only while settings show it, so other drawers cost nothing.
    /// </summary>
    public void RefreshOfficialConsoleStatusIfSettingsOpen()
    {
        if (ActiveDrawer == HomeDrawer.Settings) RefreshOfficialConsoleStatus();
    }

    /// <summary>
    /// For a start with Windows while long-term exit is on: the official service starts its tray after
    /// sign-in, later than RevoHelper, so it is looked for every 10 seconds for 3 minutes. A manual
    /// start only closes what runs then, before the conflict check.
    /// </summary>
    public void StartOfficialConsoleWatch(OfficialFrontendStartupWatch? startup = null)
    {
        if (isShuttingDown || officialFrontendExit is not { } exit || !ExitOfficialConsole) return;
        StartOfficialConsoleWatch(exit, startup ?? exit.CreateWatch(trayOnly: false));
    }

    /// <summary>
    /// Starts or extends a bounded tray check. An expired watch is replaced immediately.
    /// Extending a live watch leaves its original window deadline unchanged. A reconnect of the same service
    /// process extends it without renewing the tray's close budget, and after a watch ended continues that budget.
    /// </summary>
    public bool WatchOfficialTrayAgain(string? source = null, bool renewBudget = true)
    {
        if (isShuttingDown || officialFrontendExit is not { } exit || !ExitOfficialConsole) return false;
        if (officialConsoleWatch is not { } running || !exit.ExtendTray(running, renewBudget))
        {
            if (source is not null) exit.LogTrayWatch(source);
            // Only a desktop return or a new service process starts with a fresh close budget.
            StartOfficialConsoleWatch(exit, exit.CreateWatch(trayOnly: true, renewBudget ? null : lastOfficialConsoleWatch));
        }
        return true;
    }

    /// <summary>Modern Standby can skip Resume, and the same service process can reopen
    /// the tray after reconnecting. Display-on and unlock also reach this dispatcher path.</summary>
    public Task OnDesktopReturnAsync(string source, bool renewTrayBudget = true)
    {
        // Modern Standby may never raise Resume: the curve reading is only marked old here, nothing is read.
        NoteAmdCurveConditionsChanged();
        WatchOfficialTrayAgain(source, renewTrayBudget);
        return OnLiquidCoolingWakeAsync(source);
    }

    private void StartOfficialConsoleWatch(OfficialFrontendExit exit, OfficialFrontendStartupWatch watch)
    {
        StopOfficialConsoleWatch();
        var cancellation = new CancellationTokenSource();
        officialConsoleWatchCancellation = cancellation;
        officialConsoleWatch = lastOfficialConsoleWatch = watch;
        _ = WatchOfficialConsoleAsync(exit, cancellation, watch);
    }

    private async Task ExitOfficialConsoleAsync(bool longTerm)
    {
        if (isShuttingDown || officialFrontendExit is not { } exit ||
            officialConsoleCloseCancellation is { IsCancellationRequested: false }) return;
        using var cancellation = new CancellationTokenSource();
        officialConsoleCloseCancellation = cancellation;
        closeStartedByLongTerm = longTerm;
        OnOfficialConsoleExitButtonChanged();
        try
        {
            var token = cancellation.Token;
            var result = await Task.Run(() => exit.CloseNow(token), token);
            if (token.IsCancellationRequested) return;
            RefreshOfficialConsoleStatus();
            StatusMessage = result.HasUnknown || officialFrontendRunning is null ? "未能确认官方控制台状态"
                : IsOfficialFrontendRunning && result.Failed == 0 ? "官方控制台仍在运行"
                : OfficialConsoleExitMessage(result, longTerm);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!cancellation.IsCancellationRequested)
                StatusMessage = OfficialConsoleExitMessage(new(0, 1, false), longTerm);
        }
        finally
        {
            if (ReferenceEquals(officialConsoleCloseCancellation, cancellation))
            {
                officialConsoleCloseCancellation = null;
                closeStartedByLongTerm = false;
                // A termination already sent to Windows can finish just as the user switches off.
                if (cancellation.IsCancellationRequested && !isShuttingDown)
                    RefreshOfficialConsoleStatusIfSettingsOpen();
                OnOfficialConsoleExitButtonChanged();
            }
        }
    }

    private async Task WatchOfficialConsoleAsync(OfficialFrontendExit exit, CancellationTokenSource cancellation,
        OfficialFrontendStartupWatch watch)
    {
        try
        {
            await exit.WatchAsync(result =>
            {
                // Settings read the status when they open; only a close or a failure changes it meanwhile.
                if (cancellation.IsCancellationRequested || result == OfficialFrontendExitResult.None) return;
                RefreshOfficialConsoleStatus();
            }, cancellation.Token, watch);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(officialConsoleWatchCancellation, cancellation))
            {
                officialConsoleWatchCancellation = null;
                officialConsoleWatch = null;
            }
            cancellation.Dispose();
        }
    }

    private void StopOfficialConsoleWatch()
    {
        officialConsoleWatchCancellation?.Cancel();
        officialConsoleWatchCancellation = null;
        officialConsoleWatch = null;
    }

    private void OnOfficialConsoleExitButtonChanged()
    {
        OnPropertyChanged(nameof(OfficialConsoleExitStateText));
        OnPropertyChanged(nameof(OfficialConsoleExitButtonText));
        OnPropertyChanged(nameof(CanExitOfficialConsoleNow));
    }

    // Short enough for the status line at the bottom of the window.
    private static string OfficialConsoleExitMessage(OfficialFrontendExitResult result, bool longTerm) =>
        (longTerm, result.Failed > 0, result.Closed > 0) switch
        {
            (false, true, _) => "没能退出官方控制台，可以再试一次",
            (false, false, true) => "已退出官方控制台，后台服务保留",
            (false, false, false) => "官方控制台没有在运行",
            (true, true, _) => "长期退出已打开，但这次没能退出",
            (true, false, true) => "长期退出已打开，官方控制台已退出",
            (true, false, false) => "长期退出已打开",
        };
}
