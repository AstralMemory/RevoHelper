using System.ComponentModel;
using System.Diagnostics;
using RevoHelper.App.Diagnostics;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;
using RevoHelper.Hardware.Windows.GpuPower;

namespace RevoHelper.App.Presentation;

public sealed partial class MainWindowViewModel
{
    private readonly Func<(bool? Online, int? Battery)>? amdTestPowerStatus;
    private readonly Func<long> amdTimestamp;
    private volatile bool amdTelemetryEnabled;
    private HardwareTelemetrySnapshot? latestAmdSnapshot;
    private AmdRecording? activeAmdRecording;
    private bool hasUnsavedAmdReport;
    private const string WaitingForCpu = "等待近期 CPU 读数；仍可记录基准。";
    private string amdCurveReadinessText = WaitingForCpu;

    private sealed class AmdRecording(long start, DateTimeOffset at)
    {
        public long Start { get; } = start;
        public AmdCurveTestRun Run { get; } = new(at);
        public volatile bool ConditionsChanged;
    }

    private CancellationTokenSource? amdCancellation;
    public bool HasUnsavedAmdReport => hasUnsavedAmdReport;
    public bool IsRecordingAmdCurveTest => amdCancellation is not null;
    public string AmdCurveReadinessText => amdCurveReadinessText;
    public string AmdCurveSpecificationText => AmdCurveTestRun.CurveSpecification(Dashboard.Identity).Spec switch
    {
        "支持" => "AMD 规格支持 Curve Optimizer；本机固件是否开放尚未验证。",
        "不支持" => "AMD 规格标注此型号不支持 Curve Optimizer，仍可记录基准。",
        "未列出" => "AMD 规格页未列出此型号的 Curve Optimizer；本机固件是否开放尚未验证。",
        _ => "此型号的 Curve Optimizer 规格尚未核实，仍可记录基准。"
    };

    public void RefreshAmdCurveReadinessIfSettingsOpen()
    {
        if (!amdTelemetryEnabled || ActiveDrawer != HomeDrawer.Settings) return;
        var snapshot = Volatile.Read(ref latestAmdSnapshot);
        string message = WaitingForCpu;
        if (snapshot is not null && IsRecent(snapshot.CapturedTimestamp, amdTimestamp()))
        {
            var readings = AmdReadings(snapshot);
            var temperature = readings.TemperatureSource switch
            {
                AmdTemperatureSource.Sensor => "温度可用（CPU 传感器）",
                AmdTemperatureSource.OemService => "温度可用（官方服务）",
                AmdTemperatureSource.ThermalZone => "温度可用（系统温区）",
                _ => "温度缺失"
            };
            message = $"最近读数：{(readings.PowerWatts.HasValue ? "功耗可用" : "功耗缺失")} · {temperature}";
        }
        if (message == amdCurveReadinessText) return;
        amdCurveReadinessText = message;
        OnPropertyChanged(nameof(AmdCurveReadinessText));
    }

    private static bool IsRecent(long earlier, long later) =>
        later >= earlier && Stopwatch.GetElapsedTime(earlier, later) <= TelemetryMaximumAge;

    private AmdCurveReadings AmdReadings(HardwareTelemetrySnapshot snapshot)
    {
        var oem = Volatile.Read(ref oemCpuTemperature);
        var cpu = snapshot.Devices.FirstOrDefault(device => device.Kind == DeviceKind.Cpu);
        return AmdCurveReadings.From(cpu, oem is not null && IsRecent(oem.Timestamp, snapshot.CapturedTimestamp) ? oem.Celsius : null);
    }

    public void ObserveAmdCurveTestTelemetry(HardwareTelemetrySnapshot snapshot)
    {
        if (!amdTelemetryEnabled) return;
        Volatile.Write(ref latestAmdSnapshot, snapshot);
        if (Volatile.Read(ref activeAmdRecording) is not { } recording) return;
        lock (recording)
        {
            if (ReferenceEquals(recording, Volatile.Read(ref activeAmdRecording)))
                recording.Run.Observe(Stopwatch.GetElapsedTime(recording.Start, snapshot.CapturedTimestamp), AmdReadings(snapshot));
        }
    }

    public void CancelAmdCurveTest() => amdCancellation?.Cancel();

    /// <summary>Sleep, power or profile change: flags a running recording and marks the curve reading old.</summary>
    internal void NoteAmdTestConditionChange()
    {
        if (Volatile.Read(ref activeAmdRecording) is { } recording) recording.ConditionsChanged = true;
        NoteAmdCurveConditionsChanged();
    }

    /// <summary>
    /// The saved PL, cap and Boost of the profile confirmed now; the report words the first two. The same values tell
    /// whether they changed during a recording, so a cap kept apart from PL counts, and so does Boost alone.
    /// </summary>
    private sealed record AmdSavedProfile(string PowerLimits, string Cap, ProcessorBoostMode? Boost);

