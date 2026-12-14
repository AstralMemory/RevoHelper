using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.Core.Tests.Telemetry;

public sealed class TelemetryFormatterTests
{
    [Fact]
    public void Format_UsesCompactUnits()
    {
        var telemetry = new DeviceTelemetry(
            DeviceKind.Cpu,
            "Core Ultra 9 275HX",
            UsagePercent: 32.4,
            TemperatureC: 62.1,
            PowerWatts: 38.2,
            FrequencyMhz: 3800.4);

        var display = TelemetryFormatter.Format(telemetry);

        Assert.Equal("32%", display.Usage);
        Assert.Equal("62°C", display.Temperature);
        Assert.Equal("38 W", display.Power);
        Assert.Equal("3800 MHz", display.Frequency);
    }

    [Fact]
    public void Format_UsesNAForMissingOrNonFiniteValues()
    {
        var telemetry = new DeviceTelemetry(
            DeviceKind.DiscreteGpu,
            "GeForce RTX 5090 Laptop GPU",
            UsagePercent: null,
            TemperatureC: double.NaN,
            PowerWatts: double.PositiveInfinity,
            FrequencyMhz: null);

        var display = TelemetryFormatter.Format(telemetry);

        Assert.Equal("N/A", display.Usage);
        Assert.Equal("N/A", display.Temperature);
        Assert.Equal("N/A", display.Power);
        Assert.Equal("N/A", display.Frequency);
    }

    [Fact]
    public void Format_CpuHybridClocks_AreShownSeparatelyOnTwoCompactLines()
    {
        var telemetry = new DeviceTelemetry(
            DeviceKind.Cpu,
            "Core Ultra 9 275HX",
            UsagePercent: 19,
            TemperatureC: 61,
            PowerWatts: 40,
            FrequencyMhz: null,
            PerformanceCoreFrequencyMhz: 5187,
            EfficiencyCoreFrequencyMhz: 1995);

        var display = TelemetryFormatter.Format(telemetry);

        Assert.Equal("P 5187 MHz\nE 1995 MHz", display.Frequency);
    }

    // A powered-down discrete GPU is not a failed reading: say so instead of N/A.
    [Fact]
    public void Format_ASleepingGpuSaysAsleepWhereItHasNoLiveValue()
    {
        var display = TelemetryFormatter.Format(new DeviceTelemetry(
            DeviceKind.DiscreteGpu, "GeForce RTX 5090 Laptop GPU", 0, null, 0, null, Asleep: true));

        Assert.Equal("0%", display.Usage);
        Assert.Equal("休眠", display.Temperature);
        Assert.Equal("0 W", display.Power);
        Assert.Equal("休眠", display.Frequency);
        Assert.Equal("", display.Voltage);
    }

    // The voltage is a second line under the power; with no reading there is no line at all.
    [Fact]
    public void Format_TheVoltageHasTwoDecimalsAndIsEmptyWithoutAReading()
    {
        var gpu = new DeviceTelemetry(DeviceKind.DiscreteGpu, "GeForce RTX 5090 Laptop GPU", 28, 33, 33, 1177.4)
        {
            VoltageV = 0.8849
        };

        var display = TelemetryFormatter.Format(gpu);
        Assert.Equal(("1177 MHz", "0.88 V"), (display.Frequency, display.Voltage));
        Assert.Equal("", TelemetryFormatter.Format(gpu with { VoltageV = null }).Voltage);
        Assert.Equal("", TelemetryFormatter.Format(gpu with { VoltageV = 0 }).Voltage);

        // A sleeping GPU shows none: its sensors still hold the number from before it slept.
        var asleep = TelemetryFormatter.Format(gpu with { FrequencyMhz = null, Asleep = true });
        Assert.Equal(("休眠", ""), (asleep.Frequency, asleep.Voltage));
    }
}
