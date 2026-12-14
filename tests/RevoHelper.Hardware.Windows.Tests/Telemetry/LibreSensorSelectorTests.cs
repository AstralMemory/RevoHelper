using RevoHelper.Hardware.Windows.Telemetry;
using LibreHardwareMonitor.Hardware;

namespace RevoHelper.Hardware.Windows.Tests.Telemetry;

public sealed class LibreSensorSelectorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selection_DoesNotAllocateCopiesOfTheSensorList(bool cpu)
    {
        var sensors = Enumerable.Range(0, 64)
            .Select(index => new SensorDescriptor($"Sensor {index}", SensorValueKind.Clock, 1000))
            .ToArray();
        Func<SelectedTelemetry> select = cpu
            ? () => LibreSensorSelector.SelectCpu(sensors)
            : () => LibreSensorSelector.SelectGpu(sensors);
        for (var index = 0; index < 100; index++) select();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++) select();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 512_000, $"Selection allocated {allocated} bytes for 1000 samples.");
    }

    [Fact]
    public void SelectCpu_PreservesPriorityAndFirstValidDuplicateWithoutMutatingInput()
    {
        SensorDescriptor[] sensors =
        [
            new("Core Average", SensorValueKind.Temperature, 40),
            new("CPU Package", SensorValueKind.Temperature, double.NaN),
            new("cpu package", SensorValueKind.Temperature, 60),
            new("CPU Package", SensorValueKind.Temperature, 70),
            new("CPU Core #1", SensorValueKind.Clock, 3000),
            new("CPU Core #0", SensorValueKind.Clock, -1),
            new("CPU Core #0", SensorValueKind.Clock, 4000),
            new("P-Core #1", SensorValueKind.Clock, double.PositiveInfinity),
            new("CPU Total", SensorValueKind.Load, null),
            new("CPU Total", SensorValueKind.Load, 0)
        ];
        var original = sensors.ToArray();

        var reading = LibreSensorSelector.SelectCpu(sensors);

        Assert.Equal(60, reading.TemperatureC);
        Assert.Equal(4000, reading.FrequencyMhz);
        Assert.Equal(0, reading.UsagePercent);
        Assert.Null(reading.PerformanceCoreFrequencyMhz);
        Assert.Equal(original, sensors);
    }

    // A zero watt reading is a sensor that reports nothing, so the next named one is used (V1.0.7: no N/A
    // while another power sensor of the same GPU has a value). A zero load is a real idle reading.
    [Fact]
    public void SelectGpu_KeepsPriorityAndSkipsAPowerSensorThatReadsZero()
    {
        var reading = LibreSensorSelector.SelectGpu([
            new("D3D 3D", SensorValueKind.Load, 90),
            new("GPU Core", SensorValueKind.Load, double.NaN),
            new("gpu core", SensorValueKind.Load, 0),
            new("GPU Board Power", SensorValueKind.Power, 100),
            new("GPU Package", SensorValueKind.Power, 50),
            new("GPU Power", SensorValueKind.Power, 0)]);

        Assert.Equal(0, reading.UsagePercent);
        Assert.Equal(50, reading.PowerWatts);
    }

    [Fact]
    public void SelectCpu_ANewTemperatureLabelOfTheDieIsStillRead()
    {
        Assert.Equal(71, LibreSensorSelector.SelectCpu([
            new("CCD1 (Tdie)", SensorValueKind.Temperature, 66),
            new("CCD2 (Tdie)", SensorValueKind.Temperature, 71),
            new("CPU Core #1 Distance to TjMax", SensorValueKind.Temperature, 40)]).TemperatureC);
        Assert.Equal(83, LibreSensorSelector.SelectCpu([
            new("P-Core #1", SensorValueKind.Temperature, 83),
            new("E-Core #1", SensorValueKind.Temperature, 60)]).TemperatureC);
    }

    [Fact]
    public void SelectCpu_AZeroDegreeReadingIsNotATemperature()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Package", SensorValueKind.Temperature, 0),
            new("Core Max", SensorValueKind.Temperature, 74)]);

        Assert.Equal(74, reading.TemperatureC);
    }

    [Fact]
    public void SelectCpu_WithoutCpuTotalAveragesTheCoreLoads()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Core #1", SensorValueKind.Load, 10),
            new("CPU Core #2", SensorValueKind.Load, 30),
            new("Memory", SensorValueKind.Load, 80)]);

        Assert.Equal(20, reading.UsagePercent);
        Assert.Equal(30, reading.MaximumCoreUsagePercent);
    }

    [Fact]
    public void SelectGpu_OtherLabelsOfTheSameReadingsAreUsedAsTaskManagerWould()
    {
        var reading = LibreSensorSelector.SelectGpu([
            new("D3D Copy", SensorValueKind.Load, 4),
            new("D3D Video Decode", SensorValueKind.Load, 37),
            new("GPU Hot Spot", SensorValueKind.Temperature, 81),
            new("GPU Memory Junction", SensorValueKind.Temperature, 90),
            new("GPU Edge", SensorValueKind.Temperature, 63),
            new("GPU SoC", SensorValueKind.Power, 8),
            new("GPU Total", SensorValueKind.Power, 41)]);

        Assert.Equal(37, reading.UsagePercent);
        Assert.Equal(63, reading.TemperatureC);
        Assert.Equal(41, reading.PowerWatts);
    }

    [Fact]
    public void Selection_EnumeratesLiveSourceOnlyOncePerSampleAndReadsFreshValues()
    {
        var enumerations = 0;
        var load = 12d;
        IEnumerable<SensorDescriptor> ReadSensors()
        {
            enumerations++;
            yield return new("CPU Total", SensorValueKind.Load, load);
            yield return new("GPU Core", SensorValueKind.Load, load);
        }

        Assert.Equal(12, LibreSensorSelector.SelectCpu(ReadSensors()).UsagePercent);
        Assert.Equal(1, enumerations);
        load = 34;
        Assert.Equal(34, LibreSensorSelector.SelectGpu(ReadSensors()).UsagePercent);
        Assert.Equal(2, enumerations);
    }

    [Theory]
    [InlineData(SensorType.Load, SensorValueKind.Load)]
    [InlineData(SensorType.Temperature, SensorValueKind.Temperature)]
    [InlineData(SensorType.Power, SensorValueKind.Power)]
    [InlineData(SensorType.Clock, SensorValueKind.Clock)]
    [InlineData(SensorType.SmallData, SensorValueKind.Memory)]
    [InlineData(SensorType.Voltage, SensorValueKind.Voltage)]
    public void DescriptorFactory_MapsSupportedLibreSensorTypes(
        SensorType sensorType,
        SensorValueKind expected)
    {
        var descriptor = LibreSensorDescriptorFactory.Create("Sensor", sensorType, 12.5f);

        Assert.NotNull(descriptor);
        Assert.Equal(expected, descriptor.Kind);
        Assert.Equal(12.5, descriptor.Value);
    }

    [Fact]
    public void DescriptorFactory_IgnoresUnsupportedSensorTypes()
    {
        Assert.Null(LibreSensorDescriptorFactory.Create("Fan", SensorType.Fan, 2400f));
    }

    [Fact]
    public void SelectCpu_ReadsTheCoreVoltageAndFallsBackToTheHighestPerCoreReading()
    {
        Assert.Equal(1.118, LibreSensorSelector.SelectCpu(
        [
            new("CPU Core", SensorValueKind.Voltage, 1.118),
            new("P-Core #1", SensorValueKind.Voltage, 1.3),
            new("CPU Core", SensorValueKind.Clock, 1.118)
        ]).VoltageV);
        // An AMD rail as the SMU reports it.
        Assert.Equal(1.05, LibreSensorSelector.SelectCpu([new("VDDCR", SensorValueKind.Voltage, 1.05)]).VoltageV);
        // No package reading: the highest core under any numbering, but never the SoC or a parked core's 0 V.
        Assert.Equal(1.24, LibreSensorSelector.SelectCpu(
        [
            new("P-Core #1", SensorValueKind.Voltage, 1.21),
            new("E-Core #3", SensorValueKind.Voltage, 1.24),
            new("Core #2", SensorValueKind.Voltage, 0),
            new("VDDCR SoC", SensorValueKind.Voltage, 1.3)
        ]).VoltageV);
        // AMD's per-core requests are not the rail, and neither is the SoC.
        Assert.Null(LibreSensorSelector.SelectCpu(
        [
            new("VDDCR SoC", SensorValueKind.Voltage, 1.3),
            new("Core #1 VID", SensorValueKind.Voltage, 1.55)
        ]).VoltageV);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.15)]
    [InlineData(3.3)]
    [InlineData(double.NaN)]
    public void SelectCpu_TreatsAnImpossibleCoreVoltageAsMissing(double volts)
    {
        Assert.Null(LibreSensorSelector.SelectCpu([new("CPU Core", SensorValueKind.Voltage, volts)]).VoltageV);
    }

    [Fact]
    public void SelectCpu_UsesPackageMetricsAndHighestValidPerformanceAndEfficiencyClocks()
    {
        SensorDescriptor[] sensors =
        [
            new("CPU Core #1", SensorValueKind.Load, 10),
            new("CPU Total", SensorValueKind.Load, 32),
            new("CPU Core #1", SensorValueKind.Temperature, 68),
            new("CPU Package", SensorValueKind.Temperature, 62),
            new("CPU Package", SensorValueKind.Power, 38),
            new("P-Core #1", SensorValueKind.Clock, 4000),
            new("P-Core #2", SensorValueKind.Clock, 5153),
            new("P-Core #3", SensorValueKind.Clock, null),
            new("E-Core #1", SensorValueKind.Clock, 1982),
            new("E-Core #2", SensorValueKind.Clock, 1800)
        ];

        var reading = LibreSensorSelector.SelectCpu(sensors);

        Assert.Equal(32, reading.UsagePercent);
        Assert.Equal(62, reading.TemperatureC);
        Assert.Equal(38, reading.PowerWatts);
        Assert.Null(reading.FrequencyMhz);
        Assert.Equal(5153, reading.PerformanceCoreFrequencyMhz);
        Assert.Equal(1982, reading.EfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public void SelectCpu_WhenHybridTopologyIsUnavailable_FallsBackToCoreZero()
    {
        SensorDescriptor[] sensors =
        [
            new("CPU Core #0", SensorValueKind.Clock, 4277),
            new("CPU Core #1", SensorValueKind.Clock, 3192)
        ];

        var reading = LibreSensorSelector.SelectCpu(sensors);

        Assert.Equal(4277, reading.FrequencyMhz);
        Assert.Null(reading.PerformanceCoreFrequencyMhz);
        Assert.Null(reading.EfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public void SelectCpu_NonHybridTopology_UsesHighestValidNumberedCoreClock()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Core #0", SensorValueKind.Clock, 800),
            new("CPU Core #1", SensorValueKind.Clock, 2200),
            new("CPU Core #7", SensorValueKind.Clock, 5150),
            new("cpu core #11", SensorValueKind.Clock, 5300),
            new("CPU Core #3", SensorValueKind.Clock, double.NaN),
            new("CPU Core #4", SensorValueKind.Clock, double.PositiveInfinity),
            new("CPU Core #5", SensorValueKind.Clock, -1),
            new("Bus Speed", SensorValueKind.Clock, 9000),
            new("CPU Core #12 Effective", SensorValueKind.Clock, 9500),
            new("CPU Core #13", SensorValueKind.Temperature, 10000)]);

        Assert.Equal(5300, reading.FrequencyMhz);
        Assert.Null(reading.PerformanceCoreFrequencyMhz);
        Assert.Null(reading.EfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public void SelectCpu_NonHybridWithoutCoreZeroOrOne_StillFindsAvailableCore()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Core #5", SensorValueKind.Clock, 4900),
            new("CPU Core #6", SensorValueKind.Clock, 4800),
            new("CPU Core #", SensorValueKind.Clock, 9000)]);

        Assert.Equal(4900, reading.FrequencyMhz);
    }

    [Fact]
    public void SelectCpu_AmdRyzenLabels_PreserveAvailableTemperaturePowerAndCoreClock()
    {
        // Names used by LibreHardwareMonitor 0.9.6 Amd17Cpu (including Zen 5).
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Total", SensorValueKind.Load, 6),
            new("Core (Tctl/Tdie)", SensorValueKind.Temperature, 72.5),
            new("Package", SensorValueKind.Power, 32.5),
            new("Core #1", SensorValueKind.Clock, 4350),
            new("Core #2", SensorValueKind.Clock, 4900),
            new("Core #3", SensorValueKind.Clock, null),
            new("Cores (Average)", SensorValueKind.Clock, 4625),
            new("Core #2 (Effective)", SensorValueKind.Clock, 9000),
            new("Bus Speed", SensorValueKind.Clock, 100)]);

        Assert.Equal(6, reading.UsagePercent);
        Assert.Equal(72.5, reading.TemperatureC);
        Assert.Equal(32.5, reading.PowerWatts);
        Assert.Equal(4900, reading.FrequencyMhz);
        Assert.Null(reading.PerformanceCoreFrequencyMhz);
        Assert.Null(reading.EfficiencyCoreFrequencyMhz);
    }

    [Theory]
    [InlineData("Core (Tctl/Tdie)")]
    [InlineData("Core (Tdie)")]
    [InlineData("Core (Tctl)")]
    public void SelectCpu_AmdTemperatureAliases_AreRecognized(string sensorName)
    {
        var reading = LibreSensorSelector.SelectCpu([
            new(sensorName, SensorValueKind.Temperature, 64.5)]);

        Assert.Equal(64.5, reading.TemperatureC);
    }

    [Fact]
    public void SelectCpu_AmdTemperature_PrefersDieOverOffsetControlReading()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("Core (Tctl)", SensorValueKind.Temperature, 82),
            new("Core (Tdie)", SensorValueKind.Temperature, 62),
            new("CCD1 (Tdie)", SensorValueKind.Temperature, 90)]);

        Assert.Equal(62, reading.TemperatureC);
    }

    [Fact]
    public void SelectCpu_AmdCoreNames_OnlyUseValidNumberedOperatingClocks()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("core #11", SensorValueKind.Clock, 5100),
            new("Core #1", SensorValueKind.Clock, 4300),
            new("Core #3", SensorValueKind.Clock, double.NaN),
            new("Core #4", SensorValueKind.Clock, double.PositiveInfinity),
            new("Core #5", SensorValueKind.Clock, -1),
            new("Core #", SensorValueKind.Clock, 9000),
            new("Core #6 (Effective)", SensorValueKind.Clock, 9000),
            new("Core #7", SensorValueKind.Temperature, 9000)]);

        Assert.Equal(5100, reading.FrequencyMhz);
    }

    [Fact]
    public void SelectCpu_AmdInvalidReadings_RemainUnavailable()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("Core (Tctl/Tdie)", SensorValueKind.Temperature, double.NaN),
            new("Core (Tdie)", SensorValueKind.Temperature, -1),
            new("Core (Tctl)", SensorValueKind.Temperature, null),
            new("Package", SensorValueKind.Power, 0),
            new("Core #1", SensorValueKind.Clock, double.PositiveInfinity),
            new("Cores (Average)", SensorValueKind.Clock, 5000),
            new("Core #1 (Effective)", SensorValueKind.Clock, 4000)]);

        Assert.Null(reading.TemperatureC);
        Assert.Null(reading.PowerWatts);
        Assert.Null(reading.FrequencyMhz);
    }

    [Fact]
    public void SelectCpu_AmdAliases_DoNotOverrideExistingPackageAndHybridPriority()
    {
        var reading = LibreSensorSelector.SelectCpu([
            new("CPU Package", SensorValueKind.Temperature, 60),
            new("Core (Tctl/Tdie)", SensorValueKind.Temperature, 80),
            new("CPU Package", SensorValueKind.Power, 25),
            new("Package", SensorValueKind.Power, 45),
            new("P-Core #1", SensorValueKind.Clock, 5000),
            new("E-Core #1", SensorValueKind.Clock, 2000),
            new("Core #1", SensorValueKind.Clock, 6000)]);

        Assert.Equal(60, reading.TemperatureC);
        Assert.Equal(25, reading.PowerWatts);
        Assert.Null(reading.FrequencyMhz);
        Assert.Equal(5000, reading.PerformanceCoreFrequencyMhz);
        Assert.Equal(2000, reading.EfficiencyCoreFrequencyMhz);
    }

    [Fact]
    public void SelectGpu_UsesCoreMetricsAndReturnsNullForUnavailablePower()
    {
        SensorDescriptor[] sensors =
        [
            new("GPU Core", SensorValueKind.Load, 12),
            new("GPU Core", SensorValueKind.Temperature, 45),
            new("GPU Memory", SensorValueKind.Clock, 1750),
            new("GPU Core", SensorValueKind.Clock, 697)
        ];

        var reading = LibreSensorSelector.SelectGpu(sensors);

        Assert.Equal(12, reading.UsagePercent);
        Assert.Equal(45, reading.TemperatureC);
        Assert.Null(reading.PowerWatts);
        Assert.Equal(697, reading.FrequencyMhz);
        Assert.Null(reading.VoltageV);
    }

    [Fact]
    public void SelectGpu_ReadsTheCoreVoltageUnderNvidiaAndAmdNamesButNotTheMemoryRail()
    {
        Assert.Equal(0.885, LibreSensorSelector.SelectGpu([new("GPU Core Voltage", SensorValueKind.Voltage, 0.885)]).VoltageV);
        var amd = LibreSensorSelector.SelectGpu(
        [
            new("GPU Memory", SensorValueKind.Voltage, 1.35),
            new("GPU Core", SensorValueKind.Voltage, 0.95)
        ]);
        Assert.Equal(0.95, amd.VoltageV);
        Assert.Null(LibreSensorSelector.SelectGpu([new("GPU Memory", SensorValueKind.Voltage, 1.35)]).VoltageV);
    }

    [Fact]
    public void SelectGpu_UsesDedicatedMemoryTotalAndIgnoresSharedMemoryCapacity()
    {
        SensorDescriptor[] sensors =
        [
            new("GPU Memory Total", SensorValueKind.Memory, 24463),
            new("D3D Shared Memory Total", SensorValueKind.Memory, 37044)
        ];

        var reading = LibreSensorSelector.SelectGpu(sensors);

        Assert.Equal(24463, reading.DedicatedMemoryMegabytes);
    }

    [Fact]
    public void SelectGpu_FallsBackToD3D3DLoadAndRejectsZeroPower()
    {
        SensorDescriptor[] sensors =
        [
            new("D3D 3D", SensorValueKind.Load, 29.8),
            new("GPU Power", SensorValueKind.Power, 0),
            new("GPU Core", SensorValueKind.Clock, 650)
        ];

        var reading = LibreSensorSelector.SelectGpu(sensors);

        Assert.Equal(29.8, reading.UsagePercent);
        Assert.Null(reading.PowerWatts);
        Assert.Equal(650, reading.FrequencyMhz);
    }

    [Fact]
    public void SelectCpu_RejectsZeroPackagePower()
    {
        var reading = LibreSensorSelector.SelectCpu(
            [new("CPU Package", SensorValueKind.Power, 0)]);

        Assert.Null(reading.PowerWatts);
    }

    [Fact]
    public void SelectCpu_DoesNotGuessFromUnrelatedSensors()
    {
        SensorDescriptor[] sensors =
        [
            new("Memory", SensorValueKind.Load, 50),
            new("VRM", SensorValueKind.Temperature, 70),
            new("Bus Speed", SensorValueKind.Clock, 100)
        ];

        var reading = LibreSensorSelector.SelectCpu(sensors);

        Assert.Null(reading.UsagePercent);
        Assert.Null(reading.TemperatureC);
        Assert.Null(reading.PowerWatts);
        Assert.Null(reading.FrequencyMhz);
    }
}
