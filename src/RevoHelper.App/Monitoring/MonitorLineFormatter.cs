using System.Globalization;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Monitoring;

public sealed record MonitorTextRun(string Text, string Color);

/// <summary>Everything one refresh of the monitor window can show. Missing values show a dash.</summary>
public sealed record MonitorReadings(
    HardwareTelemetrySnapshot? Hardware,
    double? FramesPerSecond,
    double? OnePercentLowFramesPerSecond = null,
    MemoryReading? Memory = null,
    double? FallbackCpuTemperature = null);

/// <summary>Space before a cell: none at the start of a row, a value gap between columns, a wider gap between the
/// two halves of the two-row layout, and space above the first line of a group in the column layout.</summary>
public enum MonitorGap
{
    None,
    Value,
    Block,
    Group
}

/// <summary>One piece of text in the monitor window's grid. The one-line layout is a single cell.</summary>
public sealed record MonitorCell(int Row, int Column, IReadOnlyList<MonitorTextRun> Runs, MonitorGap Gap = MonitorGap.None);

public sealed record MonitorView(MonitorLayout Layout, IReadOnlyList<MonitorCell> Cells)
{
    public bool IsEmpty => Cells.Count == 0;
}

public static class MonitorLineFormatter
{
    public const string FpsColor = "#38FF98";
    public const string LabelColor = "#FFFFFF";
    /// <summary>The bar between the FPS and its 1% low, as in "144 | 98".</summary>
    public const string SeparatorColor = "#A9B1BC";
    public const string LowColor = "#B8F5D2";
    public const string CpuColor = "#57ACFF";
    public const string CpuFrequencyColor = "#00CED1";
    public const string GpuColor = "#FFB13C";
    public const string GpuFrequencyColor = "#FF7800";
    public const string MemoryColor = "#FF7AC8";
    private const double BytesPerGigabyte = 1024d * 1024 * 1024;

    /// <summary>The readings the bar showed before they could be chosen: FPS, CPU and GPU.</summary>
    public static IReadOnlySet<MonitorItem> OriginalItems { get; } = new HashSet<MonitorItem>(
        Enum.GetValues<MonitorItem>().Where(item => item is not (MonitorItem.OnePercentLow or
            MonitorItem.MemoryUsed or MonitorItem.MemoryPercent)));

