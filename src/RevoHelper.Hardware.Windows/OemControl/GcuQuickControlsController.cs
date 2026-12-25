using System.Collections.Concurrent;
using RevoHelper.Core.Control;

namespace RevoHelper.Hardware.Windows.OemControl;

public sealed class GcuQuickControlsController : IQuickControlsController
{
    private readonly Action<string, string>? diagnostic;
    private readonly Func<string, CancellationToken, Task<bool?>> readLink;
    private readonly IGcuQuickControlsChannel channel;
    private readonly Func<TimeSpan, CancellationToken, Task> verificationDelay;
    private readonly SemaphoreSlim liquidCoolingOperationLock = new(1, 1);
    private readonly SemaphoreSlim keyboardLightingLock = new(1, 1);
    // Turning the LOGO off can also turn the coast light bar off, so they share one lock.
    private readonly SemaphoreSlim lightbarLightingLock = new(1, 1);
    private readonly SemaphoreSlim waterLightingLock = new(1, 1);
    private readonly ConcurrentDictionary<LightingZone, LightingZoneState> lightingZoneCache = new();

    public GcuQuickControlsController(
        IGcuQuickControlsChannel channel,
        Func<TimeSpan, CancellationToken, Task>? verificationDelay = null,
        Func<string, CancellationToken, Task<bool?>>? readLink = null, Action<string, string>? diagnostic = null)
    {
        this.diagnostic = diagnostic;
        this.readLink = readLink ?? new Discovery.WindowsBluetoothLink().ReadAsync;
        this.channel = channel;
        this.verificationDelay = verificationDelay ?? Task.Delay;
    }

    public async ValueTask<ShortcutState?> ReadShortcutsAsync(CancellationToken cancellationToken) =>
        GcuQuickControlsStatusParser.ParseShortcuts(await channel.ReadSettingStatusAsync(cancellationToken).ConfigureAwait(false));

    public async ValueTask<SystemToggleState?> ReadSystemTogglesAsync(CancellationToken cancellationToken) =>
        (await ReadSystemToggleAnswerAsync(cancellationToken).ConfigureAwait(false))?.State;

    // Both answers merged, as shown, and the touchpad as Settings/DeviceSwitchItemStatus alone gives it: the
    // touchpad is switched only from that answer, since Setting/Status has not been shown to speak for it.
    private sealed record SystemToggleAnswer(SystemToggleState? State, bool? DeviceTouchpad)
    {
        public bool? For(SystemToggleControl control) =>
            control == SystemToggleControl.Touchpad ? DeviceTouchpad : ReadSystemToggle(State, control);
    }

    // What a switch is checked against before and after its command. The touchpad reads its own answer alone and
    // is compared as soon as that comes: waiting for the unrelated Setting/Status as well would give the touchpad
    // time to change after it was read.
    private ValueTask<SystemToggleAnswer?> ReadAnswerForAsync(SystemToggleControl control, CancellationToken cancellationToken) =>
        control == SystemToggleControl.Touchpad
            ? ReadTouchpadAnswerAsync(cancellationToken)
            : ReadSystemToggleAnswerAsync(cancellationToken);

