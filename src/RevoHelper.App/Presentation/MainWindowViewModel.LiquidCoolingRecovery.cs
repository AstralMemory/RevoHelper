using RevoHelper.Core.Control;

namespace RevoHelper.App.Presentation;

public sealed partial class MainWindowViewModel
{
    private readonly SemaphoreSlim liquidCoolingOperationGate = new(1, 1);
    private readonly CancellationTokenSource liquidCoolingLifetime = new();
    private readonly LiquidCoolingReconnectCoordinator liquidCoolingReconnect;
    private CancellationTokenSource? liquidCoolingConnectCancellation;
    private long liquidCoolingSelectionRevision;
    private bool applyingLiquidCoolingState;
    private bool liquidCoolingSelectionDraft;
    private bool liquidCoolingStartupAutoConnectSuppressed;
    private bool liquidCoolingManuallyDisconnected;
    private LiquidCoolingState? lastLiquidCoolingState;
    // The GCU's last plain answer about the selected cooler's link. A reply without the connection fields keeps
    // it for the same cooler, for what is shown; nothing is ever written on such a reply.
    private bool? liquidCoolingGcuConnected;
    private bool lastReplyHadConnection = true;
    private bool? windowsLiquidCoolingConnected;
    private string? attemptedStaleCooler;
    private string? deferredCooler;
    private DateTimeOffset retryPreflightAfter;
    private string? pausedCooler;
    private bool? loggedEndpointFormat;
    private DateTimeOffset nextLinkCheck;
    private (string? Device, bool? Gcu, bool? Windows)? lastLoggedLink;
    private readonly HashSet<string> pendingCoolingTriggers = new(StringComparer.Ordinal);
    private bool wakeCheckRunning;
    private int liquidCoolingMonitorRunning;
    public bool IsLiquidCoolingMonitoring => Volatile.Read(ref liquidCoolingMonitorRunning) != 0;

