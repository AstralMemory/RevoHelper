using RevoHelper.App.Diagnostics;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Diagnostics;

public sealed class AmdCurveTestRunTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 13, 0, 0, TimeSpan.Zero);
    private static readonly MachineIdentity Machine = new("MECHREVO", "苍龙 16 Pro", "Board", "AMD Ryzen 9 9955HX 16-Core Processor", "BIOS-Test",
        16, 32, new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 26, 68, 0, 9));
    private static readonly DeviceTelemetry Cpu = new(DeviceKind.Cpu, "CPU", 0, 72, 30, 4100)
    {
        PowerSource = CpuReadingSource.HardwareSensor,
        FrequencySource = CpuReadingSource.HardwareSensor
    };

    private static void Observe(AmdCurveTestRun run, double seconds, DeviceTelemetry? cpu, double? freshOem = null) =>
        run.Observe(TimeSpan.FromSeconds(seconds), AmdCurveReadings.From(cpu, freshOem));

    [Fact]
    public void Observe_AcceptsDistinctCpuSnapshotsInsideBothWindowEdges()
    {
        var run = new AmdCurveTestRun(Start);
        Observe(run, -0.001, Cpu);
        Observe(run, 0, Cpu with { PowerWatts = 10 });
        Observe(run, 0, Cpu with { PowerWatts = 200 });
        Observe(run, 25, null);
        Observe(run, 25, Cpu with { Kind = DeviceKind.DiscreteGpu });
        Observe(run, 25, Cpu with { PowerWatts = 20 });
        Observe(run, 20, Cpu with { PowerWatts = 200 });
        Observe(run, 60.001, Cpu);
        Observe(run, 60, Cpu);

        var report = Format(run);
        Assert.Contains("CPU 快照 3 份", report);
        Assert.Contains("CPU 功耗（封装传感器）：20 W · 3 个有效样本 · 覆盖不足", report);
        Assert.Contains("CPU 占用：0 % · 3 个有效样本", report);
    }

    [Fact]
    public void Observe_UsesEachMetricsValidDenominatorAndTheSensorRanges()
    {
        var run = new AmdCurveTestRun(Start);
        Observe(run, 0, Cpu with { PowerWatts = 0, TemperatureC = 0, FrequencyMhz = 0 });
        Observe(run, 1, Cpu with { PowerWatts = 30, TemperatureC = 50, UsagePercent = 100, FrequencyMhz = double.NaN });
        Observe(run, 2, Cpu with { PowerWatts = null, TemperatureC = 90, UsagePercent = -1, FrequencyMhz = double.PositiveInfinity });
        Observe(run, 3, Cpu with { PowerWatts = -1, TemperatureC = 500, UsagePercent = 105, FrequencyMhz = null });

        var report = Format(run);
        Assert.Contains("CPU 功耗（封装传感器）：30 W · 1 个有效样本", report);
        Assert.Contains("温度（CPU 传感器）：70 °C · 2 个有效样本", report);
        Assert.Contains("CPU 占用：50 % · 2 个有效样本", report);
        Assert.Contains("CPU 报告频率：缺少有效样本", report);
    }

    [Fact]
    public void Format_MarksEachGappedOrSparseMetricEvenWhenTheOtherMetricsAreContinuous()
    {
        var run = new AmdCurveTestRun(Start);
        for (var second = 0; second < 60; second++)
            Observe(run, second, Cpu with
            {
                PowerWatts = second is >= 24 and <= 31 ? null : 30,
                FrequencyMhz = second % 3 == 0 ? 4100 : null
            });

        var report = Format(run);
        Assert.Contains("温度（CPU 传感器）：72 °C · 60 个有效样本 · 连续采样", report);
        Assert.Contains("CPU 占用：0 % · 60 个有效样本 · 连续采样", report);
        Assert.Contains("CPU 功耗（封装传感器）：30 W · 52 个有效样本 · 覆盖不足", report);
        Assert.Contains("CPU 报告频率（传感器最高核心频率）：4100 MHz · 20 个有效样本 · 覆盖不足", report);
    }

    [Fact]
    public void Observe_SelectsTheBestAvailableTemperatureAndNeverMixesItsSources()
    {
        var run = new AmdCurveTestRun(Start);
        var withZone = Cpu with { ZoneTemperatureC = 33 };
        Observe(run, 0, withZone, freshOem: 61);
        Observe(run, 1, withZone with { TemperatureC = null }, freshOem: 61);
        Observe(run, 2, withZone with { TemperatureC = double.NaN }, freshOem: null);
        Observe(run, 3, withZone with { TemperatureC = 0 }, freshOem: 200);
        Observe(run, 4, null, freshOem: 63);

        var report = Format(run);
        Assert.Contains("温度（CPU 传感器）：72 °C · 1 个有效样本", report);
        Assert.Contains("温度（官方服务）：62 °C · 2 个有效样本", report);
        Assert.Contains("温度（最高 ACPI 温区，可能来自其他部件）：33 °C · 2 个有效样本", report);
    }

    [Fact]
    public void Observe_PreservesClockAndPowerSourceIncludingUnattributedSamples()
    {
        var run = new AmdCurveTestRun(Start);
        Observe(run, 0, Cpu);
        Observe(run, 1, Cpu with { PowerSource = CpuReadingSource.Windows, PowerWatts = 12,
            FrequencySource = CpuReadingSource.Windows, FrequencyMhz = 1700 });
        Observe(run, 2, Cpu with { PowerSource = CpuReadingSource.Unknown, PowerWatts = 18,
            FrequencySource = CpuReadingSource.Unknown, FrequencyMhz = 2600 });

        var report = Format(run);
        Assert.Contains("CPU 报告频率（传感器最高核心频率）：4100 MHz", report);
        Assert.Contains("CPU 报告频率（Windows 报告频率）：1700 MHz", report);
        Assert.Contains("CPU 报告频率（来源未知）：2600 MHz", report);
        Assert.Contains("CPU 功耗（封装传感器）：30 W", report);
        Assert.Contains("CPU 功耗（Windows 能耗计）：12 W", report);
        Assert.Contains("CPU 功耗（来源未知）：18 W", report);
    }

    [Fact]
    public void Format_UsesElapsedTimeForCoverageRegardlessOfTheCalendarTime()
    {
        var future = new AmdCurveTestRun(Start.AddHours(3));
        for (var seconds = 1; seconds <= 60; seconds++) Observe(future, seconds, Cpu);
        Assert.Contains("30 W · 60 个有效样本 · 连续采样", Format(future));
    }

    [Theory]
    [InlineData(7, 60)]
    [InlineData(0, 53)]
    public void Format_RequiresCoverageAtBothEdges(int first, int last)
    {
        var run = new AmdCurveTestRun(Start);
        for (var second = first; second <= last; second++)
            Observe(run, second, Cpu);
        var report = Format(run);
        Assert.Contains($"CPU 功耗（封装传感器）：30 W · {last - first + 1} 个有效样本 · 覆盖不足", report);
    }

    [Theory]
    [InlineData("AMD Ryzen 9 9955HX 16-Core Processor", "支持", "amd-ryzen-9-9955hx.html")]
    [InlineData("AMD Ryzen™ 9 9955HX3D", "支持", "amd-ryzen-9-9955hx3d.html")]
    [InlineData("AMD Ryzen 9 7940HX with Radeon Graphics", "支持", "amd-ryzen-9-7940hx.html")]
    [InlineData("AMD Ryzen 9 7945HX with Radeon Graphics", "未列出", "amd-ryzen-9-7945hx.html")]
    [InlineData("AMD Ryzen 7 8840HX", "未列出", "amd-ryzen-7-8840hx.html")]
    [InlineData("AMD Ryzen 9 9955HX 12-Core Processor", "尚无本型号的规格结论", null)]
    [InlineData("AMD Ryzen AI 9 H 365 w/ Radeon 880M", "支持", "amd-ryzen-ai-9-h-365.html")]
    [InlineData("AMD Ryzen 7 H 255", "不支持", "amd-ryzen-7-h-255.html")]
    [InlineData("AMD Ryzen 9 9955HX3DX", "尚无本型号的规格结论", null)]
    [InlineData("AMD Ryzen 9 9955HX-ES", "尚无本型号的规格结论", null)]
    [InlineData("AMD Ryzen AI 9 HX 365", "尚无本型号的规格结论", null)]
    [InlineData("AMD Ryzen 7 H 2550", "尚无本型号的规格结论", null)]
    public void Format_MapsOnlyExactProcessorModelsToTheirOfficialSpecification(string name, string outcome, string? source)
    {
        var run = new AmdCurveTestRun(Start);
        var report = Format(run, Machine with { ProcessorName = name });
        Assert.Contains($"AMD 官网型号规格（Curve Optimizer）：{outcome}", report);
        if (source is null) Assert.DoesNotContain("型号来源", report);
        else Assert.Contains(source, report);
        Assert.Contains("本机 BIOS 是否开放曲线调节仍待确认", report);
    }

    [Fact]
    public void Format_IncludesDeviceFirmwareAndComparisonConditionsWithoutInventingMeasurements()
    {
        var run = new AmdCurveTestRun(Start);
        var report = run.Format(Machine, "1.1.0-beta.1", "办公", "平衡");
        Assert.Contains("苍龙 16 Pro", report);
        Assert.Contains("BIOS：BIOS-Test", report);
        Assert.Contains("CPUID：AuthenticAMD · Family 0x1A / Model 0x44 / Stepping 0", report);
        Assert.Contains("起止档位不同", report);
        Assert.Contains("相同工作量", report);
        Assert.Contains("未读取核心电压或曲线偏移", report);
        Assert.Contains("CPU 功耗：缺少有效样本", report);
        Assert.Contains("CPUID：未知", Format(run, Machine with { ProcessorIdentity = null }));
    }

    private static string Format(AmdCurveTestRun run, MachineIdentity? machine = null) =>
        run.Format(machine ?? Machine, "1.1.0-beta.1", "平衡", "平衡");
}