    private async ValueTask<SystemToggleAnswer?> ReadTouchpadAnswerAsync(CancellationToken cancellationToken)
    {
        var device = await ReadIndependentChannelAsync("设备开关状态",
            () => channel.ReadDeviceSwitchStatusAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var state = device.Failure is null ? GcuQuickControlsStatusParser.ParseSystemToggles(device.Value ?? "{}") : null;
        var warnings = ReadWarnings(device.Failure);
        return new(state is null && warnings.Length == 0
                ? null
                : (state ?? new(null, null, null, null, null)) with { ReadWarnings = warnings },
            state?.TouchpadEnabled);
    }

    private async ValueTask<SystemToggleAnswer?> ReadSystemToggleAnswerAsync(CancellationToken cancellationToken)
    {
        var device = await ReadIndependentChannelAsync("设备开关状态",
            () => channel.ReadDeviceSwitchStatusAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var setting = await ReadIndependentChannelAsync("快捷设置状态",
            () => channel.ReadSettingStatusAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var warnings = ReadWarnings(device.Failure, setting.Failure);
        if (device.Failure is not null && setting.Failure is not null)
            throw new InvalidOperationException(string.Join("；", warnings));

        var deviceState = GcuQuickControlsStatusParser.ParseSystemToggles(device.Value ?? "{}");
        var state = GcuQuickControlsStatusParser.MergeSystemToggles(
            deviceState, GcuQuickControlsStatusParser.ParseSystemToggles(setting.Value ?? "{}"));
        return new(state is null && warnings.Length == 0
                ? null
                : (state ?? new(null, null, null, null, null)) with { ReadWarnings = warnings },
            deviceState?.TouchpadEnabled);
    }

    public async ValueTask<PowerSettingsState?> ReadPowerSettingsAsync(CancellationToken cancellationToken)
    {
        var setting = await ReadIndependentChannelAsync("电源设置状态",
            () => channel.ReadSettingStatusAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var chargeLimit = await ReadIndependentChannelAsync("充电上限状态",
            () => channel.ReadBatteryChargeLimitAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var warnings = ReadWarnings(setting.Failure, chargeLimit.Failure);
        if (setting.Failure is not null && chargeLimit.Failure is not null)
            throw new InvalidOperationException(string.Join("；", warnings));

        var state = GcuQuickControlsStatusParser.ParsePowerSettings(setting.Value ?? "{}", chargeLimit.Value);
        if (state is null && warnings.Length == 0) return null;
        return (state ?? new(null, false, null, null, null, null, null)) with
        {
            ReadWarnings = warnings,
            SettingStatusReadSucceeded = setting.Failure is null
        };
    }

    private static async ValueTask<(T? Value, string? Failure)> ReadIndependentChannelAsync<T>(
        string label, Func<ValueTask<T>> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return (await read().ConfigureAwait(false), null); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (default, $"{label}读取失败：{exception.Message}");
        }
    }

    private static string[] ReadWarnings(params string?[] failures) =>
        failures.OfType<string>().ToArray();

    private static ControlResult WithReadWarnings(ControlResult result, IReadOnlyList<string>? warnings) =>
        warnings is { Count: > 0 }
            ? result with { Reason = $"{result.Reason} 部分状态未读取：{string.Join("；", warnings)}" }
            : result;

    public async ValueTask<KeyboardLightingState?> ReadKeyboardLightingAsync(CancellationToken cancellationToken) =>
        GcuQuickControlsStatusParser.ParseKeyboardLighting(await channel.ReadKeyboardStatusAsync(cancellationToken).ConfigureAwait(false));

    public async ValueTask<LightingZoneState?> ReadLightingZoneAsync(
        LightingZone zone,
        CancellationToken cancellationToken)
    {
        try
        {
            var state = MergeLightingState(
                lightingZoneCache.GetValueOrDefault(zone),
                GcuQuickControlsStatusParser.ParseLightingZone(
                zone,
                await channel.ReadLightingStatusAsync(zone, cancellationToken).ConfigureAwait(false)));
            if (state is not null) lightingZoneCache[zone] = state;
            return state;
        }
        catch (TimeoutException)
        {
            return new(false, null, null, []);
        }
    }

    public async ValueTask<BatteryProtectionState?> ReadBatteryProtectionAsync(CancellationToken cancellationToken) =>
        GcuQuickControlsStatusParser.ParseBatteryProtection(await channel.ReadBatteryProtectionAsync(cancellationToken).ConfigureAwait(false));

    public async ValueTask<DisplayFeatureState?> ReadDisplayFeaturesAsync(CancellationToken cancellationToken) =>
        GcuQuickControlsStatusParser.ParseDisplayFeatures(await channel.ReadSettingStatusAsync(cancellationToken).ConfigureAwait(false));

    public async ValueTask<LiquidCoolingState?> ReadLiquidCoolingAsync(CancellationToken cancellationToken) =>
        GcuQuickControlsStatusParser.ParseLiquidCooling(await channel.ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false));

    public ValueTask<LiquidCoolingState?> ScanLiquidCoolingDevicesAsync(CancellationToken cancellationToken) =>
        WaitForLiquidCoolingStateAsync(
            state => state?.Connected == true || state?.Devices.Count > 0 ||
                !string.IsNullOrWhiteSpace(state?.SelectedDeviceId),
            cancellationToken);

    // The official console and the hotkeys change these switches too, so the state this app last showed can be
    // stale. Each write first reads the switch afresh and sends nothing when it is already where the user wants
    // it: should the service flip the switch on any command, a second command would turn it straight back.
    public async ValueTask<ControlResult> SetShortcutAsync(ShortcutControl control, bool enabled, CancellationToken cancellationToken)
    {
        var beforePayload = await ReadBeforeWriteAsync<string>(
            async () => await channel.ReadSettingStatusAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        var before = beforePayload is null ? null : GcuQuickControlsStatusParser.ParseShortcut(beforePayload, control);
        if (before == enabled)
        {
            diagnostic?.Invoke("quick-toggle", $"{control} target={OnOff(enabled)} already; nothing sent");
            return new(true, $"{ShortcutLabel(control)}当前已{(enabled ? "启用" : "禁用")}，已同步显示。");
        }

        await channel.WriteSettingAsync(GcuQuickControlsCommand.Shortcut(control, enabled), cancellationToken).ConfigureAwait(false);
        // Setting/Status is shared, so the first packet may carry other settings only: read until it names this key.
        bool? actual = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var payload = await channel.ReadSettingStatusAsync(cancellationToken).ConfigureAwait(false);
            actual = GcuQuickControlsStatusParser.ParseShortcut(payload, control) ?? actual;
            if (actual == enabled) break;
            if (attempt < 4) await verificationDelay(TimeSpan.FromMilliseconds(180), cancellationToken).ConfigureAwait(false);
        }
        diagnostic?.Invoke("quick-toggle", $"{control} target={OnOff(enabled)} before={OnOff(before)} after={OnOff(actual)}");
        return actual == enabled
            ? new(true, $"{ShortcutLabel(control)}已{(enabled ? "启用" : "禁用")}并回读确认。")
            : ControlResult.Rejected($"{ShortcutLabel(control)}写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SetSystemToggleAsync(
        SystemToggleControl control, bool enabled, CancellationToken cancellationToken)
    {
        var beforeAnswer = await ReadBeforeWriteAsync(
            () => ReadAnswerForAsync(control, cancellationToken), cancellationToken).ConfigureAwait(false);
        var beforeState = beforeAnswer?.State;
        var before = beforeAnswer?.For(control);
        if (before == enabled)
        {
            diagnostic?.Invoke("quick-toggle", $"{control} target={OnOff(enabled)} already; nothing sent");
            return WithReadWarnings(
                new(true, $"{SystemToggleLabel(control)}当前已{(enabled ? "开启" : "关闭")}，已同步显示。"),
                beforeState?.ReadWarnings);
        }
        // The service's touchpad code is protected, so whether it looks at the state before it acts is unknown,
        // and a command sent blind could flip the touchpad the wrong way. Like the official console, the
        // touchpad is switched only from a state read just now.
        if (control == SystemToggleControl.Touchpad && before is null)
        {
            diagnostic?.Invoke("quick-toggle", $"{control} target={OnOff(enabled)} before=unknown; nothing sent");
            return WithReadWarnings(
                ControlResult.Rejected("未能读取触摸板当前状态，未发送命令，以免把开关切反。请稍后重试。"),
                beforeState?.ReadWarnings);
        }

        await channel.WriteSettingAsync(GcuQuickControlsCommand.SystemToggle(control, enabled), cancellationToken).ConfigureAwait(false);
        var slowRadioTransition = control == SystemToggleControl.Bluetooth;
        var answer = await WaitForSystemTogglesAsync(
                control,
                candidate => candidate?.For(control) == enabled,
                slowRadioTransition ? 15 : 5,
                slowRadioTransition ? TimeSpan.FromMilliseconds(400) : TimeSpan.FromMilliseconds(180),
                cancellationToken)
            .ConfigureAwait(false);
        var state = answer?.State;
        var actual = answer?.For(control);
        diagnostic?.Invoke("quick-toggle", $"{control} target={OnOff(enabled)} before={OnOff(before)} after={OnOff(actual)}");
        return WithReadWarnings(actual == enabled
            ? new(true, $"{SystemToggleLabel(control)}已{(enabled ? "开启" : "关闭")}并回读确认。")
            : actual is null
                ? ControlResult.Rejected($"{SystemToggleLabel(control)}命令已发送，但设备状态接口未返回该项，无法确认实际状态。")
                : ControlResult.Rejected($"{SystemToggleLabel(control)}写入后未得到目标状态回读。"), state?.ReadWarnings);
    }

    public async ValueTask<ControlResult> SetPowerToggleAsync(
        PowerToggleControl control, bool enabled, CancellationToken cancellationToken)
    {
        await channel.WriteSettingAsync(GcuQuickControlsCommand.PowerToggle(control, enabled), cancellationToken).ConfigureAwait(false);
        var state = await WaitForPowerSettingsAsync(candidate => ReadPowerToggle(candidate, control) == enabled, cancellationToken)
            .ConfigureAwait(false);
        var actual = ReadPowerToggle(state, control);
        return WithReadWarnings(actual == enabled
            ? new(true, $"{PowerToggleLabel(control)}已{(enabled ? "开启" : "关闭")}并回读确认。")
            : actual is null
                ? ControlResult.Rejected($"{PowerToggleLabel(control)}命令已发送，但 OEM 状态未返回该项，无法确认实际状态。")
                : ControlResult.Rejected($"{PowerToggleLabel(control)}写入后未得到目标状态回读。"), state?.ReadWarnings);
    }

    public async ValueTask<ControlResult> SetDeepSleepAsync(bool enabled, int minutes, CancellationToken cancellationToken)
    {
        if (minutes is < 5 or > 120) return ControlResult.Rejected("深度睡眠等待时间必须在 5–120 分钟之间。");
        await channel.WriteSettingAsync(GcuQuickControlsCommand.DeepSleep(enabled, minutes), cancellationToken).ConfigureAwait(false);
        var state = await WaitForPowerSettingsAsync(candidate =>
            candidate?.DeepSleepEnabled == enabled && (!enabled || candidate.DeepSleepMinutes == minutes), cancellationToken)
            .ConfigureAwait(false);
        return WithReadWarnings(state?.DeepSleepEnabled == enabled && (!enabled || state.DeepSleepMinutes == minutes)
            ? new(true, $"深度睡眠已{(enabled ? $"开启（{minutes} 分钟）" : "关闭")}并回读确认。")
            : ControlResult.Rejected("深度睡眠写入后未得到目标状态回读。"), state?.ReadWarnings);
    }

    public async ValueTask<ControlResult> SetBatteryChargeLimitAsync(int percent, CancellationToken cancellationToken)
    {
        if (percent is < 50 or > 100) return ControlResult.Rejected("充电上限必须在 50%–100% 之间。");
        await channel.WriteBatteryChargeLimitAsync(GcuQuickControlsCommand.BatteryChargeLimit(percent), cancellationToken)
            .ConfigureAwait(false);
        int? actual = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            actual = await channel.ReadBatteryChargeLimitAsync(cancellationToken).ConfigureAwait(false);
            if (actual == percent) return new(true, $"充电上限已设为 {percent}% 并从 OEM 状态回读确认。");
            if (attempt < 5) await verificationDelay(TimeSpan.FromMilliseconds(220), cancellationToken).ConfigureAwait(false);
        }
        return actual is null
            ? ControlResult.Rejected("此机型未返回 BatteryChargingLimit，无法确认充电上限。")
            : ControlResult.Rejected($"充电上限写入后回读为 {actual}%，未达到 {percent}%。");
    }

    public async ValueTask<ControlResult> SetKeyboardLightingAsync(bool enabled, CancellationToken cancellationToken)
    {
        await channel.WriteKeyboardAsync(GcuQuickControlsCommand.KeyboardBacklight(enabled), cancellationToken).ConfigureAwait(false);
        var state = await ReadKeyboardLightingAsync(cancellationToken).ConfigureAwait(false);
        return state?.Enabled == enabled
            ? new(true, $"键盘背光已{(enabled ? "开启" : "关闭")}并回读确认。")
            : ControlResult.Rejected("键盘背光写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SetLightingZonePowerAsync(
        LightingZone zone, bool enabled, CancellationToken cancellationToken)
    {
        var zoneLock = LightingLockFor(zone);
        await zoneLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await SetLightingZonePowerCoreAsync(zone, enabled, cancellationToken).ConfigureAwait(false); }
        finally { zoneLock.Release(); }
    }

    private async ValueTask<ControlResult> SetLightingZonePowerCoreAsync(
        LightingZone zone,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var baseline = lightingZoneCache.GetValueOrDefault(zone);
        if (baseline?.Available != true)
            baseline = await ReadLightingZoneAsync(zone, cancellationToken).ConfigureAwait(false);
        if (baseline?.Available != true)
            return ControlResult.Rejected($"未从官方状态主题发现{LightingZoneLabel(zone)}，未发送命令。");

        if (zone == LightingZone.LiquidCooler)
        {
            if (baseline.Configuration is not { } waterConfiguration)
                return ControlResult.Rejected("水冷灯未返回当前配置，无法安全切换总开关。");
            return await ApplyLightingZoneCoreAsync(
                waterConfiguration with { Enabled = enabled }, cancellationToken).ConfigureAwait(false);
        }

        if (enabled && zone is LightingZone.CoastLightbar or LightingZone.Logo)
        {
            if (baseline.Configuration is not { } currentConfiguration)
                return ControlResult.Rejected($"{LightingZoneLabel(zone)}未返回当前配置，无法建立可见的开启状态。");
            return await ApplyLightingZoneCoreAsync(
                EnsureVisibleLightingConfiguration(currentConfiguration with { Enabled = true }, baseline.HasDetailedConfiguration),
                cancellationToken).ConfigureAwait(false);
        }

        if (zone == LightingZone.Logo && !enabled)
            return await TurnOffLogoPreservingCoastAsync(cancellationToken).ConfigureAwait(false);

        var readbackPayload = await channel.WriteLightingAndReadStatusAsync(
            zone,
            GcuQuickControlsCommand.KeyboardBacklight(enabled),
            cancellationToken).ConfigureAwait(false);
        var parsed = await SettleLightingPowerAsync(zone, baseline,
            GcuQuickControlsStatusParser.ParseLightingZone(zone, readbackPayload), enabled, cancellationToken).ConfigureAwait(false);
        var state = MergeLightingState(baseline, parsed);
        if (state is not null) lightingZoneCache[zone] = state;
        return state?.Configuration?.Enabled == enabled
            ? new(true, $"{LightingZoneLabel(zone)}已{(enabled ? "开启" : "关闭")}并回读确认。")
            : ControlResult.Rejected($"{LightingZoneLabel(zone)}电源写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> ApplyLightingZoneAsync(
        LightingZoneConfiguration configuration, CancellationToken cancellationToken)
    {
        var zoneLock = LightingLockFor(configuration.Zone);
        await zoneLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ApplyLightingZoneCoreAsync(configuration, cancellationToken).ConfigureAwait(false); }
        finally { zoneLock.Release(); }
    }

    private SemaphoreSlim LightingLockFor(LightingZone zone) => zone switch
    {
        LightingZone.Keyboard => keyboardLightingLock,
        LightingZone.CoastLightbar or LightingZone.Logo => lightbarLightingLock,
        _ => waterLightingLock
    };

    private async ValueTask<ControlResult> ApplyLightingZoneCoreAsync(
        LightingZoneConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (configuration.Brightness is < 0 or > 4 || configuration.Speed is < 1 or > 4)
            return ControlResult.Rejected("灯光亮度必须为 0–4，速度必须为 1–4。");

        var baseline = lightingZoneCache.GetValueOrDefault(configuration.Zone);
        if (baseline?.Available != true)
            baseline = await ReadLightingZoneAsync(configuration.Zone, cancellationToken).ConfigureAwait(false);
        if (baseline?.Available != true)
            return ControlResult.Rejected($"未从官方状态主题发现{LightingZoneLabel(configuration.Zone)}，未发送命令。");
        if (configuration.Zone == LightingZone.Logo && !configuration.Enabled)
            return await TurnOffLogoPreservingCoastAsync(cancellationToken).ConfigureAwait(false);
        // SetPower alone leaves a running effect untouched, so a default that can be expressed as an
        // effect is written as one. Keyboards without RGB effects keep the power command below.
        if (configuration.Enabled && configuration.Zone == LightingZone.Keyboard &&
            configuration.Effect == RevoHelper.Core.Control.LightingEffect.OemDefault &&
            baseline.SupportedEffects.Contains(RevoHelper.Core.Control.LightingEffect.Rainbow))
            configuration = configuration with
            {
                Effect = RevoHelper.Core.Control.LightingEffect.Rainbow,
                Brightness = OemDefaultKeyboardBrightness,
                Speed = OemDefaultKeyboardSpeed,
                Direction = LightingDirection.None
            };
        if (configuration.Effect != RevoHelper.Core.Control.LightingEffect.OemDefault &&
            !baseline.SupportedEffects.Contains(configuration.Effect))
            return ControlResult.Rejected($"当前{LightingZoneLabel(configuration.Zone)}不支持 {configuration.Effect} 灯效。");

        if (configuration.Enabled &&
            configuration.Zone is LightingZone.CoastLightbar or LightingZone.Logo)
            configuration = EnsureVisibleLightingConfiguration(configuration, true);
        else if (configuration.Enabled &&
                 configuration.Zone == LightingZone.LiquidCooler &&
                 configuration.Effect == RevoHelper.Core.Control.LightingEffect.Static &&
                 configuration.Color == new LightingRgb(0, 0, 0))
            configuration = configuration with { Color = new(0, 176, 255) };

        if (configuration.Enabled &&
            configuration.Zone is LightingZone.CoastLightbar or LightingZone.Logo)
        {
            await channel.WriteLightingAsync(
                configuration.Zone,
                GcuQuickControlsCommand.KeyboardBacklight(true),
                cancellationToken).ConfigureAwait(false);
        }

        if (configuration.Zone == LightingZone.LiquidCooler)
        {
            foreach (var dynamicEffect in new[]
                     {
                         RevoHelper.Core.Control.LightingEffect.Breathing,
                         RevoHelper.Core.Control.LightingEffect.Colorful,
                         RevoHelper.Core.Control.LightingEffect.Rotate
                     })
            {
                await channel.WriteLightingAsync(
                    LightingZone.LiquidCooler,
                    GcuQuickControlsCommand.WaterEffectOff(dynamicEffect),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        // SetEffectALL changes the stored effect but does not enable the keyboard's
        // independent power switch. A cached On state must not skip this command.
        if (configuration.Enabled && configuration.Zone == LightingZone.Keyboard &&
            configuration.Effect != RevoHelper.Core.Control.LightingEffect.OemDefault)
            await channel.WriteLightingAsync(LightingZone.Keyboard,
                GcuQuickControlsCommand.KeyboardBacklight(true), cancellationToken).ConfigureAwait(false);

        var effectPayload = GcuQuickControlsCommand.LightingEffect(configuration);
        string readbackPayload;
        if (configuration.Enabled &&
            configuration.Zone is LightingZone.CoastLightbar or LightingZone.Logo)
        {
            await channel.WriteLightingAsync(configuration.Zone, effectPayload, cancellationToken)
                .ConfigureAwait(false);
            readbackPayload = await channel.WriteLightingAndReadStatusAsync(
                configuration.Zone,
                GcuQuickControlsCommand.KeyboardBacklight(true),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            readbackPayload = await channel.WriteLightingAndReadStatusAsync(
                configuration.Zone,
                effectPayload,
                cancellationToken).ConfigureAwait(false);
        }
        var parsedState = GcuQuickControlsStatusParser.ParseLightingZone(configuration.Zone, readbackPayload);
        if (configuration.Enabled &&
            configuration.Zone is LightingZone.CoastLightbar or LightingZone.Logo)
            parsedState = await SettleLightingPowerAsync(configuration.Zone, baseline, parsedState, true, cancellationToken)
                .ConfigureAwait(false);
        var state = MergeLightingState(baseline, parsedState);
        var reportedFields = parsedState?.EffectiveReportedFields ?? LightingReportedFields.None;
        var sparseEffectAccepted = reportedFields.HasFlag(LightingReportedFields.Power) &&
                                   (reportedFields & ~(LightingReportedFields.Power | LightingReportedFields.Brightness)) == 0 &&
                                   parsedState?.Configuration?.Enabled == configuration.Enabled &&
                                   (!configuration.Enabled || !reportedFields.HasFlag(LightingReportedFields.Brightness) ||
                                    parsedState.Configuration.Brightness == configuration.Brightness);
        if (sparseEffectAccepted)
        {
            state = new(
                true,
                parsedState!.HardwareType ?? baseline.HardwareType,
                configuration,
                parsedState.SupportedEffects.Count > 0 ? parsedState.SupportedEffects : baseline.SupportedEffects,
                false);
        }

        if (configuration.Enabled &&
            configuration.Zone is LightingZone.CoastLightbar or LightingZone.Logo)
        {
            if (state?.Configuration?.Enabled != true)
                return ControlResult.Rejected(
                    $"{LightingZoneLabel(configuration.Zone)}灯效已发送，但最终开启状态未得到回读确认。");
        }

        if (state is not null) lightingZoneCache[configuration.Zone] = state;
        if (sparseEffectAccepted)
            return new(true,
                $"{LightingZoneLabel(configuration.Zone)}命令已发送；仅确认电源已{(configuration.Enabled ? "开启" : "关闭")}，灯效与颜色未回报，请观察实体灯。")
            {
                PartlyConfirmed = true
            };
        if (LightingMatches(state?.Configuration, configuration))
            return new(true, $"{LightingZoneLabel(configuration.Zone)}灯效已应用并回读确认。");

        // The first status can be the echo of the power command sent just before this
        // write, which still shows the previous effect. Ask once more before judging.
        await verificationDelay(TimeSpan.FromMilliseconds(350), cancellationToken).ConfigureAwait(false);
        var settledState = await ReadLightingZoneAsync(configuration.Zone, cancellationToken).ConfigureAwait(false);
        var settled = settledState?.Configuration;
        if (LightingMatches(settled, configuration))
            return new(true, $"{LightingZoneLabel(configuration.Zone)}灯效已应用并回读确认。");

        var parameters = settled is null ? [] : UnconfirmedLightingParameters(settled, configuration);
        var detail = settled is null
            ? "no readback"
            : $"expected {configuration.Effect} enabled={configuration.Enabled}, read {settled.Effect} enabled={settled.Enabled} rawSpeed={settledState?.RawSpeed?.ToString() ?? "none"}; " +
              string.Join(", ", parameters.Select(parameter => $"{parameter.Name} expected {parameter.Expected} read {parameter.Actual}"));
        // Power and effect are what the user chose and can see; a parameter that does not
        // read back is reported as unconfirmed rather than as a failed write.
        if (settled?.Enabled == configuration.Enabled && settled.Effect == configuration.Effect)
            return new(true,
                $"{LightingZoneLabel(configuration.Zone)}灯效已确认；{string.Join("、", parameters.Select(parameter => parameter.Name))}未回读确认，请以实际灯光为准。")
            {
                UnconfirmedDetail = detail,
                PartlyConfirmed = true
            };
        return ControlResult.Rejected(
            $"{LightingZoneLabel(configuration.Zone)}命令已发送，但回读未匹配目标状态，未确认生效。") with
        {
            UnconfirmedDetail = detail
        };
    }

    private async ValueTask<ControlResult> TurnOffLogoPreservingCoastAsync(CancellationToken cancellationToken)
    {
        // Use fresh, explicitly reported power, never an old merged cache or a guessed default.
        LightingZoneState? coast = null;
        try
        {
            coast = GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.CoastLightbar,
                await channel.ReadLightingStatusAsync(LightingZone.CoastLightbar, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { }
        var preserveCoast = coast?.EffectiveReportedFields.HasFlag(LightingReportedFields.Power) == true &&
                            coast.Configuration?.Enabled == true;
        string? failure = null;
        try
        {
            var logo = await SettleLightingPowerAsync(LightingZone.Logo, null,
                GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.Logo,
                    await channel.WriteLightingAndReadStatusAsync(LightingZone.Logo,
                        GcuQuickControlsCommand.KeyboardBacklight(false), cancellationToken).ConfigureAwait(false)),
                false, cancellationToken).ConfigureAwait(false);
            if (logo is not null) lightingZoneCache[LightingZone.Logo] = logo;
            if (logo?.Configuration?.Enabled != false) failure = "LOGO 关闭未得到回读确认。";
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { failure = $"LOGO 关闭回读失败：{exception.Message}"; }
        // The OEM command can blank the physical coast strip without changing its saved On flag.
        // Reassert power only: do not reset its color/effect or turn an originally-off strip on.
        if (preserveCoast)
        {
            try
            {
                var restored = await SettleLightingPowerAsync(LightingZone.CoastLightbar, coast,
                    GcuQuickControlsStatusParser.ParseLightingZone(LightingZone.CoastLightbar,
                        await channel.WriteLightingAndReadStatusAsync(LightingZone.CoastLightbar,
                            GcuQuickControlsCommand.KeyboardBacklight(true), cancellationToken).ConfigureAwait(false)),
                    true, cancellationToken).ConfigureAwait(false);
                if (restored is not null) lightingZoneCache[LightingZone.CoastLightbar] = MergeLightingState(coast, restored)!;
                if (restored?.Configuration?.Enabled != true) failure = "LOGO 关闭已请求，但海岸灯补偿未得到回读确认。";
            }
            catch (Exception exception) when (exception is not OperationCanceledException) { failure = $"海岸灯补偿失败：{exception.Message}"; }
        }
        return failure is not null ? ControlResult.Rejected(failure) : new(true, preserveCoast
            ? "LOGO 已关闭，已补发海岸灯开启命令；请以实体灯为准。"
            : "LOGO 已关闭，未改动海岸灯开关。");
    }

    public async ValueTask<ControlResult> SetLightingSleepTimerAsync(int seconds, CancellationToken cancellationToken)
    {
        if (!LightingProfileCatalog.OfficialSleepSeconds.Contains(seconds))
            return ControlResult.Rejected("灯效休眠时间不是官方支持的档位，未发送命令。");
        await channel.WriteSettingAsync(GcuQuickControlsCommand.LightingSleepTimer(seconds), cancellationToken)
            .ConfigureAwait(false);

        int? actual = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            actual = GcuQuickControlsStatusParser.ParseLightingSleepTimer(
                await channel.ReadSettingStatusAsync(cancellationToken).ConfigureAwait(false));
            if (actual == seconds)
                return new(true, seconds == 0
                    ? "键盘与灯带自动休眠已关闭并回读确认。"
                    : $"键盘与灯带自动熄灯档位 {FormatLightingSleepSeconds(seconds)} 已回读确认。");
            if (attempt < 2)
                await verificationDelay(TimeSpan.FromMilliseconds(160), cancellationToken).ConfigureAwait(false);
        }

        return ControlResult.Rejected(actual is null
            ? "休眠命令已发送，但官方状态未返回 CloseTimer，无法确认。"
            : $"休眠命令已发送，但官方状态仍为 {actual}，未确认生效。");
    }

    private static string FormatLightingSleepSeconds(int seconds) => seconds < 60
        ? $"{seconds} 秒"
        : seconds % 3600 == 0
            ? $"{seconds / 3600} 小时"
            : $"{seconds / 60} 分钟";

    public async ValueTask<ControlResult> SetBatteryProtectionAsync(BatteryProtectionMode mode, CancellationToken cancellationToken)
    {
        await channel.WriteBatteryProtectionAsync(GcuQuickControlsCommand.BatteryProtection(mode), cancellationToken).ConfigureAwait(false);
        var state = await ReadBatteryProtectionAsync(cancellationToken).ConfigureAwait(false);
        return state?.Mode == mode
            ? new(true, "电池保护模式已应用并回读确认。")
            : ControlResult.Rejected("电池保护模式写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SetDisplayColorAsync(DisplayColorMode mode, CancellationToken cancellationToken)
    {
        await channel.WriteSettingAsync(GcuQuickControlsCommand.DisplayColor(mode), cancellationToken).ConfigureAwait(false);
        var state = await WaitForDisplayFeaturesAsync(
            candidate => candidate?.ColorCalibrationEnabled != false && candidate?.ColorMode == mode ||
                         IsColorCalibrationFailure(candidate?.ColorCalibrationResultCode),
            cancellationToken).ConfigureAwait(false);
        if (IsColorCalibrationFailure(state?.ColorCalibrationResultCode))
            return ControlResult.Rejected($"{DisplayColorLabel(mode)} 色域应用失败：{state!.ColorCalibrationResultCode}。");
        return state?.ColorCalibrationEnabled != false && state?.ColorMode == mode
            ? new(true, $"{DisplayColorLabel(mode)} 色域已应用并回读确认。")
            : new(true, $"{DisplayColorLabel(mode)} 色域命令已提交，官方 ICC 校准流程仍在处理。");
    }

    public async ValueTask<ControlResult> SetDisplayColorEnabledAsync(
        bool enabled,
        DisplayColorMode mode,
        CancellationToken cancellationToken)
    {
        await channel.WriteSettingAsync(GcuQuickControlsCommand.DisplayColorEnabled(enabled, mode), cancellationToken).ConfigureAwait(false);
        var state = await WaitForDisplayFeaturesAsync(
            candidate => candidate?.ColorCalibrationEnabled == enabled &&
                         (!enabled || candidate.ColorMode == mode) ||
                         IsColorCalibrationFailure(candidate?.ColorCalibrationResultCode),
            cancellationToken).ConfigureAwait(false);
        if (IsColorCalibrationFailure(state?.ColorCalibrationResultCode))
            return ControlResult.Rejected($"色彩管理应用失败：{state!.ColorCalibrationResultCode}。");
        return state?.ColorCalibrationEnabled == enabled && (!enabled || state.ColorMode == mode)
            ? new(true, enabled
                ? $"色彩管理已开启，{DisplayColorLabel(mode)} 色域已回读确认。"
                : "色彩管理已关闭并回读确认。")
            : new(true, enabled
                ? $"色彩管理与 {DisplayColorLabel(mode)} 色域命令已提交，官方 ICC 校准流程仍在处理。"
                : "关闭色彩管理命令已提交，官方状态仍在更新。");
    }

    public async ValueTask<ControlResult> SetLocalDimmingAsync(bool enabled, CancellationToken cancellationToken)
    {
        await channel.WriteSettingAsync(GcuQuickControlsCommand.LocalDimming(enabled), cancellationToken).ConfigureAwait(false);
        var state = await WaitForDisplayFeaturesAsync(
            candidate => candidate?.LocalDimmingEnabled == enabled,
            cancellationToken).ConfigureAwait(false);
        return state?.LocalDimmingEnabled == enabled
            ? new(true, $"Mini LED 局部调光已{(enabled ? "开启" : "关闭")}并回读确认。")
            : ControlResult.Rejected("Mini LED 局部调光写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SetLiquidCoolingFanAsync(LiquidCoolingFanMode mode, CancellationToken cancellationToken)
    {
        var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
        if (baseline?.Connected != true) return ControlResult.Rejected("未检测到已连接的官方水冷设备，未发送控制命令。");
        await channel.WriteLiquidCoolingAsync(GcuQuickControlsCommand.LiquidCoolingFan(mode), cancellationToken).ConfigureAwait(false);
        var state = await WaitForLiquidCoolingStateAsync(
            candidate => candidate?.Connected == true && candidate.FanMode == mode, cancellationToken).ConfigureAwait(false);
        return state?.Connected == true && state.FanMode == mode
            ? new(true, "水冷风扇策略已应用并回读确认。")
            : ControlResult.Rejected("水冷风扇策略写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SetLiquidCoolingPumpAsync(LiquidCoolingPumpMode mode, CancellationToken cancellationToken)
    {
        var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
        if (baseline?.Connected != true) return ControlResult.Rejected("未检测到已连接的官方水冷设备，未发送控制命令。");
        await channel.WriteLiquidCoolingAsync(GcuQuickControlsCommand.LiquidCoolingPump(mode), cancellationToken).ConfigureAwait(false);
        var state = await WaitForLiquidCoolingStateAsync(
            candidate => candidate?.Connected == true && candidate.PumpMode == mode, cancellationToken).ConfigureAwait(false);
        return state?.Connected == true && state.PumpMode == mode
            ? new(true, "水冷泵策略已应用并回读确认。")
            : ControlResult.Rejected("水冷泵策略写入后未得到目标状态回读。");
    }

    public async ValueTask<ControlResult> SelectLiquidCoolingDeviceAsync(string deviceId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return ControlResult.Rejected("请先选择扫描到的水冷设备。");
        await liquidCoolingOperationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            var discovered = baseline?.Devices.Any(device =>
                string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase)) == true;
            // GCU can retain DevMACString while its transient discovery list is empty.
            // Reuse that existing selection; do not rewrite or invent a device identity.
            if (!discovered && string.Equals(baseline?.SelectedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                return new(true, "使用 GCU 已记住的水冷设备，未改写设备记录。");
            if (!discovered) return ControlResult.Rejected("所选设备不在本次 GCU 扫描结果中，未发送命令。");
            await channel.WriteLiquidCoolingAsync(GcuQuickControlsCommand.LiquidCoolingDevice(deviceId), cancellationToken).ConfigureAwait(false);
            var state = await WaitForLiquidCoolingStateAsync(
                candidate => string.Equals(candidate?.SelectedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase),
                cancellationToken).ConfigureAwait(false);
            return string.Equals(state?.SelectedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                ? new(true, "水冷设备已选择并回读确认。")
                : ControlResult.Rejected("设备选择写入后未得到目标状态回读。");
        }
        finally
        {
            liquidCoolingOperationLock.Release();
        }
    }

    public ValueTask<ControlResult> ConnectLiquidCoolingAsync(CancellationToken cancellationToken) =>
        SetLiquidCoolingConnectionAsync(true, cancellationToken);

    public ValueTask<ControlResult> DisconnectLiquidCoolingAsync(CancellationToken cancellationToken) =>
        SetLiquidCoolingConnectionAsync(false, cancellationToken);

    public async ValueTask<ControlResult> StartLiquidCoolingPrimingAsync(CancellationToken cancellationToken)
    {
        await liquidCoolingOperationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (baseline?.Connected != true) return ControlResult.Rejected("水冷设备尚未连接，未启动注水模式。");
            if (baseline.CanControl != true) return ControlResult.Rejected("当前水冷状态不允许控制，未启动注水模式。");
            if (baseline.IsPriming) return new(true, "当前已经处于注水模式，请等待流程自动结束。");
            await channel.WriteLiquidCoolingAsync(
                GcuQuickControlsCommand.LiquidCoolingAction(LiquidCoolingDeviceAction.InputWater), cancellationToken).ConfigureAwait(false);
            var state = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            return new(true, state?.IsPriming == true
                ? "当前状态为注水模式，请等待流程自动结束。"
                : "注水模式命令已发送，请等待水冷设备完成固定流程。");
        }
        finally
        {
            liquidCoolingOperationLock.Release();
        }
    }

    public async ValueTask<ControlResult> ResetLiquidCoolingDeviceAsync(CancellationToken cancellationToken)
    {
        await liquidCoolingOperationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (baseline?.CanControl != true) return ControlResult.Rejected("当前水冷状态不允许重设，未发送命令。");
            await channel.WriteLiquidCoolingAsync(
                GcuQuickControlsCommand.LiquidCoolingAction(LiquidCoolingDeviceAction.Reset), cancellationToken).ConfigureAwait(false);
            // Only a reply that says the link is down confirms the reset; one without the connection fields does not.
            static bool Cleared(LiquidCoolingState? candidate) => candidate is { HasConnectionReadback: true, Connected: false } &&
                string.IsNullOrWhiteSpace(candidate.SelectedDeviceId);
            var state = await WaitForLiquidCoolingStateAsync(Cleared, cancellationToken).ConfigureAwait(false);
            return Cleared(state)
                ? new(true, "水冷设备记录已清除并回读确认。")
                : ControlResult.Rejected("重设命令发送后，设备记录尚未清除。");
        }
        finally
        {
            liquidCoolingOperationLock.Release();
        }
    }

    public Task<bool?> ReadLiquidCoolingLinkAsync(string deviceId, CancellationToken cancellationToken) =>
        readLink(deviceId, cancellationToken);

    public async ValueTask<LiquidCoolingLinkResult> RecoverLiquidCoolingLinkAsync(string deviceId, bool manual, CancellationToken cancellationToken)
    {
        await liquidCoolingOperationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool writeStarted = false;
        try
        {
            // A reply without the connection fields says nothing about the link. An automatic attempt never acts
            // on it; a manual one may still send a plain Connect.
            bool MayConnect(LiquidCoolingState? state) => IsSelectedCooler(state, deviceId) && !state!.IsPriming &&
                (manual ? state.CanControl != false : state.CanControl == true && state.HasConnectionReadback);
            static bool? Connection(LiquidCoolingState state) => state.HasConnectionReadback ? state.Connected : null;
            static LiquidCoolingLinkResult NoCommand(LiquidCoolingState? state) => new(false,
                state is { HasConnectionReadback: false } ? "水冷连接状态未确认，未发送连接命令。" : "水冷设备或控制状态已改变，未继续连接。",
                NoCommandIssued: true);

            var state = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(deviceId) || !MayConnect(state)) return NoCommand(state);

            var connection = Connection(state!);
            var link = await readLink(deviceId, cancellationToken).ConfigureAwait(false);
            if (connection == true && link == true)
                return new(true, "Windows 与官方服务均报告水冷已连接。", true, NoCommandIssued: true) { ConfirmedState = state };
            if (link is null && connection == true)
                return new(false, "官方报告已连接，蓝牙链路未确认。", NoCommandIssued: true);

            // A plain Connect is the first attempt, including when the OEM kept its old Connected flag.
            bool stale = connection == true && link == false;
            var current = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (!MayConnect(current) || Connection(current!) != connection) return NoCommand(current);
            writeStarted = true;
            var (result, stayedDown) = await ConnectAndVerifyLinkAsync(deviceId, link == false, manual, cancellationToken).ConfigureAwait(false);
            if (!stale || !stayedDown) return result;

            // The two sources must still disagree immediately before recycling the OEM session.
            state = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (!MayConnect(state) || !state!.Connected) return result;
            var beforeReset = await readLink(deviceId, cancellationToken).ConfigureAwait(false);
            if (beforeReset != false) return beforeReset == true
                ? new(true, "Windows 与官方服务均报告水冷已连接。", true) { ConfirmedState = state }
                : new(false, "官方报告已连接，蓝牙链路未确认。");
            // Disconnect names no device. After the last Windows read the GCU must still name this cooler as
            // connected, so a cooler connected while Windows was read is never the one disconnected.
            state = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (!MayConnect(state) || !state!.Connected) return result;
            cancellationToken.ThrowIfCancellationRequested();
            diagnostic?.Invoke("water-link", "Windows still disconnected; reset stale OEM session");
            await channel.WriteLiquidCoolingAsync(GcuQuickControlsCommand.LiquidCoolingAction(
                LiquidCoolingDeviceAction.Disconnect), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            state = await WaitForSelectedCoolerAsync(deviceId, false, manual, cancellationToken).ConfigureAwait(false);
            if (!MayConnect(state) || !state!.HasConnectionReadback || state.Connected)
                return new(false, "未确认原设备已断开或仍可控制，未继续连接。", false);

            // This link was already down. A newer user stop must win even between the two commands.
            var (retried, _) = await ConnectAndVerifyLinkAsync(deviceId, true, manual, cancellationToken).ConfigureAwait(false);
            return retried;
        }
        catch (Exception error) when (!writeStarted && error is not OperationCanceledException)
        {
            diagnostic?.Invoke("water-link", $"preflight failed: {error.GetType().Name}");
            return new(false, "水冷状态未确认。", NoCommandIssued: true);
        }
        finally { liquidCoolingOperationLock.Release(); }
    }

    private ValueTask<LiquidCoolingState?> WaitForSelectedCoolerAsync(string deviceId, bool connected, bool manual, CancellationToken token) =>
        WaitForLiquidCoolingStateAsync(state =>
        {
            if (state is null) return false;
            if (state.IsPriming || state.CanControl == false) return true;
            if (string.IsNullOrWhiteSpace(state.SelectedDeviceId)) return false;
            return !IsSelectedCooler(state, deviceId) || (!manual && state.CanControl != true) || (state.HasConnectionReadback && state.Connected == connected);
        }, token);

    private static bool IsSelectedCooler(LiquidCoolingState? state, string deviceId) =>
        state is not null && string.Equals(state.SelectedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);

    private async ValueTask<(LiquidCoolingLinkResult Result, bool StayedDown)> ConnectAndVerifyLinkAsync(
        string deviceId, bool windowsWasDown, bool manual, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        diagnostic?.Invoke("water-link", "send connect");
        await channel.WriteLiquidCoolingAsync(GcuQuickControlsCommand.LiquidCoolingAction(
            LiquidCoolingDeviceAction.Connect), token).ConfigureAwait(false);
        var state = await WaitForSelectedCoolerAsync(deviceId, true, manual, token).ConfigureAwait(false);
        if (!IsSelectedCooler(state, deviceId) || !state!.Connected || state.IsPriming ||
            (manual ? state.CanControl == false : state.CanControl != true))
            return (new(false, "连接命令发送后未得到已连接状态。"), false);

        bool stayedDown = windowsWasDown;
        bool? link = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) await verificationDelay(TimeSpan.FromMilliseconds(650), token).ConfigureAwait(false);
            link = await readLink(deviceId, token).ConfigureAwait(false);
            if (link == true) return (new(true, "Windows 与官方服务均报告水冷已连接。", true) { ConfirmedState = state }, false);
            if (link is null && !windowsWasDown)
                return (new(true, "官方报告已连接，蓝牙链路未确认。") { ConfirmedState = state }, false);
            stayedDown &= link == false;
        }
        return (new(false, "已请求连接，Windows 尚未确认蓝牙链路。", link), stayedDown);
    }

    private async ValueTask<ControlResult> SetLiquidCoolingConnectionAsync(bool connect, CancellationToken cancellationToken)
    {
        await liquidCoolingOperationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Refusals before the write say so: such a request changed nothing.
            static ControlResult NotSent(string reason) => ControlResult.Rejected(reason) with { NoCommandIssued = true };
            var baseline = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (baseline is null) return NotSent("GCU 未返回水冷状态，未发送连接命令。");
            // A reply without the connection fields is neither connected nor disconnected.
            if (baseline.HasConnectionReadback && baseline.Connected == connect)
                return new(true, connect ? "水冷设备已经连接。" : "水冷设备已经断开。");
            if (baseline.IsPriming) return NotSent("水冷正在注水，未发送连接操作命令。");
            // An omitted LC_action is not an explicit denial. Manual connection still
            // requires a real GCU selection and confirmation from the same device.
            if (baseline.CanControl == false) return NotSent("当前水冷状态不允许连接操作，未发送命令。");
            if (connect && string.IsNullOrWhiteSpace(baseline.SelectedDeviceId))
                return NotSent("请先选择扫描到的水冷设备。");

            await channel.WriteLiquidCoolingAsync(
                GcuQuickControlsCommand.LiquidCoolingAction(connect
                    ? LiquidCoolingDeviceAction.Connect
                    : LiquidCoolingDeviceAction.Disconnect), cancellationToken).ConfigureAwait(false);
            bool IsTarget(LiquidCoolingState? candidate) => candidate is { HasConnectionReadback: true } &&
                candidate.Connected == connect &&
                (!connect || string.Equals(candidate.SelectedDeviceId, baseline.SelectedDeviceId, StringComparison.OrdinalIgnoreCase));
            var state = await WaitForLiquidCoolingStateAsync(IsTarget, cancellationToken).ConfigureAwait(false);
            return IsTarget(state)
                ? new(true, connect ? "水冷设备已连接并回读确认。" : "水冷设备已断开并回读确认。")
                : ControlResult.Rejected(connect ? "连接命令发送后未得到已连接状态。" : "断开命令发送后未得到已断开状态。");
        }
        finally
        {
            liquidCoolingOperationLock.Release();
        }
    }

    // A read that fails or leaves the switch out says nothing, and the write goes ahead as it always has.
    private static async ValueTask<T?> ReadBeforeWriteAsync<T>(Func<ValueTask<T?>> read, CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await read().ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException) { return null; }
    }

    private static string OnOff(bool? value) => value switch { true => "on", false => "off", null => "unknown" };

    private static string ShortcutLabel(ShortcutControl control) => control switch
    {
        ShortcutControl.WinKey => "Win 键",
        ShortcutControl.FnKey => "Fn 键",
        ShortcutControl.Osd => "OSD 提示",
        _ => control.ToString()
    };

    private static string SystemToggleLabel(SystemToggleControl control) => control switch
    {
        SystemToggleControl.Wifi => "Wi-Fi",
        SystemToggleControl.Bluetooth => "蓝牙",
        SystemToggleControl.Touchpad => "触摸板",
        SystemToggleControl.Webcam => "网络摄像头",
        SystemToggleControl.CopilotKey => "Copilot 键",
        _ => control.ToString()
    };

    private static string PowerToggleLabel(PowerToggleControl control) => control switch
    {
        PowerToggleControl.UsbChargingWhileOff => "关机 USB 供电",
        PowerToggleControl.AcAutoBoot => "来电自动开机",
        PowerToggleControl.HighPerformancePowerMode => "Windows 电源模式跟随",
        PowerToggleControl.DeepSleep => "深度睡眠",
        _ => control.ToString()
    };

    private static bool? ReadSystemToggle(SystemToggleState? state, SystemToggleControl control) => control switch
    {
        SystemToggleControl.Wifi => state?.WifiEnabled,
        SystemToggleControl.Bluetooth => state?.BluetoothEnabled,
        SystemToggleControl.Touchpad => state?.TouchpadEnabled,
        SystemToggleControl.Webcam => state?.WebcamEnabled,
        SystemToggleControl.CopilotKey => state?.CopilotKeyEnabled,
        _ => null
    };

    private static bool? ReadPowerToggle(PowerSettingsState? state, PowerToggleControl control) => control switch
    {
        PowerToggleControl.UsbChargingWhileOff => state?.UsbChargingWhileOffEnabled,
        PowerToggleControl.AcAutoBoot => state?.AcAutoBootEnabled,
        PowerToggleControl.HighPerformancePowerMode => state?.HighPerformancePowerModeEnabled,
        PowerToggleControl.DeepSleep => state?.DeepSleepEnabled,
        _ => null
    };

    private static string DisplayColorLabel(DisplayColorMode mode) => mode switch
    {
        DisplayColorMode.Default => "Default",
        DisplayColorMode.Srgb => "sRGB",
        DisplayColorMode.P3 => "P3",
        DisplayColorMode.AdobeRgb => "Adobe RGB",
        _ => mode.ToString()
    };

    private static string LightingZoneLabel(LightingZone zone) => zone switch
    {
        LightingZone.Keyboard => "键盘背光",
        LightingZone.CoastLightbar => "海岸灯带",
        LightingZone.Logo => "LOGO 灯",
        LightingZone.LiquidCooler => "水冷灯",
        _ => zone.ToString()
    };

    private static bool LightingMatches(LightingZoneConfiguration? actual, LightingZoneConfiguration expected)
    {
        if (actual is null || actual.Enabled != expected.Enabled) return false;
        if (!expected.Enabled || expected.Effect == RevoHelper.Core.Control.LightingEffect.OemDefault) return true;
        return actual.Effect == expected.Effect && UnconfirmedLightingParameters(actual, expected).Count == 0;
    }

    /// <summary>Only parameters the selected effect uses: others are not visible on the hardware.</summary>
    private static List<(string Name, string Expected, string Actual)> UnconfirmedLightingParameters(
        LightingZoneConfiguration actual,
        LightingZoneConfiguration expected)
    {
        var parameters = new List<(string Name, string Expected, string Actual)>();
        var isStatic = expected.Effect == RevoHelper.Core.Control.LightingEffect.Static;
        if (expected.Zone == LightingZone.LiquidCooler)
        {
            if (isStatic && actual.Color != expected.Color)
                parameters.Add(("颜色", expected.Color.Hex, actual.Color.Hex));
            return parameters;
        }
        if (actual.Brightness != expected.Brightness)
            parameters.Add(("亮度", expected.Brightness.ToString(), actual.Brightness.ToString()));
        if (!isStatic && actual.Speed != expected.Speed)
            parameters.Add(("速度", expected.Speed.ToString(), actual.Speed.ToString()));
        if (expected.Zone == LightingZone.Keyboard &&
            expected.Effect == RevoHelper.Core.Control.LightingEffect.Wave &&
            actual.Direction != expected.Direction)
            parameters.Add(("方向", expected.Direction.ToString(), actual.Direction.ToString()));
        if (UsesUserColor(expected.Effect) && actual.Color != expected.Color)
            parameters.Add(("颜色", expected.Color.Hex, actual.Color.Hex));
        return parameters;
    }

    private static LightingZoneState? MergeLightingState(
        LightingZoneState? previous,
        LightingZoneState? current) => LightingStateAccumulator.Merge(previous, current);

    // CCU's appsettings.json: mezone_Keyboard=Rainbow, Light=3, Speed=2.
    private const int OemDefaultKeyboardBrightness = 3;
    private const int OemDefaultKeyboardSpeed = 2;

    private const int LightingPowerSettleReads = 3;
    private static readonly TimeSpan LightingPowerSettleDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// The light bar answers a write with the status it had just before applying it, so the
    /// first readback can be one command behind (runtime.log, 2026-11-08: every coast power
    /// write read back the previous state within 5 ms). Ask again before judging the power;
    /// this only sends status requests and never repeats the command.
    /// </summary>
    private async ValueTask<LightingZoneState?> SettleLightingPowerAsync(
        LightingZone zone,
        LightingZoneState? baseline,
        LightingZoneState? parsed,
        bool enabled,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0;
             attempt < LightingPowerSettleReads && MergeLightingState(baseline, parsed)?.Configuration?.Enabled != enabled;
             attempt++)
        {
            await verificationDelay(LightingPowerSettleDelay, cancellationToken).ConfigureAwait(false);
            try
            {
                parsed = GcuQuickControlsStatusParser.ParseLightingZone(zone,
                    await channel.ReadLightingStatusAsync(zone, cancellationToken).ConfigureAwait(false)) ?? parsed;
            }
            catch (TimeoutException) { }
        }
        return parsed;
    }

    private static bool UsesUserColor(RevoHelper.Core.Control.LightingEffect effect) => effect is not (
        RevoHelper.Core.Control.LightingEffect.Rainbow or
        RevoHelper.Core.Control.LightingEffect.ColorMarquee or
        RevoHelper.Core.Control.LightingEffect.Colorful);

    private static LightingZoneConfiguration EnsureVisibleLightingConfiguration(
        LightingZoneConfiguration configuration,
        bool hasDetailedConfiguration)
    {
        if (!hasDetailedConfiguration)
        {
            return configuration with
            {
                Effect = RevoHelper.Core.Control.LightingEffect.Static,
                Color = new(0, 176, 255),
                Brightness = 3,
                Speed = 2,
                Direction = LightingDirection.None
            };
        }

        var color = UsesUserColor(configuration.Effect) && configuration.Color == new LightingRgb(0, 0, 0)
            ? new LightingRgb(0, 176, 255)
            : configuration.Color;
        return configuration with
        {
            Color = color,
            Brightness = configuration.Brightness == 0 ? 1 : configuration.Brightness
        };
    }

    private static bool IsColorCalibrationFailure(string? resultCode) =>
        resultCode?.Contains("Fail", StringComparison.OrdinalIgnoreCase) == true ||
        resultCode?.Contains("Network", StringComparison.OrdinalIgnoreCase) == true ||
        resultCode?.Contains("NotFound", StringComparison.OrdinalIgnoreCase) == true ||
        resultCode?.Contains("ConnectServer", StringComparison.OrdinalIgnoreCase) == true;

    private async ValueTask<DisplayFeatureState?> WaitForDisplayFeaturesAsync(
        Func<DisplayFeatureState?, bool> isTarget,
        CancellationToken cancellationToken)
    {
        DisplayFeatureState? latest = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            latest = await ReadDisplayFeaturesAsync(cancellationToken).ConfigureAwait(false);
            if (isTarget(latest)) return latest;
            if (attempt < 4)
                await verificationDelay(TimeSpan.FromMilliseconds(180), cancellationToken).ConfigureAwait(false);
        }
        return latest;
    }

    private async ValueTask<SystemToggleAnswer?> WaitForSystemTogglesAsync(
        SystemToggleControl control,
        Func<SystemToggleAnswer?, bool> isTarget,
        int maximumAttempts,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        SystemToggleAnswer? latest = null;
        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            latest = await ReadAnswerForAsync(control, cancellationToken).ConfigureAwait(false);
            if (isTarget(latest)) return latest;
            // An answer with no switch in it says the status is not there, so the wait ends. The touchpad's own
            // answer can come without its field for a moment: it is read again, up to the same count, and nothing
            // is sent again.
            if (latest?.State is null && control != SystemToggleControl.Touchpad) return latest;
            if (attempt + 1 < maximumAttempts) await verificationDelay(delay, cancellationToken).ConfigureAwait(false);
        }
        return latest;
    }

    private async ValueTask<PowerSettingsState?> WaitForPowerSettingsAsync(
        Func<PowerSettingsState?, bool> isTarget, CancellationToken cancellationToken)
    {
        PowerSettingsState? latest = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            latest = await ReadPowerSettingsAsync(cancellationToken).ConfigureAwait(false);
            if (isTarget(latest) || latest is null) return latest;
            if (attempt < 4) await verificationDelay(TimeSpan.FromMilliseconds(180), cancellationToken).ConfigureAwait(false);
        }
        return latest;
    }

    private async ValueTask<LiquidCoolingState?> WaitForLiquidCoolingStateAsync(
        Func<LiquidCoolingState?, bool> isTarget,
        CancellationToken cancellationToken)
    {
        LiquidCoolingState? latest = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            latest = await ReadLiquidCoolingAsync(cancellationToken).ConfigureAwait(false);
            if (isTarget(latest)) return latest;
            if (attempt < 7)
                await verificationDelay(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(false);
        }
        return latest;
    }
}
