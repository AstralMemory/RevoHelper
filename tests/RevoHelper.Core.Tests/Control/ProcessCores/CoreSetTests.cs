using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Core.Tests.Control.ProcessCores;

public sealed class CoreSetTests
{
    [Theory]
    [InlineData(0, 0UL)]
    [InlineData(1, 1UL)]
    [InlineData(24, 0xFFFFFFUL)]
    [InlineData(64, ulong.MaxValue)]
    [InlineData(128, ulong.MaxValue)]
    public void All_CoversEveryProcessorOfTheMachine(int processors, ulong expected) =>
        Assert.Equal(expected, CoreSet.All(processors));

    [Theory]
    [InlineData(0UL, "")]
    [InlineData(0b1UL, "0")]
    [InlineData(0xC03C03UL, "0–1, 10–13, 22–23")]
    [InlineData(0b10101UL, "0, 2, 4")]
    [InlineData(ulong.MaxValue, "0–63")]
    [InlineData(1UL << 63, "63")]
    public void Describe_JoinsNeighbors(ulong cores, string expected) => Assert.Equal(expected, CoreSet.Describe(cores));

    [Fact]
    public void MembersAndOf_AreEachOthersReverse_AndIgnoreNumbersNoMachineHas()
    {
        int[] members = [0, 1, 10, 63];
        Assert.Equal(members, CoreSet.Members(CoreSet.Of(members)));
        Assert.Equal(CoreSet.Of([5]), CoreSet.Of([-1, 5, 5, 64, int.MaxValue]));
        Assert.Equal(4, CoreSet.Count(CoreSet.Of(members)));
        Assert.False(CoreSet.Contains(ulong.MaxValue, 64));
        Assert.False(CoreSet.Contains(ulong.MaxValue, -1));
    }
}

public sealed class CoreLoadMeterTests
{
    private sealed class Times(params CoreTimes[][] readings) : ICoreTimesSource
    {
        private int next;
        public IReadOnlyList<CoreTimes> Read() => readings[Math.Min(next++, readings.Length - 1)];
    }

    [Fact]
    public void Next_ComparesTwoReadings()
    {
        var meter = new CoreLoadMeter(new Times([new(100, 1000), new(0, 1000)], [new(350, 1500), new(0, 1500)]));
        Assert.Null(meter.Next());
        Assert.Equal([50, 100], meter.Next()!);
    }

    [Fact]
    public void Next_StaysWithinItsScale_WhenTheCountsBarelyMove()
    {
        var meter = new CoreLoadMeter(new Times([new(100, 1000), new(100, 1000)], [new(130, 1020), new(100, 1000)]));
        meter.Next();
        Assert.Equal([0, 0], meter.Next()!);
    }

    [Fact]
    public void Next_StartsAnew_AfterAResetOrAnotherNumberOfProcessors()
    {
        var meter = new CoreLoadMeter(new Times([new(0, 10)], [new(0, 20), new(0, 20)], [new(0, 30), new(0, 30)], [new(0, 40), new(0, 40)]));
        meter.Next();
        Assert.Null(meter.Next());
        Assert.NotNull(meter.Next());
        meter.Reset();
        Assert.Null(meter.Next());
    }

    [Fact]
    public void Trace_KeepsTheLatest_NewestFirst()
    {
        var trace = new LoadTrace();
        for (var value = 0; value < LoadTrace.Capacity + 5; value++) trace.Add(value);
        Assert.Equal(LoadTrace.Capacity, trace.Count);
        Assert.Equal(LoadTrace.Capacity + 4, trace[0]);
        Assert.Equal(5, trace[LoadTrace.Capacity - 1]);
        trace.Clear();
        Assert.Equal(0, trace.Count);
    }
}
