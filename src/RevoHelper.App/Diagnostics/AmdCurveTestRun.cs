using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;
using RevoHelper.Hardware.Windows.Telemetry;
using RevoHelper.Core.Control;

namespace RevoHelper.App.Diagnostics;

public enum AmdTemperatureSource { Unknown, Sensor, OemService, ThermalZone }

/// <summary>One existing CPU snapshot, with the same temperature precedence as the dashboard.</summary>
public readonly record struct AmdCurveReadings
{
    public bool HasCpuSample { get; private init; }
    public double? PowerWatts { get; private init; }
    public CpuReadingSource PowerSource { get; private init; }
    public double? TemperatureC { get; private init; }
    public AmdTemperatureSource TemperatureSource { get; private init; }
    public double? FrequencyMhz { get; private init; }
    public CpuReadingSource FrequencySource { get; private init; }
    public double? UsagePercent { get; private init; }

    public static AmdCurveReadings From(DeviceTelemetry? cpu, double? freshOemTemperatureC)
    {
        if (cpu is { Kind: not DeviceKind.Cpu }) return default;
        var temperature = Valid(SensorValueKind.Temperature, cpu?.TemperatureC);
        var source = AmdTemperatureSource.Sensor;
        if (temperature is null)
        {
            temperature = Valid(SensorValueKind.Temperature, freshOemTemperatureC);
            source = AmdTemperatureSource.OemService;
        }
        if (temperature is null)
        {
            temperature = Valid(SensorValueKind.Temperature, cpu?.ZoneTemperatureC);
            source = AmdTemperatureSource.ThermalZone;
        }
        return new()
        {
            HasCpuSample = cpu is not null || temperature.HasValue,
            PowerWatts = Valid(SensorValueKind.Power, cpu?.PowerWatts),
            PowerSource = cpu?.PowerSource ?? CpuReadingSource.Unknown,
            TemperatureC = temperature,
            TemperatureSource = temperature.HasValue ? source : AmdTemperatureSource.Unknown,
            FrequencyMhz = Valid(SensorValueKind.Clock, cpu?.FrequencyMhz),
            FrequencySource = cpu?.FrequencySource ?? CpuReadingSource.Unknown,
            UsagePercent = Valid(SensorValueKind.Load, cpu?.UsagePercent)
        };
    }

    private static double? Valid(SensorValueKind kind, double? value) =>
        LibreSensorSelector.IsPlausible(kind, value) ? value : null;
}

