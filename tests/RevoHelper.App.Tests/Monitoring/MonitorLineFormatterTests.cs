using RevoHelper.App.Monitoring;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class MonitorLineFormatterTests
{
    [Fact]
    public void SharedOemTemperature_IsOnlyFallbackForMissingCpuSensor()
    {
        var sample = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow,
            [new(DeviceKind.Cpu, "CPU", 12, null, 20, 4000)]);
        var missing = string.Concat(MonitorLineFormatter.Format(sample, null, 61).Select(run => run.Text));
        Assert.Contains("61 °C", missing);
        var direct = sample with { Devices = [sample.Devices[0] with { TemperatureC = 55 }] };
        var preferred = string.Concat(MonitorLineFormatter.Format(direct, null, 61).Select(run => run.Text));
        Assert.Contains("55 °C", preferred);
        Assert.DoesNotContain("61 °C", preferred);
    }

    [Fact]
    public void HybridLayout_PreservesScreenshotOrderAndColors_WithoutIntegratedGpuSecondRow()
    {
        var snapshot = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow,
        [
            new(DeviceKind.IntegratedGpu, "Integrated", 99, 80, 20, 900),
            new(DeviceKind.Cpu, "Hybrid CPU", 34, 63, 23, null, 3292, 1995),
            new(DeviceKind.DiscreteGpu, "Discrete", 24, 57, 73, 1957)
        ]);

        var runs = MonitorLineFormatter.Format(snapshot, 72);

        Assert.Equal(new[]
        {
            "FPS 72", "    CPU:  ", "63 °C   34 %   23 W",
            "  P-Core  ", "3292 MHz", "  E-Core  ", "1995 MHz",
            "    GPU:  ", "57 °C   24 %   73 W", "   1957 MHz"
        }, runs.Select(run => run.Text));
        Assert.Equal(new[]
        {
            "#38FF98", "#FFFFFF", "#57ACFF", "#FFFFFF", "#00CED1", "#FFFFFF", "#00CED1",
            "#FFFFFF", "#FFB13C", "#FF7800"
        }, runs.Select(run => run.Color));
        Assert.DoesNotContain("900 MHz", string.Concat(runs.Select(run => run.Text)));
        Assert.Single(runs, run => run.Text.Contains("GPU:", StringComparison.Ordinal));
    }

    [Fact]
    public void NonHybridCpu_ShowsSingleFrequencyWithoutInventingPerformanceEfficiencyGroups()
    {
        var snapshot = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow,
            [new(DeviceKind.Cpu, "Ryzen 7", 30, 50, 25, 5100)]);

        var text = string.Concat(MonitorLineFormatter.Format(snapshot, null).Select(run => run.Text));

        Assert.StartsWith("FPS —", text);
        Assert.Contains("5100 MHz", text);
        Assert.DoesNotContain("P-Core", text);
        Assert.DoesNotContain("E-Core", text);
    }

    [Fact]
    public void UnavailableTelemetry_UsesDashes_NotOldOrFabricatedNumbers()
    {
        var text = string.Concat(MonitorLineFormatter.Format(null, null).Select(run => run.Text));

        Assert.Equal("FPS —    CPU:  —   —   —   —    GPU:  —   —   —   —", text);
        Assert.DoesNotContain("0 MHz", text);
    }

    [Fact]
    public void InvalidAndNonFiniteNumbers_AreNotShownAsTelemetry()
    {
        var snapshot = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow,
        [
            new(DeviceKind.Cpu, "CPU", -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity),
            new(DeviceKind.DiscreteGpu, "GPU", double.PositiveInfinity, -1, double.NaN, -10)
        ]);

        var text = string.Concat(MonitorLineFormatter.Format(snapshot, double.NaN).Select(run => run.Text));

        Assert.DoesNotContain("NaN", text);
        Assert.DoesNotContain("Infinity", text);
        Assert.DoesNotContain("-1", text);
        Assert.StartsWith("FPS —", text);
    }

    [Fact]
    public void Values_RoundToWholeUnits_Consistently()
    {
        var snapshot = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow,
            [new(DeviceKind.Cpu, "CPU", 34.5, 62.5, 22.5, 3291.5)]);

        var text = string.Concat(MonitorLineFormatter.Format(snapshot, 71.5).Select(run => run.Text));

        Assert.StartsWith("FPS 72", text);
        Assert.Contains("63 °C   35 %   23 W", text);
        Assert.Contains("3292 MHz", text);
    }

    private static readonly HardwareTelemetrySnapshot Hybrid = new(DateTimeOffset.UtcNow,
    [
        new(DeviceKind.Cpu, "Hybrid CPU", 15, 56, 20, null, 3964, 1982),
        new(DeviceKind.DiscreteGpu, "Discrete", 11, 45, 32, 675)
    ]);
    // 31.7 GiB in all, 13.2 GiB free: 18.6 GB used, 59 %.
    private static readonly MemoryReading Memory = new(34_089_000_000UL, 14_120_000_000UL);
    private static HashSet<MonitorItem> All() => [.. PerformanceMonitorSettings.DefaultItems];

    [Fact]
    public void AllReadings_OneLine_PutTheLowAfterABarAndMemoryAtTheRight()
    {
        var runs = MonitorLineFormatter.FormatLine(new(Hybrid, 144.2, 97.6, Memory), All());

        Assert.Equal(new[]
        {
            "FPS 144", " | ", "98", "    CPU:  ", "56 °C   15 %   20 W",
            "  P-Core  ", "3964 MHz", "  E-Core  ", "1982 MHz", "    GPU:  ", "45 °C   11 %   32 W", "   675 MHz",
            "    RAM:  ", "18.6 GB   59 %"
        }, runs.Select(run => run.Text));
        Assert.DoesNotContain(runs, run => run.Text.Contains("Low", StringComparison.Ordinal));
        Assert.Equal(MonitorLineFormatter.SeparatorColor, runs[1].Color);
        Assert.Equal(MonitorLineFormatter.LowColor, runs[2].Color);
        Assert.Equal(MonitorLineFormatter.MemoryColor, runs[^1].Color);
        Assert.Equal(MonitorLineFormatter.LabelColor, runs[^2].Color);
    }

    [Fact]
    public void HiddenReadings_LeaveNoValueAndAGroupWithNothingLeftLosesItsLabel()
    {
        var items = All();
        items.ExceptWith([MonitorItem.Fps, MonitorItem.CpuUsage, MonitorItem.CpuFrequency,
            MonitorItem.GpuTemperature, MonitorItem.GpuUsage, MonitorItem.GpuPower, MonitorItem.GpuFrequency,
            MonitorItem.MemoryUsed]);

        var text = string.Concat(MonitorLineFormatter.FormatLine(new(Hybrid, 60, 48, Memory), items).Select(run => run.Text));

        // The 1% low follows the FPS, so without the FPS it is not shown either.
        Assert.Equal("CPU:  56 °C   20 W    RAM:  59 %", text);
    }

    [Fact]
    public void FrequencyAlone_HasNoLeadingGapAfterTheLabel()
    {
        var text = string.Concat(MonitorLineFormatter.FormatLine(new(Hybrid, null),
            new HashSet<MonitorItem> { MonitorItem.CpuFrequency, MonitorItem.GpuFrequency }).Select(run => run.Text));

        Assert.Equal("CPU:  P-Core  3964 MHz  E-Core  1982 MHz    GPU:  675 MHz", text);
    }

    [Fact]
    public void NothingChosen_IsAnEmptyView()
    {
        foreach (var layout in Enum.GetValues<MonitorLayout>())
            Assert.True(MonitorLineFormatter.Build(new(Hybrid, 60, 50, Memory), new HashSet<MonitorItem>(), layout).IsEmpty);
    }

    [Fact]
    public void Memory_UsesWindowsGigabytesAndWholePercent_AndDashesWithoutAReading()
    {
        Assert.Equal(("18.6 GB", "59 %"), MonitorLineFormatter.Memory(Memory));
        Assert.Equal(("—", "—"), MonitorLineFormatter.Memory(null));
        Assert.Equal(("—", "—"), MonitorLineFormatter.Memory(new MemoryReading(0, 0)));
        Assert.Equal(("—", "—"), MonitorLineFormatter.Memory(new MemoryReading(10, 20)));
    }

    // V1.1.1 S6: the user's reference is one narrow column at the edge of the screen, a line for each reading.
    [Fact]
    public void Vertical_IsOneColumn_WithALineForEachReading_AndAGapAboveEachGroup()
    {
        var view = MonitorLineFormatter.Build(new(Hybrid, 144, 98, Memory), All(), MonitorLayout.Vertical);

        Assert.All(view.Cells, cell => Assert.Equal(0, cell.Column));
        Assert.Equal(Enumerable.Range(0, view.Cells.Count), view.Cells.Select(cell => cell.Row));
        Assert.Equal(new[]
        {
            "FPS  144 | 98",
            "CPU", "56 °C", "15 %", "20 W", "P  3964 MHz", "E  1982 MHz",
            "GPU", "45 °C", "11 %", "32 W", "675 MHz",
            "RAM", "18.6 GB", "59 %"
        }, view.Cells.Select(Text));
        Assert.Equal(new[] { "CPU", "GPU", "RAM" }, view.Cells.Where(cell => cell.Gap == MonitorGap.Group).Select(Text));
        Assert.All(view.Cells.Where(cell => cell.Gap != MonitorGap.Group), cell => Assert.Equal(MonitorGap.None, cell.Gap));
    }

    [Fact]
    public void Vertical_KeepsTheColorsOfTheOtherLayouts()
    {
        var view = MonitorLineFormatter.Build(new(Hybrid, 144, 98, Memory), All(), MonitorLayout.Vertical);

        IEnumerable<string> Colors(string line) => view.Cells.Single(cell => Text(cell) == line).Runs.Select(run => run.Color);
        Assert.Equal([MonitorLineFormatter.FpsColor, MonitorLineFormatter.FpsColor, MonitorLineFormatter.SeparatorColor, MonitorLineFormatter.LowColor], Colors("FPS  144 | 98"));
        Assert.Equal([MonitorLineFormatter.LabelColor], Colors("CPU"));
        Assert.Equal([MonitorLineFormatter.CpuColor], Colors("56 °C"));
        Assert.Equal([MonitorLineFormatter.LabelColor, MonitorLineFormatter.CpuFrequencyColor], Colors("P  3964 MHz"));
        Assert.Equal([MonitorLineFormatter.GpuColor], Colors("32 W"));
        Assert.Equal([MonitorLineFormatter.GpuFrequencyColor], Colors("675 MHz"));
        Assert.Equal([MonitorLineFormatter.MemoryColor], Colors("59 %"));
    }

    private static string Text(MonitorCell cell) => string.Concat(cell.Runs.Select(run => run.Text));

    [Fact]
    public void Vertical_HiddenReadingsTakeNoLine_AndTheFirstGroupHasNoGapAboveIt()
    {
        var items = All();
        items.ExceptWith([MonitorItem.Fps, MonitorItem.CpuUsage, MonitorItem.GpuTemperature, MonitorItem.GpuUsage,
            MonitorItem.GpuPower, MonitorItem.GpuFrequency, MonitorItem.MemoryUsed]);

        var view = MonitorLineFormatter.Build(new(Hybrid, 60, 48, Memory), items, MonitorLayout.Vertical);

        Assert.Equal(new[] { "CPU", "56 °C", "20 W", "P  3964 MHz", "E  1982 MHz", "RAM", "59 %" }, view.Cells.Select(Text));
        Assert.Equal(MonitorGap.None, view.Cells[0].Gap);
        Assert.Equal(MonitorGap.Group, view.Cells[5].Gap);
    }

    [Fact]
    public void Vertical_CpuWithOneClock_HasOneLineForIt()
    {
        var ryzen = new HardwareTelemetrySnapshot(DateTimeOffset.UtcNow, [new(DeviceKind.Cpu, "Ryzen 9", 30, 50, 25, 5100)]);

        var view = MonitorLineFormatter.Build(new(ryzen, null), new HashSet<MonitorItem> { MonitorItem.CpuFrequency }, MonitorLayout.Vertical);

        Assert.Equal(new[] { "CPU", "5100 MHz" }, view.Cells.Select(Text));
    }

    [Fact]
    public void TwoRows_FpsOverMemoryOnTheLeft_CpuOverGpuOnTheRight()
    {
        var view = MonitorLineFormatter.Build(new(Hybrid, 144, 98, Memory), All(), MonitorLayout.TwoRows);

        string At(int row, int column) => string.Concat(view.Cells.Single(cell => cell.Row == row && cell.Column == column).Runs.Select(run => run.Text));
        Assert.Equal(new[] { "FPS", "144 | 98", "CPU", "56 °C", "15 %", "20 W" }, Enumerable.Range(0, 6).Select(column => At(0, column)));
        Assert.Equal(new[] { "RAM", "18.6 GB   59 %", "GPU", "45 °C", "11 %", "32 W" }, Enumerable.Range(0, 6).Select(column => At(1, column)));
        Assert.All(view.Cells.Where(cell => cell.Column == 2), cell => Assert.Equal(MonitorGap.Block, cell.Gap));
        Assert.Equal(2, view.Cells.Max(cell => cell.Row) + 1);
    }

    [Fact]
    public void TwoRows_WithoutFpsAndMemory_StartsAtTheLeftEdge()
    {
        var items = All();
        items.ExceptWith([MonitorItem.Fps, MonitorItem.OnePercentLow, MonitorItem.MemoryUsed, MonitorItem.MemoryPercent]);

        var view = MonitorLineFormatter.Build(new(Hybrid, 60), items, MonitorLayout.TwoRows);

        Assert.All(view.Cells.Where(cell => cell.Column == 2), cell => Assert.Equal(MonitorGap.None, cell.Gap));
        Assert.DoesNotContain(view.Cells, cell => cell.Column < 2);
    }

    [Fact]
    public void Horizontal_IsOneCellWithTheOneLineRuns()
    {
        var readings = new MonitorReadings(Hybrid, 72, 60, Memory);
        var view = MonitorLineFormatter.Build(readings, All(), MonitorLayout.Horizontal);

        var cell = Assert.Single(view.Cells);
        Assert.Equal(MonitorLineFormatter.FormatLine(readings, All()), cell.Runs);
    }
}