    private AmdSavedProfile? SavedAmdProfile(ApplicationSettings settings)
    {
        if (confirmedPlatformSelection is not { } mode) return null;
        var key = PerformanceProfileKey(mode);
        var profile = settings.PerformanceProfiles?.GetValueOrDefault(key);
        // A placeholder is no PL of the profile's own.
        var pl = profile is null or { PowerLimitsPlaceholder: true } ? "未知" : $"{profile.Pl1Watts}/{profile.Pl2Watts} W";
        return new(pl, SavedCapText(profile, settings.FrequencyOnlyProfiles?.GetValueOrDefault(key)), profile?.BoostMode);
    }

    /// <summary>The cap saved for a profile: never set, off, on at "不限", or its values. A profile with no PL or Boost
    /// saved keeps its choice apart.</summary>
    private static string SavedCapText(PerformanceProfileSettings? profile, FrequencyOnlyProfileSettings? choice)
    {
        if (profile is { MaximumProcessorFrequencyConfigured: true })
        {
            // Files from before V1.1.0 hold only the cap in effect: a value is on, and 0 is off or never set.
            if (!(profile.FrequencyLimitEnabled ?? profile.MaximumProcessorFrequencyMhz > 0)) return "关闭";
            if (profile.MaximumProcessorFrequencyMhz <= 0) return "不限";
            return profile.EfficiencyCoreMaximumFrequencyMhz > 0
                ? $"P {profile.MaximumProcessorFrequencyMhz} / E {profile.EfficiencyCoreMaximumFrequencyMhz} MHz"
                : $"{profile.MaximumProcessorFrequencyMhz} MHz";
        }
        if (choice is null) return "未配置";
        if (!choice.FrequencyLimitEnabled) return "关闭";
        if (choice.FrequencyLimitDraftMhz <= 0) return "不限";
        return choice.SeparateCoreFrequencyLimits && choice.EfficiencyCoreFrequencyLimitDraftMhz is int efficiency && efficiency > 0
            ? $"P {choice.FrequencyLimitDraftMhz} / E {efficiency} MHz"
            : $"{choice.FrequencyLimitDraftMhz} MHz";
    }

    private sealed record AmdConditions(string Mode, AmdSavedProfile? Saved, bool Dynamic, bool? Online, int? Battery)
    {
        public string Describe()
        {
            var supply = Online switch { true => "接电", false => "电池供电", _ => "供电未知" };
            return $"{Mode} · {supply} · 电量 {Battery?.ToString() ?? "未知"}{(Battery.HasValue ? "%" : "")} · 动态节能{(Dynamic ? "开" : "关")} · 已保存 PL1/PL2 {Saved?.PowerLimits ?? "未知"} · 已保存频率上限 {Saved?.Cap ?? "未配置"}";
        }
    }

    private AmdConditions CaptureAmdConditions()
    {
        var (online, battery) = amdTestPowerStatus?.Invoke() ?? (null, null);
        return new(GpuPowerDiagnosticCollector.DescribeMode(confirmedPlatformSelection), SavedAmdProfile(applicationSettings),
            Experiments.IsDynamicEnabled, online, battery is >= 0 and <= 100 ? battery : null);
    }

    public Task<bool> RecordAmdCurveTestAsync(bool afterTuning, CancellationToken cancellationToken, bool replaceUnsavedAmdReport = false)
    {
        if (!CanRecordAmdCurveTest || (hasUnsavedAmdReport && !replaceUnsavedAmdReport)) return Task.FromResult(false);
        RefreshAmdCurveReadinessIfSettingsOpen();
        string title = afterTuning ? "AMD 调校后报告" : "AMD 基准报告";
        return GenerateAndPreviewReportAsync(title, afterTuning ? "amd-tuned" : "amd-baseline",
            "正在记录 60 秒。请保持相同负载，完成后可回来查看。", async token =>
            {
                var identity = Dashboard.Identity;
                var initial = CaptureAmdConditions();
                var recording = new AmdRecording(amdTimestamp(), utcNow());
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                amdCancellation = cancel;
                Volatile.Write(ref activeAmdRecording, recording);
                void DynamicChanged(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(Experiments.IsDynamicEnabled)) recording.ConditionsChanged = true;
                }
                Experiments.PropertyChanged += DynamicChanged;
                try
                {
                    OnPropertyChanged(nameof(IsRecordingAmdCurveTest));
                    await verificationDelay(AmdCurveTestRun.Duration, cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                }
                finally
                {
                    Volatile.Write(ref activeAmdRecording, null);
                    Experiments.PropertyChanged -= DynamicChanged;
                    amdCancellation = null;
                    OnPropertyChanged(nameof(IsRecordingAmdCurveTest));
                }
                var final = CaptureAmdConditions();
                string body;
                lock (recording) body = recording.Run.Format(identity, DiagnosticVersion, initial.Mode, final.Mode);
                bool changed = recording.ConditionsChanged || initial with { Battery = final.Battery } != final;
                var conditions = $"开始：{initial.Describe()}\r\n结束：{final.Describe()}\r\n已保存的配置仅供对照，实际生效限制未测量。";
                if (changed) conditions += "\r\n采样期间条件发生变化，两组不宜直接对照。";
                if (initial.Dynamic || final.Dynamic) conditions += "\r\n动态节能会改变频率限制，建议关闭后重新对照。";
                return DiagnosticPrivacy.ForCurrentUser().Clean($"{title}（用户选择）\r\n{conditions}\r\n{body}");
            }, cancellationToken);
    }
}
