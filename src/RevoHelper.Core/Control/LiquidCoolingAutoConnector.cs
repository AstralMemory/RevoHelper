namespace RevoHelper.Core.Control;

public sealed class LiquidCoolingAutoConnector
{
    private readonly Func<CancellationToken, ValueTask<LiquidCoolingState?>> readState;
    private readonly Func<CancellationToken, ValueTask<ControlResult>> connect;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly int maxReadAttempts;
    private readonly TimeSpan retryDelay;

    public LiquidCoolingAutoConnector(
        Func<CancellationToken, ValueTask<LiquidCoolingState?>> readState,
        Func<CancellationToken, ValueTask<ControlResult>> connect,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        int maxReadAttempts = 12,
        TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(readState);
        ArgumentNullException.ThrowIfNull(connect);
        if (maxReadAttempts < 1) throw new ArgumentOutOfRangeException(nameof(maxReadAttempts));

        this.readState = readState;
        this.connect = connect;
        this.delay = delay ?? Task.Delay;
        this.maxReadAttempts = maxReadAttempts;
        this.retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(500);
    }

    public async ValueTask<LiquidCoolingState?> ReadReadyStateAsync(CancellationToken cancellationToken)
    {
        LiquidCoolingState? state = null;
        Exception? failure = null;
        for (var attempt = 0; attempt < maxReadAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                state = await readState(cancellationToken).ConfigureAwait(false);
                failure = null;
                // A reply without the connection fields says nothing about the link, so it is not ready to act on.
                if (state is not null && (state.Connected || state.IsPriming ||
                    string.IsNullOrWhiteSpace(state.SelectedDeviceId) ||
                    state.HasConnectionReadback && state.CanControl == true))
                    return state;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failure = exception;
                state = null;
            }
            if (attempt < maxReadAttempts - 1)
                await delay(retryDelay, cancellationToken).ConfigureAwait(false);
        }

        if (failure is not null) throw new InvalidOperationException($"GCU 水冷控制通道未就绪：{failure.Message}", failure);
        return state;
    }

    public async Task<ControlResult> TryConnectAsync(CancellationToken cancellationToken)
    {
        LiquidCoolingState? state;
        try { state = await ReadReadyStateAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { return ControlResult.Rejected(exception.Message); }

        if (state?.Connected == true)
            return new(true, "水冷设备已经连接，无需重复发送连接命令。");
        if (state?.IsPriming == true)
            return ControlResult.Rejected("水冷设备处于注水模式，自动连接未执行。");
        if (state is not null && string.IsNullOrWhiteSpace(state.SelectedDeviceId))
            return ControlResult.Rejected("尚未保存水冷设备；请首次手动扫描、选择并连接一次。");
        if (state is { HasConnectionReadback: false })
            return ControlResult.Rejected("GCU 未返回水冷连接状态，未发送连接命令。");
        if (state?.CanControl != true)
            return ControlResult.Rejected("GCU 在限定时间内未返回水冷状态或状态暂不可控制，未发送连接命令。");
        try { return await connect(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { return ControlResult.Rejected($"水冷自动连接失败：{exception.Message}"); }
    }
}