    private static string Number(double? value, string unit) =>
        value is double number && double.IsFinite(number) && number >= 0
            ? Math.Round(number, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + unit : "—";

    /// <summary>The original one-line bar: FPS, CPU and GPU.</summary>
    public static IReadOnlyList<MonitorTextRun> Format(HardwareTelemetrySnapshot? snapshot, double? fps, double? fallbackCpuTemperature = null) =>
        FormatLine(new(snapshot, fps, FallbackCpuTemperature: fallbackCpuTemperature), OriginalItems);

    /// <summary>The one-line bar with the chosen readings, in their fixed order; memory comes last, at the right.</summary>
    public static IReadOnlyList<MonitorTextRun> FormatLine(MonitorReadings readings, IReadOnlySet<MonitorItem> items)
    {
        var groups = Groups(readings, items);
        var runs = new List<MonitorTextRun>();
        foreach (var group in groups)
        {
            var separator = runs.Count > 0 ? "    " : "";
            if (group.Kind == GroupKind.Fps)
            {
                // "FPS 72" stays one run; " | 60" follows it when the 1% low is shown.
                var fps = group.Slots[0]!;
                runs.Add(new(separator + "FPS " + fps[0].Text, FpsColor));
                runs.AddRange(fps.Skip(1));
                continue;
            }
            runs.Add(new(separator + group.Label + ":  ", LabelColor));
            var values = group.Slots.Take(group.Kind == GroupKind.Memory ? 2 : 3).OfType<IReadOnlyList<MonitorTextRun>>().ToArray();
            if (values.Length > 0)
                runs.Add(new(string.Join("   ", values.Select(value => value[0].Text)), values[0][0].Color));
            if (group.Kind != GroupKind.Memory && group.Slots[3] is { } frequency)
            {
                if (frequency.Count == 1)
                    runs.Add(new((values.Length > 0 ? "   " : "") + frequency[0].Text, frequency[0].Color));
                else
                {
                    // "  P-Core  3292 MHz  E-Core  1995 MHz", as the original bar.
                    runs.Add(new((values.Length > 0 ? "  " : "") + "P-Core  ", LabelColor));
                    runs.Add(frequency[1]);
                    runs.Add(new("  E-Core  ", LabelColor));
                    runs.Add(frequency[3]);
                }
            }
        }
        return runs;
    }

    /// <summary>The chosen readings arranged for <paramref name="layout"/>. In two rows CPU and GPU share their columns:
    /// temperature, usage, power and clock line up, and a hidden reading leaves its column empty. FPS and memory measure
    /// other things, so each is one cell beside its label. In a column every reading has a line of its own.</summary>
    public static MonitorView Build(MonitorReadings readings, IReadOnlySet<MonitorItem> items, MonitorLayout layout)
    {
        if (layout == MonitorLayout.Horizontal)
        {
            var line = FormatLine(readings, items);
            return new(layout, line.Count == 0 ? [] : [new MonitorCell(0, 0, line)]);
        }

        var groups = Groups(readings, items);
        var cells = new List<MonitorCell>();
        if (layout == MonitorLayout.Vertical)
        {
            foreach (var group in groups)
            {
                var gap = cells.Count > 0 ? MonitorGap.Group : MonitorGap.None;
                foreach (var line in ColumnLines(group))
                {
                    cells.Add(new(cells.Count, 0, line, gap));
                    gap = MonitorGap.None;
                }
            }
        }
        else
        {
            // FPS over memory on the left, CPU over GPU on the right.
            var left = groups.Where(group => group.Kind is GroupKind.Fps or GroupKind.Memory).ToArray();
            var right = groups.Where(group => group.Kind is GroupKind.Cpu or GroupKind.Gpu).ToArray();
            foreach (var group in left)
                AddRow(cells, group, group.Kind == GroupKind.Fps ? 0 : 1, 0, MonitorGap.None);
            foreach (var group in right)
                AddRow(cells, group, group.Kind == GroupKind.Cpu ? 0 : 1, 2, left.Length > 0 ? MonitorGap.Block : MonitorGap.None);
        }
        return new(layout, cells);
    }

    /// <summary>A group in the column layout: the FPS beside its label; for the others the label, then a line for each
    /// reading. The two clocks of a hybrid CPU take a line each and the home page's short labels, which keep the column
    /// narrow.</summary>
    private static IEnumerable<IReadOnlyList<MonitorTextRun>> ColumnLines(Group group)
    {
        var values = group.Slots.OfType<IReadOnlyList<MonitorTextRun>>();
        if (group.Kind == GroupKind.Fps)
        {
            yield return [new(group.Label + "  ", FpsColor), .. values.First()];
            yield break;
        }
        yield return [new(group.Label, LabelColor)];
        foreach (var runs in values)
        {
            if (runs.Count == 1) { yield return runs; continue; }
            yield return [new("P  ", LabelColor), runs[1]];
            yield return [new("E  ", LabelColor), runs[3]];
        }
    }

    private static void AddRow(List<MonitorCell> cells, Group group, int row, int firstColumn, MonitorGap labelGap)
    {
        cells.Add(new(row, firstColumn, [new(group.Label, group.Kind == GroupKind.Fps ? FpsColor : LabelColor)], labelGap));
        var values = group.Slots.OfType<IReadOnlyList<MonitorTextRun>>().ToArray();
        if (group.Kind == GroupKind.Fps)
        {
            cells.Add(new(row, firstColumn + 1, values[0], MonitorGap.Value));
            return;
        }
        if (group.Kind == GroupKind.Memory)
        {
            cells.Add(new(row, firstColumn + 1, [new(string.Join("   ", values.Select(value => value[0].Text)), MemoryColor)],
                MonitorGap.Value));
            return;
        }
        for (var slot = 0; slot < group.Slots.Count; slot++)
        {
            if (group.Slots[slot] is { } runs) cells.Add(new(row, firstColumn + 1 + slot, runs, MonitorGap.Value));
        }
    }

    private enum GroupKind { Fps, Cpu, Gpu, Memory }

    /// <summary>A label and its value slots: the FPS, with its 1% low after a bar; temperature, usage, power and clock;
    /// used memory and its share. A hidden reading leaves its slot null.</summary>
    private sealed record Group(GroupKind Kind, string Label, IReadOnlyList<IReadOnlyList<MonitorTextRun>?> Slots);

    private static List<Group> Groups(MonitorReadings readings, IReadOnlySet<MonitorItem> items)
    {
        var snapshot = readings.Hardware;
        var cpu = snapshot?.Devices.FirstOrDefault(device => device.Kind == DeviceKind.Cpu);
        // Any GPU is better than none: a GPU the sensors could not classify still has readings.
        var gpu = snapshot?.Devices.FirstOrDefault(device => device.Kind == DeviceKind.DiscreteGpu)
            ?? snapshot?.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IntegratedGpu)
            ?? snapshot?.Devices.FirstOrDefault(device => device.Kind != DeviceKind.Cpu);
        // Sensors first, then the OEM service, then the firmware's thermal zone.
        var cpuTemperature = cpu?.TemperatureC ?? readings.FallbackCpuTemperature ?? cpu?.ZoneTemperatureC;
        IReadOnlyList<MonitorTextRun>? One(MonitorItem item, string text, string color) =>
            items.Contains(item) ? [new(text, color)] : null;

        var groups = new List<Group>();
        // The 1% low has no label of its own: it follows the FPS after a bar, so it is shown only with the FPS.
        if (items.Contains(MonitorItem.Fps))
            groups.Add(new(GroupKind.Fps, "FPS",
            [
                items.Contains(MonitorItem.OnePercentLow)
                    ?
                    [
                        new(Number(readings.FramesPerSecond, ""), FpsColor), new(" | ", SeparatorColor),
                        new(Number(readings.OnePercentLowFramesPerSecond, ""), LowColor)
                    ]
                    : [new(Number(readings.FramesPerSecond, ""), FpsColor)]
            ]));

        if (items.Contains(MonitorItem.CpuTemperature) || items.Contains(MonitorItem.CpuUsage) ||
            items.Contains(MonitorItem.CpuPower) || items.Contains(MonitorItem.CpuFrequency))
        {
            IReadOnlyList<MonitorTextRun>? frequency = null;
            if (items.Contains(MonitorItem.CpuFrequency))
            {
                frequency = cpu?.PerformanceCoreFrequencyMhz is > 0 || cpu?.EfficiencyCoreFrequencyMhz is > 0
                    ?
                    [
                        new("P-Core  ", LabelColor), new(Number(cpu.PerformanceCoreFrequencyMhz, " MHz"), CpuFrequencyColor),
                        new("  E-Core  ", LabelColor), new(Number(cpu.EfficiencyCoreFrequencyMhz, " MHz"), CpuFrequencyColor)
                    ]
                    : [new(Number(cpu?.FrequencyMhz, " MHz"), CpuFrequencyColor)];
            }
            groups.Add(new(GroupKind.Cpu, "CPU",
            [
                One(MonitorItem.CpuTemperature, Number(cpuTemperature, " °C"), CpuColor),
                One(MonitorItem.CpuUsage, Number(cpu?.UsagePercent, " %"), CpuColor),
                One(MonitorItem.CpuPower, Number(cpu?.PowerWatts, " W"), CpuColor),
                frequency
            ]));
        }

        if (items.Contains(MonitorItem.GpuTemperature) || items.Contains(MonitorItem.GpuUsage) ||
            items.Contains(MonitorItem.GpuPower) || items.Contains(MonitorItem.GpuFrequency))
            groups.Add(new(GroupKind.Gpu, "GPU",
            [
                One(MonitorItem.GpuTemperature, Number(gpu?.TemperatureC, " °C"), GpuColor),
                One(MonitorItem.GpuUsage, Number(gpu?.UsagePercent, " %"), GpuColor),
                One(MonitorItem.GpuPower, Number(gpu?.PowerWatts, " W"), GpuColor),
                One(MonitorItem.GpuFrequency, Number(gpu?.FrequencyMhz, " MHz"), GpuFrequencyColor)
            ]));

        if (items.Contains(MonitorItem.MemoryUsed) || items.Contains(MonitorItem.MemoryPercent))
        {
            var (used, percent) = Memory(readings.Memory);
            groups.Add(new(GroupKind.Memory, "RAM",
            [
                One(MonitorItem.MemoryUsed, used, MemoryColor),
                One(MonitorItem.MemoryPercent, percent, MemoryColor)
            ]));
        }
        return groups;
    }

    /// <summary>"18.6 GB" and "59 %", in Windows' GB (2^30 bytes) like the home page; dashes when Windows gave nothing
    /// usable.</summary>
    public static (string Used, string Percent) Memory(MemoryReading? reading)
    {
        if (reading is not { TotalBytes: > 0 } memory || memory.AvailableBytes > memory.TotalBytes) return ("—", "—");
        var used = memory.TotalBytes - memory.AvailableBytes;
        var gigabytes = Math.Round(used / BytesPerGigabyte, 1, MidpointRounding.AwayFromZero);
        return (gigabytes.ToString("0.0", CultureInfo.InvariantCulture) + " GB",
            Number(100d * used / memory.TotalBytes, " %"));
    }
}
