using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;

namespace RevoHelper.App.Presentation;

// The line under each entry on the home page: what that page is set to now. Only states RevoHelper has already read
// are shown; until then the line says what the page is for, as it did before.
public sealed partial class MainWindowViewModel
{
    private bool winKeyStateKnown;

    public string HomeGpuOutputState => gpuOutputState is not { } state ? UiCopy.GpuOutputSubtitle
        : Localized(state.IsPendingRestart ? "重启后生效" : state.Mode switch
        {
            GpuOutputMode.Hybrid => "混合输出",
            GpuOutputMode.Discrete => "独显直连",
            _ => "纯核显"
        });

    public string HomeLightingState => lightingZoneStates.GetValueOrDefault(LightingZone.Keyboard) is not { Available: true, Configuration: { } keyboard }
        ? UiCopy.LightingSubtitle
        : Localized(!keyboard.Enabled ? "键盘灯已关" : LightingEffectOption.From(keyboard.Effect).Label);

    public string HomeLiquidCoolingState => liquidCoolingReadUnavailable ? UiCopy.LiquidCoolingSubtitle
        : IsLiquidCoolingPriming ? Localized("注水中")
        // The service answered without saying anything about the link.
        : liquidCoolingGcuConnected is null ? UiCopy.LiquidCoolingSubtitle
        : Localized(IsLiquidCoolingConnected ? "已连接" : "未连接");

    public string HomeKeyboardState => !winKeyStateKnown ? UiCopy.KeyboardSubtitle
        : Localized(IsWinKeyEnabled ? "Win 键可用" : "Win 键已锁");

    public string HomeBatteryState => Experiments.Charge switch
    {
        { RecoveryPending: true } => Localized("限充待恢复"),
        { IsEnabled: true, IsHundredSelected: false } charge => Localized($"限充 {charge.SelectedLimitPercent}%"),
        _ => UiCopy.BatterySubtitle
    };

    public string HomeDisplayState => CurrentDisplayRefreshRateHz > 0 ? $"{CurrentDisplayRefreshRateHz} Hz" : UiCopy.DisplaySubtitle;

    public string HomeOtherState => IsShutdownScheduled ? Localized($"{ShutdownDueTimeText} 关机")
        : IsFanBoostEnabled ? Localized("强冷中") : UiCopy.OtherSubtitle;

    private void NotifyHomeTiles()
    {
        OnPropertyChanged(nameof(HomeGpuOutputState));
        OnPropertyChanged(nameof(HomeLightingState));
        OnPropertyChanged(nameof(HomeLiquidCoolingState));
        OnPropertyChanged(nameof(HomeKeyboardState));
        OnPropertyChanged(nameof(HomeBatteryState));
        OnPropertyChanged(nameof(HomeDisplayState));
        OnPropertyChanged(nameof(HomeOtherState));
    }

    /// <summary>
    /// The refresh rate for the display entry, read from Windows once each time the window appears, away from the
    /// window's own thread so it never delays showing it. Nothing is written, and a failed read leaves the entry as it was.
    /// </summary>
    public async Task RefreshHomeDisplayRateAsync()
    {
        if (displayController is null || IsDisplayBusy || !await displayOperationGate.WaitAsync(0)) return;
        try { CurrentDisplayRefreshRateHz = (await Task.Run(() => displayController.ReadAsync(CancellationToken.None).AsTask())).CurrentRefreshRateHz; }
        catch (Exception exception) { TraceControl("display", $"home refresh rate not read: {exception.GetType().Name}"); }
        finally { displayOperationGate.Release(); }
    }

    /// <summary>The temperature the shown fan follows, for the mark on its curve; null when it is not known.</summary>
    public double? FanCurveTemperature
    {
        get
        {
            var kind = showingCpuFan ? DeviceKind.Cpu : DeviceKind.DiscreteGpu;
            return ReadingText.Number(Devices.FirstOrDefault(device => device.Kind == kind)?.Temperature);
        }
    }
}
