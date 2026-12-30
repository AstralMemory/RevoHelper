using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App.Diagnostics;

/// <summary>Brief fits in one Bilibili message (500 characters); Full is for a file or a GitHub issue.</summary>
public enum DiagnosticReportDetail
{
    Brief,
    Full
}

/// <summary>Model and firmware names only: no serial numbers, user or computer names.</summary>
public sealed record DiagnosticMachine(string Manufacturer, string Model, string Family, string Baseboard,
    string Bios, string EmbeddedController, string Processor, string Windows);

/// <summary>One GPU as nvidia-smi reports it; "N/A" where the driver has no value.</summary>
public sealed record DiagnosticGpu(string Name, string Driver, string EnforcedW, string DefaultW, string MaximumW);

/// <summary>Whether runtime.log could be read, so "no failures" is never claimed for a log nobody read.</summary>
public enum DiagnosticLogState
{
    Read,
    NoFile,
    PartlyRead,
    Unreadable
}

/// <summary>What the system side read. Every part is read-only; a part that failed says why instead.</summary>
/// <param name="GpuFailure">A fixed reason, never a program's own output.</param>
/// <param name="RuntimeLog">runtime.log lines from the last 24 hours, oldest first, not yet cleaned.</param>
/// <param name="ChargeLog">The newest charge-limit log, cut down to numbers and fixed event names (full report only).</param>
/// <param name="GpuPowerReport">The GPU power report with the EC table (full report only).</param>
public sealed record DiagnosticSystemFacts(
    DiagnosticMachine? Machine,
    string Mode,
    bool? PowerOnline,
    IReadOnlyList<DiagnosticGpu> Gpus,
    string? GpuFailure,
    IReadOnlyList<string> RuntimeLog,
    DiagnosticLogState RuntimeLogState,
    IReadOnlyList<string> ChargeLog,
    string? GpuPowerReport);

/// <summary>A detected feature or CPU control route and why it is or is not available.</summary>
public sealed record DiagnosticFeature(string Name, string State, string Reason);

/// <summary>Only counters and the source mode, never an executable name, path, PID or window title.</summary>
public sealed record FrameCaptureReport(bool Automatic, bool ShowsFps, DateTimeOffset TakenAt, FrameCaptureDiagnostics Capture)
{
    public string Status => Capture.Status switch
    {
        FrameRateStatus.Stopped => "已关闭",
        FrameRateStatus.Starting when Capture.FailureKind == "exit" => "等待自动重试",
        FrameRateStatus.Starting => "启动中",
        FrameRateStatus.NoTarget => "没有测量目标",
        FrameRateStatus.TargetExited or FrameRateStatus.WaitingForFrames when !Automatic && !HasSelection => "未选择程序",
        FrameRateStatus.TargetExited => "指定程序未运行",
        FrameRateStatus.WaitingForFrames when Capture.ParsedFrames == 0 => "本轮尚未解析到任何帧",
        FrameRateStatus.WaitingForFrames when Capture.TargetFrames == 0 => "本轮有帧，尚未收到当前目标的帧",
        FrameRateStatus.WaitingForFrames => "目标有过帧，最近样本不足",
        FrameRateStatus.Available => "帧率可用",
        FrameRateStatus.Unavailable => "采集不可用",
        _ => "未知"
    };

    public bool HasSelection { get; init; } = true;

    // Whitelist even the error category. Never print stderr from a child process.
    public string Failure => Capture.FailureKind switch
    {
        "missing" => "未找到采集组件",
        "denied" => "访问被拒绝",
        "start" => "启动失败",
        "read" => "通信异常",
        "exit" => "意外退出",
        null => "无",
        _ => "未知"
    };
}

/// <summary>What the window already knows when the report is made.</summary>
public sealed record DiagnosticAppState(
    string Version,
    string SelectedProfile,
    int? BatteryPercent,
    string ChargeLimit,
    string ChargeLimitDetail,
    bool? OfficialConsoleRunning,
    string OemConnection,
    bool CapabilitiesDetected,
    IReadOnlyList<DiagnosticFeature> Features,
    IReadOnlyList<DiagnosticFeature> CpuBackends,
    IReadOnlyList<DeviceStatus> Devices,
    IReadOnlyList<string> Services,
    int CpuCores,
    int CpuThreads)
{
    public FrameCaptureReport? FrameCapture { get; init; }

    public string OfficialConsoleStateText => OfficialConsoleRunning switch
    {
        true => "运行中", false => "未运行", null => "状态未知"
    };
}

public interface IDiagnosticReportSource
{
    /// <summary>Reads only. The full report also reads the EC table, which takes about 10 seconds.</summary>
    Task<DiagnosticSystemFacts> ReadAsync(DiagnosticReportDetail detail, CancellationToken cancellationToken);
}