    // Owned by App lifetime, not the visible drawer: hiding/minimizing the UI
    // does not stop monitoring. The Windows endpoint property is read without scanning.
    public async Task MonitorLiquidCoolingAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown
            || Interlocked.CompareExchange(ref liquidCoolingMonitorRunning, 1, 0) != 0) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, liquidCoolingLifetime.Token);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await RefreshLiquidCoolingRecoveryAsync(lifetime.Token);
                await Task.Delay(LiquidCoolingReconnectCoordinator.RetryInterval, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { Volatile.Write(ref liquidCoolingMonitorRunning, 0); }
    }

    private static bool SameCooler(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private bool IsCurrentCoolerRequest(long revision) =>
        !isShuttingDown && revision == liquidCoolingSelectionRevision;

    private bool MayAutoConnectCooler => IsLiquidCoolingAutoConnectEnabled && !liquidCoolingManuallyDisconnected &&
        !liquidCoolingStartupAutoConnectSuppressed && !liquidCoolingSelectionDraft;

    /// <summary>What a reply says about the link: its own answer, the last one for the same cooler when it has
    /// none, or null when that is unknown too.</summary>
    private bool? GcuConnection(LiquidCoolingState? state) => state switch
    {
        null => null,
        { HasConnectionReadback: true } => state.Connected,
        _ => SameCooler(state.SelectedDeviceId, lastLiquidCoolingState?.SelectedDeviceId) ? liquidCoolingGcuConnected : null
    };

    public async Task RefreshLiquidCoolingRecoveryAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown
            || !await liquidCoolingOperationGate.WaitAsync(0, cancellationToken)) return;
        var revision = liquidCoolingSelectionRevision;
        var previousDeadline = liquidCoolingReconnect.Deadline;
        try
        {
            var state = await quickControlsController.ReadLiquidCoolingAsync(cancellationToken);
            if (!IsCurrentCoolerRequest(revision)) return;
            await ReconcileLiquidCoolingAsync(state, "periodic", false, revision, cancellationToken);
            // Only a plain disconnect starts or continues the timed reconnect.
            if (!IsCurrentCoolerRequest(revision) || !MayAutoConnectCooler ||
                state is not { HasConnectionReadback: true, Connected: false }) return;
            if (previousDeadline is { } end && utcNow() >= end && liquidCoolingReconnect.Deadline is null)
                ShowStatus(HomeDrawer.LiquidCooling, "水冷重连等待已超过10分钟；请手动连接。", PageStatusKind.Attention);
            if (liquidCoolingReconnect.Deadline is null) return;

            if (previousDeadline is null) ShowStatus(HomeDrawer.LiquidCooling, "水冷意外断开；10分钟内每3秒尝试重连同一设备。", PageStatusKind.Attention);
            var recovered = await liquidCoolingReconnect.TryReconnectAsync(quickControlsController.ReadLiquidCoolingAsync,
                async (device, token) => IsCurrentCoolerRequest(revision) && MayAutoConnectCooler &&
                    SameCooler(device, SelectedLiquidCoolingDeviceId)
                    ? (await quickControlsController.RecoverLiquidCoolingLinkAsync(device, false, token)).AsControlResult()
                    : ControlResult.Rejected("水冷重连已取消。"), cancellationToken);
            if (!IsCurrentCoolerRequest(revision)) return;
            if (recovered.State is not null && (recovered.Attempted || recovered.Connected))
            {
                await ReadCoolingLinkAsync(recovered.State, "recovery", revision, cancellationToken);
                if (IsCurrentCoolerRequest(revision) && IsLiquidCoolingConnected && windowsLiquidCoolingConnected == true)
                    ShowStatus(HomeDrawer.LiquidCooling, "水冷已自动重连。", PageStatusKind.Done);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { if (IsCurrentCoolerRequest(revision)) MarkLiquidCoolingReadUnavailable(); }
        finally { IsLiquidCoolingBusy = false; liquidCoolingOperationGate.Release(); }
    }

    // All callers run on the dispatcher. Preserve the individual reasons for the diagnostic log.
    public async Task OnLiquidCoolingWakeAsync(string source)
    {
        if (isShuttingDown || quickControlsController is null) return;
        pendingCoolingTriggers.Add(source);
        if (wakeCheckRunning) return;
        wakeCheckRunning = true;
        try
        {
            while (pendingCoolingTriggers.Count != 0 && !isShuttingDown)
            {
                await verificationDelay(TimeSpan.FromSeconds(3), liquidCoolingLifetime.Token);
                var triggers = string.Join("+", pendingCoolingTriggers);
                pendingCoolingTriggers.Clear();
                await TryAutoConnectLiquidCoolingAsync(liquidCoolingLifetime.Token, triggers);
            }
        }
        catch (OperationCanceledException) when (liquidCoolingLifetime.IsCancellationRequested) { }
        finally { wakeCheckRunning = false; }
    }

    private async Task<ControlResult> CheckLiquidCoolingAsync(string source, bool connectSavedDevice, CancellationToken token)
    {
        if (quickControlsController is null || isShuttingDown)
            return ControlResult.Rejected("官方水冷控制通道未接入。");
        var revision = liquidCoolingSelectionRevision;
        await liquidCoolingOperationGate.WaitAsync(token);
        try
        {
            if (!IsCurrentCoolerRequest(revision)) return ControlResult.Rejected("水冷自动连接已取消。");
            LiquidCoolingState? state;
            if (connectSavedDevice && MayAutoConnectCooler)
            {
                var connector = new LiquidCoolingAutoConnector(quickControlsController.ReadLiquidCoolingAsync,
                    quickControlsController.ConnectLiquidCoolingAsync, verificationDelay);
                state = await connector.ReadReadyStateAsync(token);
            }
            else state = await quickControlsController.ReadLiquidCoolingAsync(token);
            return await ReconcileLiquidCoolingAsync(state, source, connectSavedDevice, revision, token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return ControlResult.Rejected("水冷自动连接已取消。"); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentCoolerRequest(revision))
            {
                await ReadCoolingLinkAsync(null, source, revision, token);
                ShowStatus(HomeDrawer.LiquidCooling, $"读取水冷状态失败：{exception.Message}", PageStatusKind.Attention);
            }
            return ControlResult.Rejected("水冷状态未确认。");
        }
        finally { IsLiquidCoolingBusy = false; liquidCoolingOperationGate.Release(); }
    }

    private async Task<ControlResult> ReconcileLiquidCoolingAsync(LiquidCoolingState? state, string source,
        bool connectSavedDevice, long revision, CancellationToken token)
    {
        if (!IsCurrentCoolerRequest(revision)) return ControlResult.Rejected("水冷自动连接已取消。");
        bool periodic = source == "periodic";
        bool needsCheck = !periodic || utcNow() >= nextLinkCheck || (state is null) != liquidCoolingReadUnavailable ||
            GcuConnection(state) != liquidCoolingGcuConnected || !SameCooler(state?.SelectedDeviceId, lastLiquidCoolingState?.SelectedDeviceId);
        if (!needsCheck)
        {
            ApplyLiquidCooling(state);
            return new(IsLiquidCoolingConnected, LiquidCoolingConnectionStatusText);
        }

        await ReadCoolingLinkAsync(state, source, revision, token);
        if (!IsCurrentCoolerRequest(revision)) return ControlResult.Rejected("水冷自动连接已取消。");
        if (!periodic && state is { Connected: true, IsPriming: false, SelectedDeviceId: { Length: > 0 } id } &&
            windowsLiquidCoolingConnected == true && !liquidCoolingManuallyDisconnected && !liquidCoolingSelectionDraft &&
            SameCooler(id, pausedCooler) && SameCooler(id, SelectedLiquidCoolingDeviceId))
            liquidCoolingStartupAutoConnectSuppressed = false;
        if (state?.SelectedDeviceId is not { Length: > 0 } device || !MayAutoConnectCooler ||
            !SameCooler(device, SelectedLiquidCoolingDeviceId) || state.IsPriming || state.CanControl != true)
            return new(IsLiquidCoolingConnected, LiquidCoolingConnectionStatusText);

        if (IsLiquidCoolingConnected)
        {
            if (!periodic) liquidCoolingReconnect.RememberConnected(state);
            return new(IsLiquidCoolingConnected, LiquidCoolingConnectionStatusText);
        }
        // Without the connection fields the link is unknown: never connect or repair on such a reply.
        if (!state.HasConnectionReadback) return ControlResult.Rejected(LiquidCoolingConnectionStatusText);
        if (state.Connected)
        {
            if (windowsLiquidCoolingConnected != false || SameCooler(device, attemptedStaleCooler) ||
                (SameCooler(device, deferredCooler) && utcNow() < retryPreflightAfter))
                return ControlResult.Rejected(LiquidCoolingConnectionStatusText);
            attemptedStaleCooler = device;
        }
        else if (!connectSavedDevice) return ControlResult.Rejected(LiquidCoolingConnectionStatusText);

        IsLiquidCoolingBusy = true;
        var result = await ConnectSelectedCoolerAsync(device, false, revision, token);
        if (IsCurrentCoolerRequest(revision))
            ShowStatus(HomeDrawer.LiquidCooling, result.Succeeded ? $"自动连接：{result.Reason}" : result.Reason, KindOf(result));
        return result;
    }

    private async Task ReadCoolingLinkAsync(LiquidCoolingState? state, string source, long revision, CancellationToken token)
    {
        string? id = state is null ? lastLiquidCoolingState?.SelectedDeviceId ?? lastLoggedLink?.Device : state.SelectedDeviceId;
        bool? link = null;
        if (!string.IsNullOrWhiteSpace(id))
        {
            try { link = await quickControlsController!.ReadLiquidCoolingLinkAsync(id, token); }
            catch (Exception exception) when (exception is not OperationCanceledException) { /* Endpoint unavailable. */ }
        }
        if (!IsCurrentCoolerRequest(revision)) return;
        if (!string.IsNullOrWhiteSpace(id))
        {
            bool endpoint = LiquidCoolingDeviceId.IsBluetoothEndpoint(id);
            if (loggedEndpointFormat != endpoint)
                diagnostic?.Invoke("water-link", $"BluetoothLE endpoint={endpoint}");
            loggedEndpointFormat = endpoint;
        }
        var gcu = GcuConnection(state);
        var evidence = (id, gcu, link);
        bool changed = lastLoggedLink != evidence;
        if (source != "periodic" || changed)
            diagnostic?.Invoke("water-link", $"{source}: GCU={gcu?.ToString() ?? "unknown"}; Windows={link?.ToString() ?? "unknown"}");
        lastLoggedLink = evidence;
        nextLinkCheck = utcNow() + TimeSpan.FromSeconds(30);
        bool wasUnavailable = liquidCoolingReadUnavailable;
        ApplyLiquidCooling(state, linkChecked: true, windows: link);
        // The first good read after a failed one also takes its notice away, even when the link never changed.
        if (source != "periodic" || changed || wasUnavailable && !liquidCoolingReadUnavailable)
            ShowStatus(HomeDrawer.LiquidCooling, LiquidCoolingConnectionStatusText, liquidCoolingReadUnavailable ? PageStatusKind.Waiting : PageStatusKind.Ready);
    }

    private async Task<ControlResult> ConnectSelectedCoolerAsync(string device, bool manual, long revision, CancellationToken token)
    {
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(token, liquidCoolingLifetime.Token);
        liquidCoolingConnectCancellation = connecting;
        try
        {
            LiquidCoolingLinkResult result;
            // A failed command is not a failed read: it is reported as itself, the state is read once below and
            // shown as found, and nothing is sent again.
            try { result = await quickControlsController!.RecoverLiquidCoolingLinkAsync(device, manual, connecting.Token); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                diagnostic?.Invoke("water-link", $"{(manual ? "manual" : "auto")} connect failed: {exception.GetType().Name}");
                result = new(false, $"水冷连接命令失败：{exception.Message}");
            }
            if (!IsCurrentCoolerRequest(revision)) return ControlResult.Rejected("水冷重连已取消。");
            if (result.NoCommandIssued && SameCooler(attemptedStaleCooler, device))
            {
                attemptedStaleCooler = null;
                deferredCooler = device;
                retryPreflightAfter = utcNow() + TimeSpan.FromSeconds(30);
            }
            LiquidCoolingState? state;
            try { state = await quickControlsController!.ReadLiquidCoolingAsync(connecting.Token); }
            catch (Exception exception) when (exception is not OperationCanceledException) { state = null; }
            // The layer's confirmation that this cooler is connected is the newest plain answer about its link. A
            // follow-up reply for it without the connection fields does not undo that; a plain answer or another
            // cooler does. What the reply leaves out is taken from the confirming reply.
            var confirmed = result is { Succeeded: true, ConfirmedState: { HasConnectionReadback: true, Connected: true } c } &&
                SameCooler(c.SelectedDeviceId, device) ? c : null;
            if (confirmed is not null && state is { HasConnectionReadback: false } &&
                SameCooler(state.SelectedDeviceId, device) && IsCurrentCoolerRequest(revision))
                ApplyLiquidCooling(confirmed);
            await ReadCoolingLinkAsync(state, manual ? "manual connect" : "auto connect", revision, connecting.Token);
            if (!IsCurrentCoolerRequest(revision)) return ControlResult.Rejected("水冷重连已取消。");
            var sameCooler = SameCooler(device, state?.SelectedDeviceId);
            if (state?.SelectedDeviceId is { Length: > 0 } && !sameCooler)
                return ControlResult.Rejected("水冷设备或控制状态已改变，未继续连接。");
            if (result.Succeeded && sameCooler && IsLiquidCoolingConnected)
            {
                liquidCoolingReconnect.RememberConnected(state!.HasConnectionReadback ? state : confirmed);
                liquidCoolingStartupAutoConnectSuppressed = false;
                return new(true, windowsLiquidCoolingConnected == true
                    ? "Windows 与官方服务均报告水冷已连接。" : "官方报告已连接，蓝牙链路未确认。");
            }
            // A failed command keeps its own message; the state found is already on screen.
            if (!result.Succeeded) return result.AsControlResult();
            return ControlResult.Rejected(state is null ? "水冷状态未确认。" : LiquidCoolingConnectionStatusText);
        }
        finally { if (ReferenceEquals(liquidCoolingConnectCancellation, connecting)) liquidCoolingConnectCancellation = null; }
    }

    private void MarkLiquidCoolingReadUnavailable()
    {
        if (liquidCoolingReadUnavailable) return;
        liquidCoolingReadUnavailable = true;
        IsLiquidCoolingConnected = false;
        lastLiquidCoolingState = null;
        liquidCoolingGcuConnected = null;
        windowsLiquidCoolingConnected = null;
        diagnostic?.Invoke("water-status", "GCU read unavailable");
        ShowStatus(HomeDrawer.LiquidCooling, "水冷状态未确认。", PageStatusKind.Attention);
        OnPropertyChanged(nameof(LiquidCoolingConnectionStatusText));
        OnPropertyChanged(nameof(LiquidCoolingFanStatusText));
        OnPropertyChanged(nameof(LiquidCoolingPumpStatusText));
        OnPropertyChanged(nameof(LiquidCoolingDeviceDetailsText));
        OnPropertyChanged(nameof(HomeLiquidCoolingState));
        RefreshLiquidCoolingActions();
    }

    private void CancelLiquidCoolingRecovery()
    {
        Interlocked.Increment(ref liquidCoolingSelectionRevision);
        pausedCooler = SelectedLiquidCoolingDeviceId;
        liquidCoolingStartupAutoConnectSuppressed = true;
        liquidCoolingReconnect.Cancel();
        try { liquidCoolingConnectCancellation?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
