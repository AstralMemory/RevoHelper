using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.Core.Tests.Telemetry;

public sealed class IdleWatchTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DeviceTelemetry QuietCpu = new(DeviceKind.Cpu, "CPU", 6, 45, 14, 2600);
    // This laptop's own numbers behind an idle desktop: a high usage at a very low clock.
    private static readonly DeviceTelemetry QuietGpu = new(DeviceKind.DiscreteGpu, "RTX 5090", 31, 43, 18, 442);

    private static HardwareTelemetrySnapshot At(double second, params DeviceTelemetry[] devices) => new(Start.AddSeconds(second), devices);
    private static readonly DeviceTelemetry[] Quiet = [QuietCpu, QuietGpu];
    private static readonly DeviceTelemetry[] Loaded = [QuietCpu with { UsagePercent = 60, PowerWatts = 110 }, QuietGpu];

    [Fact]
    public void FiveQuietMinutes_AreIdle_AndNotASecondEarlier()
    {
        var watch = new IdleWatch();
        for (var second = 0; second < 300; second++) Assert.False(watch.Add(At(second, Quiet)).IsIdle, $"Idle after {second} s.");

        var reading = watch.Add(At(300, Quiet));

        Assert.Equal(new(TimeSpan.FromMinutes(5), 100, true), reading);
        Assert.True(watch.Add(At(301, Quiet)).IsIdle);
        Assert.Equal(TimeSpan.FromMinutes(5), watch.Add(At(302, Quiet)).Observed);
    }

    [Theory]
    [InlineData(29, true)]
    [InlineData(45, false)]
    public void ShortBursts_AreAllowed_UpToATenthOfTheTime(int loadedSeconds, bool idle)
    {
        var watch = new IdleWatch();
        IdleReading reading = new(default, 0, false);
        for (var second = 0; second <= 300; second++) reading = watch.Add(At(second, second is >= 100 && second < 100 + loadedSeconds ? Loaded : Quiet));

        Assert.Equal(idle, reading.IsIdle);
        Assert.Equal((301 - loadedSeconds) * 100 / 301, reading.IdlePercent);
    }

    [Fact]
    public void ALoadRightNow_IsNeverIdle()
    {
        var watch = new IdleWatch();
        for (var second = 0; second <= 400; second++) watch.Add(At(second, Quiet));

        Assert.False(watch.Add(At(401, Loaded)).IsIdle);
        Assert.True(watch.Add(At(402, Quiet)).IsIdle);
    }

    [Fact]
    public void AfterALongLoad_TheMachineIsIdleOnceItsLastFiveMinutesWere()
    {
        var watch = new IdleWatch();
        for (var second = 0; second < 1200; second++) Assert.False(watch.Add(At(second, Loaded)).IsIdle);
        var idleAt = Enumerable.Range(1200, 400).First(second => watch.Add(At(second, Quiet)).IsIdle);

        // Nine tenths of the period: 270 of its 300 seconds.
        Assert.InRange(idleAt - 1200, 268, 274);
    }

    [Theory]
    [InlineData(12)]     // The machine slept, or the sensors were gone.
    [InlineData(3600)]
    [InlineData(-30)]    // The clock was set back.
    public void AGapInTheSamples_StartsOver(double jump)
    {
        var watch = new IdleWatch();
        for (var second = 0; second <= 299; second++) watch.Add(At(second, Quiet));

        var reading = watch.Add(At(299 + jump, Quiet));

        Assert.False(reading.IsIdle);
        Assert.Equal(TimeSpan.Zero, reading.Observed);
    }

    [Fact]
    public void SlowSamples_StillCount()
    {
        var watch = new IdleWatch();
        IdleReading reading = new(default, 0, false);
        for (var second = 0; second <= 304; second += 8) reading = watch.Add(At(second, Quiet));

        Assert.True(reading.IsIdle);
    }

    public static TheoryData<string, DeviceTelemetry[], bool> Machines => new()
    {
        { "a desktop with nothing to do", [QuietCpu, QuietGpu], true },
        { "background programs below the limit", [QuietCpu with { UsagePercent = 14.9, PowerWatts = 34 }, QuietGpu], true },
        { "work on the processor", [QuietCpu with { UsagePercent = 15 }, QuietGpu], false },
        { "one busy core at a high clock", [QuietCpu with { UsagePercent = 5, PowerWatts = 38 }, QuietGpu], false },
        { "a processor without a power reading", [QuietCpu with { PowerWatts = null }, QuietGpu], true },
        { "a processor without a usage reading", [QuietCpu with { UsagePercent = null }, QuietGpu], false },
        { "a usage that is no number", [QuietCpu with { UsagePercent = double.NaN }, QuietGpu], false },
        { "no processor at all", [QuietGpu], false },
        { "a game that needs little of the processor", [QuietCpu with { UsagePercent = 8 }, QuietGpu with { UsagePercent = 70, PowerWatts = 95, FrequencyMhz = 1900 }], false },
        { "a graphics card switched off", [QuietCpu, new(DeviceKind.DiscreteGpu, "RTX 5090", null, null, null, null, Asleep: true)], true },
        { "a graphics card in full use under a low power limit", [QuietCpu, QuietGpu with { UsagePercent = 97, PowerWatts = 30 }], false },
        { "a desktop on a graphics card that draws more when idle", [QuietCpu, QuietGpu with { UsagePercent = 45, PowerWatts = 28 }], true },
        { "a graphics card without a power reading, busy", [QuietCpu, QuietGpu with { UsagePercent = 88, PowerWatts = null }], false },
        { "a game on integrated graphics", [QuietCpu with { PowerWatts = 24 }, new(DeviceKind.IntegratedGpu, "Radeon 780M", 92, 60, 12, 2600)], false },
        { "a desktop on integrated graphics", [QuietCpu, new(DeviceKind.IntegratedGpu, "Intel Graphics", 12, 45, 1, 550)], true }
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public void WhatCountsAsALoad(string machine, DeviceTelemetry[] devices, bool idle)
    {
        var watch = new IdleWatch();
        IdleReading reading = new(default, 0, false);
        for (var second = 0; second <= 300; second++) reading = watch.Add(At(second, devices));

        Assert.True(idle == reading.IsIdle, machine);
    }
}