/// <summary>Summarizes the CPU readings already collected by the dashboard during one minute.</summary>
public sealed class AmdCurveTestRun(DateTimeOffset startedAt)
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(60);
    private TimeSpan? previousSample;
    private int snapshotCount;
    private readonly SourcedMetric power = new();
    private readonly SourcedMetric temperature = new();
    private readonly SourcedMetric frequency = new();
    private readonly Metric usage = new();

    public void Observe(TimeSpan elapsed, AmdCurveReadings readings)
    {
        if (!readings.HasCpuSample || elapsed < TimeSpan.Zero || elapsed > Duration ||
            previousSample is { } previous && elapsed <= previous) return;

        previousSample = elapsed;
        snapshotCount++;
        power.Add(readings.PowerSource switch
        {
            CpuReadingSource.HardwareSensor => "封装传感器",
            CpuReadingSource.Windows => "Windows 能耗计",
            _ => "来源未知"
        }, readings.PowerWatts, elapsed);
        temperature.Add(readings.TemperatureSource switch
        {
            AmdTemperatureSource.Sensor => "CPU 传感器",
            AmdTemperatureSource.OemService => "官方服务",
            AmdTemperatureSource.ThermalZone => "最高 ACPI 温区，可能来自其他部件",
            _ => "来源未知"
        }, readings.TemperatureC, elapsed);
        frequency.Add(readings.FrequencySource switch
        {
            CpuReadingSource.HardwareSensor => "传感器最高核心频率",
            CpuReadingSource.Windows => "Windows 报告频率",
            _ => "来源未知"
        }, readings.FrequencyMhz, elapsed);
        if (readings.UsagePercent is { } load) usage.Add(load, elapsed);
    }

    public string Format(MachineIdentity machine, string version, string profileAtStart, string profileAtEnd)
    {
        var report = new StringBuilder();
        report.AppendLine($"RevoHelper · AMD 降压对照采样 · {version}");
        report.AppendLine($"机型：{OrUnknown(machine.Manufacturer)} {OrUnknown(machine.ProductName)} · 主板：{OrUnknown(machine.BaseboardProduct)}");
        report.AppendLine($"CPU：{OrUnknown(machine.ProcessorName)} · BIOS：{OrUnknown(machine.BiosVersion)}");
        var id = machine.Cpu;
        report.AppendLine(id.Family > 0
            ? $"CPUID：{OrUnknown(id.VendorId)} · Family 0x{id.Family:X} / Model 0x{id.Model:X} / Stepping {id.Stepping}"
            : "CPUID：未知");
        var (spec, source) = CurveSpecification(machine);
        report.AppendLine($"AMD 官网型号规格（Curve Optimizer）：{spec}");
        if (source is not null) report.AppendLine($"型号来源：{source}");
        report.AppendLine("本机 BIOS 是否开放曲线调节仍待确认。此测试只记录已有遥测，不调整电压。");

        report.AppendLine();
        report.AppendLine($"采样开始：{startedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)} · 窗口 60 秒 · CPU 快照 {snapshotCount} 份");
        report.AppendLine($"档位（开始 → 结束）：{OrUnknown(profileAtStart)} → {OrUnknown(profileAtEnd)}");
        if (!string.Equals(profileAtStart, profileAtEnd, StringComparison.Ordinal))
            report.AppendLine("起止档位不同，本次不宜用于前后对照。");
        report.AppendLine("各来源分别显示有效样本的算术平均值。请比较同一来源；最高核心频率是每次采样中最快核心的读数。");
        report.AppendLine("连续采样需在 60 秒内取得至少 30 个有效样本，含首尾的所有空档均不超过 5 秒。睡眠或传感器中断会降低覆盖率。");
        power.AppendTo(report, "CPU 功耗", "W");
        temperature.AppendTo(report, "温度", "°C");
        frequency.AppendTo(report, "CPU 报告频率", "MHz");
        report.AppendLine(usage.Describe("CPU 占用", "%"));
        report.AppendLine();
        report.AppendLine("请在保存时注明对照组别、已有曲线设置及来源、接电状态、风扇设置和室温。");
        report.Append("请以相同工作量重复测试，另记分数、帧率或完成用时。本次未读取核心电压或曲线偏移，功耗和频率的变化不能单独确认降压生效。");
        return report.ToString();
    }

    private static string OrUnknown(string value) => string.IsNullOrWhiteSpace(value) ? "未知" : value.Trim();

    public static (string Spec, string? Source) CurveSpecification(MachineIdentity machine)
    {
        const string amd = "https://www.amd.com/";
        if (machine.Cpu.Vendor != CpuVendor.Intel)
        {
            // The HX processors of the Beta come from the same catalog as the card. Only the ones whose AMD page
            // lists Curve Optimizer count as supported; the page not listing it is not a "no".
            if (AmdCurveCatalog.MatchProcessorName(machine.ProcessorName) is { } sku)
                return (sku.SpecificationListsCurveOptimizer ? "支持" : "未列出", sku.SpecificationUrl);

            // Other models: match the whole SKU, including H / X3D. PBO support alone does not establish CO support.
            var match = Regex.Match(machine.ProcessorName.Trim(),
                @"^(?:AMD\s+)?Ryzen(?:™|\(TM\))?\s+(?:AI\s+9\s+H\s+(?<ai>365)|7\s+H\s+(?<h>255))(?![\w-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (match.Groups["ai"].Success)
                return ("支持", amd + "zh-cn/products/processors/laptop/ryzen/ai-300-series/amd-ryzen-ai-9-h-365.html");
            if (match.Groups["h"].Success)
                return ("不支持", amd + "zh-cn/products/processors/laptop/ryzen/200-series/amd-ryzen-7-h-255.html");
        }
        return ("尚无本型号的规格结论", null);
    }

    private sealed class SourcedMetric
    {
        private readonly Dictionary<string, Metric> sources = [];

        public void Add(string source, double? reading, TimeSpan elapsed)
        {
            if (reading is not { } value) return;
            if (!sources.TryGetValue(source, out var metric))
                sources.Add(source, metric = new Metric());
            metric.Add(value, elapsed);
        }

        public void AppendTo(StringBuilder report, string label, string unit)
        {
            if (sources.Count == 0) report.AppendLine($"{label}：缺少有效样本");
            foreach (var (source, metric) in sources)
                report.AppendLine(metric.Describe($"{label}（{source}）", unit));
        }
    }

    private sealed class Metric
    {
        private int count;
        private double mean;
        private TimeSpan last, largestGap;

        public void Add(double value, TimeSpan elapsed)
        {
            mean += (value - mean) / ++count;
            var gap = elapsed - last;
            if (gap > largestGap) largestGap = gap;
            last = elapsed;
        }

        public string Describe(string label, string unit)
        {
            if (count == 0) return $"{label}：缺少有效样本";
            // The normal telemetry interval is 1 s. Check both edges and intervening gaps for each metric.
            var maxGap = TimeSpan.FromSeconds(5);
            bool continuous = count >= 30 && largestGap <= maxGap && Duration - last <= maxGap;
            string coverage = continuous ? "连续采样" : "覆盖不足（采样稀疏或间断，仅供排查）";
            return $"{label}：{mean.ToString("0.##", CultureInfo.InvariantCulture)} {unit} · {count} 个有效样本 · {coverage}";
        }
    }
}
