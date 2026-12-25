using RevoHelper.Core.Monitoring;

namespace RevoHelper.Core.Tests.Monitoring;

public sealed class FrameRateAccumulatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 0, 0, 0, TimeSpan.Zero);
    private static readonly ProcessTarget Target = new(42, Now.AddMinutes(-1), "javaw", "Minecraft");

    [Fact]
    public void PresentedFrames_ProduceMeasuredRate_NotRefreshRate()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 60, 1000d / 60);

        var snapshot = accumulator.GetSnapshot(Now);

        Assert.Equal(FrameRateStatus.Available, snapshot.Status);
        Assert.Equal(60d, snapshot.FramesPerSecond!.Value, 6);
    }

    [Fact]
    public void MultipleSwapChains_ChooseDominantChain_DoNotAddTheirRates()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 60, 1000d / 60);
        AddFrames(accumulator, 2, 30, 1000d / 30);

        Assert.Equal(60d, accumulator.GetSnapshot(Now).FramesPerSecond!.Value, 6);
    }

    [Fact]
    public void StaleFrames_DisplayUnavailable_NotLastKnownRate()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 0, 60, 1000d / 60);

        var snapshot = accumulator.GetSnapshot(Now.AddSeconds(3));

        Assert.Null(snapshot.FramesPerSecond);
        Assert.Equal(FrameRateStatus.WaitingForFrames, snapshot.Status);
    }

    [Fact]
    public void ReusedPid_ClearsSamples()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 60, 1000d / 60);

        accumulator.SetTarget(Target with { StartedAtUtc = Now });

        Assert.Null(accumulator.GetSnapshot(Now).FramesPerSecond);
    }

    [Fact]
    public void SameTargetWithChangedWindowTitle_RetainsSamples()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 60, 1000d / 60);

        accumulator.SetTarget(Target with { DisplayName = "Minecraft - changed title" });

        Assert.NotNull(accumulator.GetSnapshot(Now).FramesPerSecond);
    }

    [Fact]
    public void UnknownTargetAndMalformedIntervals_AreIgnored()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        foreach (var interval in new[] { 0d, -1, double.NaN, double.PositiveInfinity, 10001 })
        {
            accumulator.Add(new(42, 1, 1, interval), Now);
        }
        accumulator.Add(new(43, 1, 1, 10), Now);

        Assert.Null(accumulator.GetSnapshot(Now).FramesPerSecond);
    }

    [Fact]
    public void OutOfOrderOrDuplicateFrames_DoNotDistortAverage()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        accumulator.Add(new(42, 1, 1, 10), Now);
        accumulator.Add(new(42, 1, 1.01, 10), Now);
        accumulator.Add(new(42, 1, 1.01, 100), Now);
        accumulator.Add(new(42, 1, .5, 100), Now);

        Assert.Equal(100d, accumulator.GetSnapshot(Now).FramesPerSecond);
    }

    [Fact]
    public void RollingWindow_DiscardsOldIntervals()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        for (var index = 0; index < 60; index++) accumulator.Add(new(42, 1, index / 60d, 1000d / 60), Now);
        for (var index = 0; index < 100; index++) accumulator.Add(new(42, 1, 2 + index / 100d, 10), Now);

        Assert.Equal(100d, accumulator.GetSnapshot(Now).FramesPerSecond!.Value, 6);
    }

    [Fact]
    public void ClearTarget_DoesNotRetainPreviousFps()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 60, 1000d / 60);
        accumulator.SetTarget(null);

        Assert.Null(accumulator.GetSnapshot(Now).FramesPerSecond);
        Assert.Equal(FrameRateStatus.NoTarget, accumulator.GetSnapshot(Now).Status);
    }

    [Fact]
    public void SteadyFrames_OnePercentLowEqualsTheRate()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 600, 1000d / 60);

        var snapshot = accumulator.GetSnapshot(Now);

        Assert.Equal(60d, snapshot.OnePercentLowFramesPerSecond!.Value, 6);
    }

    [Fact]
    public void OnePercentLow_AveragesTheSlowestHundredthOfFrames()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        // 400 frames: every hundredth takes 50 ms, the rest 10 ms. The slowest 1% (4 frames) are the 50 ms ones.
        for (var index = 0; index < 400; index++)
        {
            var interval = index % 100 == 99 ? 50d : 10d;
            time += interval / 1000;
            accumulator.Add(new(42, 1, time, interval), Now);
        }

        var snapshot = accumulator.GetSnapshot(Now);

        Assert.Equal(20d, snapshot.OnePercentLowFramesPerSecond!.Value, 6);
        Assert.True(snapshot.FramesPerSecond > snapshot.OnePercentLowFramesPerSecond);
    }

    [Fact]
    public void OnePercentLow_ForgetsFramesOlderThanItsWindow()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        for (var index = 0; index < 100; index++) accumulator.Add(new(42, 1, time += 0.05, 50), Now);
        for (var index = 0; index < 1100; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);

        Assert.Equal(100d, accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond!.Value, 6);
    }

    [Fact]
    public void PauseLongerThanTwoSeconds_StartsTheLowAgain_InsteadOfShowingItAsAStutter()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        for (var index = 0; index < 200; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);
        accumulator.Add(new(42, 1, time += 3, 3000), Now);
        for (var index = 0; index < 100; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);
        Assert.Null(accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond);   // counting again from the pause
        for (var index = 0; index < 200; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);

        Assert.Equal(100d, accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond!.Value, 6);
    }

    [Fact]
    public void OneLongFrameUnderTwoSeconds_CountsAsAStutter()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        for (var index = 0; index < 199; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);
        accumulator.Add(new(42, 1, time += 0.5, 500), Now);
        for (var index = 0; index < 100; index++) accumulator.Add(new(42, 1, time += 0.01, 10), Now);

        // 300 frames keep the slowest 3: 500, 10 and 10 ms.
        Assert.Equal(3000d / 520, accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond!.Value, 6);
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(201, true)]
    public void TheLowWaitsUntilItsSlowestOnePercentHoldsThreeFrames(int frames, bool shown)
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        for (var index = 0; index < frames; index++) accumulator.Add(new(42, 1, time += 0.01, index == 0 ? 90 : 10), Now);

        var low = accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond;

        Assert.Equal(shown, low is not null);
        if (shown) Assert.Equal(3000d / 110, low!.Value, 6);
    }

    [Fact]
    public void FewFrames_ShowTheRateButNoLowYet()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        AddFrames(accumulator, 1, 5, 1000d / 60);

        var snapshot = accumulator.GetSnapshot(Now);

        Assert.NotNull(snapshot.FramesPerSecond);
        Assert.Null(snapshot.OnePercentLowFramesPerSecond);
    }

    [Fact]
    public void VeryHighFrameRates_KeepTheLowWindowBounded()
    {
        var accumulator = new FrameRateAccumulator();
        accumulator.SetTarget(Target);
        var time = 0d;
        // 2 ms frames for 10 s is 5000 frames; only the newest 4096 are kept, and the early 20 ms ones fall out.
        for (var index = 0; index < 100; index++) accumulator.Add(new(42, 1, time += 0.02, 20), Now);
        for (var index = 0; index < 5000; index++) accumulator.Add(new(42, 1, time += 0.002, 2), Now);

        Assert.Equal(500d, accumulator.GetSnapshot(Now).OnePercentLowFramesPerSecond!.Value, 6);
    }

    private static void AddFrames(FrameRateAccumulator accumulator, ulong chain, int count, double interval)
    {
        for (var index = 0; index < count; index++)
        {
            accumulator.Add(new(42, chain, index * interval / 1000, interval), Now);
        }
    }
}
