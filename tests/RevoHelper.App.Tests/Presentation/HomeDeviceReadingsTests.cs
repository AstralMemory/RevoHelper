using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RevoHelper.App.Presentation;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Presentation;

/// <summary>
/// The device rows' second lines on the home page: the voltage under the power and the E cores' clock under the
/// P cores'. Fake readings only.
/// </summary>
[Collection("WPF alone")]
public sealed class HomeDeviceReadingsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("1.12 V", "1.12 V")]
    [InlineData("处理器报告的核心电压。Intel 处理器报告的是请求电压（VID，读不到整体值时取最高的核心），实际供电电压需另行测量。",
        "Core voltage reported by the processor. Intel processors report the voltage they request (VID; the highest core when there is no overall value), so the actual supply voltage needs a separate measurement.")]
    [InlineData("显卡驱动报告的核心电压。", "Core voltage reported by the graphics driver.")]
    public void EnglishCopy_CoversTheSecondLines(string chinese, string english) =>
        Assert.Equal(english, UiTextCatalog.Translate(chinese, "en-US"));

    [Fact]
    public void Telemetry_FillsTheSecondLinesAndAStaleRowDropsThem()
    {
        var vm = OfflineHomeWindow.CreateViewModel("zh-CN");
        vm.ApplyTelemetry(new HardwareTelemetrySnapshot(Start, Usual()));

        var cpu = Row(vm, DeviceKind.Cpu);
        Assert.Equal(("1.12 V", "P 3270 MHz", "E 3270 MHz"), (cpu.Voltage, cpu.FrequencyFirstLine, cpu.FrequencySecondLine));
        var gpu = Row(vm, DeviceKind.DiscreteGpu);
        Assert.Equal(("0.89 V", "1177 MHz", ""), (gpu.Voltage, gpu.FrequencyFirstLine, gpu.FrequencySecondLine));
        var integrated = Row(vm, DeviceKind.IntegratedGpu);
        Assert.Equal(("", "550 MHz", ""), (integrated.Voltage, integrated.FrequencyFirstLine, integrated.FrequencySecondLine));

        // The same readings again leave the rows alone.
        var before = vm.Devices.ToArray();
        vm.ApplyTelemetry(new HardwareTelemetrySnapshot(Start.AddSeconds(1), Usual()));
        Assert.All(before.Zip(vm.Devices), pair => Assert.Same(pair.First, pair.Second));

        // A row the sensors stopped reporting loses its old voltage with its other numbers.
        vm.ApplyTelemetry(new HardwareTelemetrySnapshot(Start.AddMinutes(1), []));
        Assert.All(vm.Devices, device => Assert.Equal(("", "N/A", ""), (device.Voltage, device.FrequencyFirstLine, device.FrequencySecondLine)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void LongestReadingsFitTheirColumnsAndEachLineStaysLevelAcrossTheRow(string language)
    {
        OfflineHomeWindow.RunOnSta(() =>
        {
            var vm = OfflineHomeWindow.CreateViewModel(language);
            vm.ApplyTelemetry(new HardwareTelemetrySnapshot(Start,
            [
                new(DeviceKind.Cpu, "Core Ultra 9 275HX", 100, 100, 155, 5400, 5400, 4600) { VoltageV = 1.405 },
                new(DeviceKind.DiscreteGpu, "GeForce RTX 5090 Laptop GPU", 100, 100, 175, 2235, DedicatedMemoryMegabytes: 24576)
                    { VoltageV = 1.05 },
                new(DeviceKind.IntegratedGpu, "Intel Graphics", 100, 100, 12, 2000)
            ]));
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                OfflineHomeWindow.Arrange(window, vm);
                var rows = Assert.IsType<ItemsControl>(window.FindName("DeviceSensorsPanel"));
                Assert.Equal(3, rows.Items.Count);
                for (var index = 0; index < rows.Items.Count; index++)
                {
                    var presenter = Assert.IsType<ContentPresenter>(rows.ItemContainerGenerator.ContainerFromIndex(index));
                    TextBlock Part(string name) => Assert.IsType<TextBlock>(presenter.ContentTemplate.FindName(name, presenter));
                    var device = (DeviceStatus)presenter.Content;
                    var border = Assert.IsType<Border>(presenter.ContentTemplate.FindName("DeviceRowBorder", presenter));
                    var inside = new Rect(0, 1, border.ActualWidth, border.ActualHeight - 1);
                    // Each row with a voltage reading shows it; only the processor has a second clock, its E cores.
                    Assert.Equal(device.Kind is not DeviceKind.IntegratedGpu, Part("VoltageValue").Visibility == Visibility.Visible);
                    Assert.Equal(device.Kind is DeviceKind.Cpu, Part("FrequencySecondValue").Visibility == Visibility.Visible);
                    // Only a processor's tooltip talks about requested voltage.
                    Assert.Equal(device.Kind is DeviceKind.Cpu, Assert.IsType<string>(Part("VoltageValue").ToolTip).Contains("VID"));

                    var lines = new Dictionary<string, double>();
                    foreach (var name in new[] { "UsageValue", "TemperatureValue", "PowerValue", "FrequencyValue", "VoltageValue", "FrequencySecondValue" })
                    {
                        var text = Part(name);
                        if (text.Visibility != Visibility.Visible) continue;
                        var grid = Assert.IsType<Grid>(VisualTreeHelper.GetParent(text));
                        var column = Grid.GetColumn(text);
                        var left = grid.ColumnDefinitions.Take(column).Sum(definition => definition.ActualWidth);
                        var inGrid = text.TransformToAncestor(grid).TransformBounds(new Rect(text.RenderSize));
                        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(text.ActualWidth + 0.5 >= text.DesiredSize.Width, $"{name} '{text.Text}' is squeezed in {language}.");
                        Assert.True(inGrid.Left >= left - 0.5 && inGrid.Right <= left + grid.ColumnDefinitions[column].ActualWidth + 0.5,
                            $"{name} '{text.Text}' leaves its column in {language}.");
                        // Below the line that separates the row from the one above it.
                        var inRow = text.TransformToAncestor(border).TransformBounds(new Rect(text.RenderSize));
                        Assert.True(inside.Contains(inRow), $"{name} leaves row {index} in {language}: {inRow}.");
                        lines[name] = inRow.Top + text.BaselineOffset;
                    }

                    // Readings that have something below them stand on one line, and what is below them on another. A power
                    // or clock without anything below it stands in the middle of the row instead.
                    Assert.Equal(lines["UsageValue"], lines["TemperatureValue"], 1);
                    if (device.Kind is not DeviceKind.IntegratedGpu) Assert.Equal(lines["UsageValue"], lines["PowerValue"], 1);
                    if (device.Kind is not DeviceKind.Cpu) continue;
                    Assert.Equal(lines["UsageValue"], lines["FrequencyValue"], 1);
                    Assert.InRange(Math.Abs(lines["VoltageValue"] - lines["FrequencySecondValue"]), 0, 1);
                }
            }
            finally { window.Close(); }
        });
    }

    private static DeviceTelemetry[] Usual() =>
    [
        new(DeviceKind.Cpu, "Core Ultra 9 275HX", 18, 41, 17, 3270, 3270, 3270) { VoltageV = 1.118 },
        new(DeviceKind.DiscreteGpu, "GeForce RTX 5090 Laptop GPU", 28, 33, 33, 1177, DedicatedMemoryMegabytes: 24576)
            { VoltageV = 0.885 },
        new(DeviceKind.IntegratedGpu, "Intel Graphics", 17, 41, 0, 550)
    ];

    private static DeviceStatus Row(MainWindowViewModel vm, DeviceKind kind) => Assert.Single(vm.Devices, device => device.Kind == kind);
}
