using System.Text.RegularExpressions;
using RevoHelper.App.Lifecycle;

namespace RevoHelper.App.Tests.Lifecycle;

public sealed class MemoryDiagnosticsTests
{
    // S13: each process reports its own memory, because Windows does not let an unelevated process read
    // RevoHelper's. Figures only, in MiB; nothing else of the process. The private working set needs
    // PROCESS_MEMORY_COUNTERS_EX2, which older Windows builds do not fill: then it is ?, the rest still shows.
    [Fact]
    public void Describe_GivesThisProcesssMemoryInMiB()
    {
        GC.Collect(0);
        var line = MemoryDiagnostics.Describe();

        Assert.Matches(new Regex(
            @"^private-ws=(\d+\.\d|\?) commit=\d+\.\d ws=\d+\.\d gc-heap=\d+\.\d gc-committed=\d+\.\d " +
            @"gen0-before=\d+\.\d allocated=\d+\.\d gcs=\d+/\d+/\d+$"), line);
    }

    [Fact]
    public void Waits_AreTwoAndFifteenMinutesAfterStart_ThenHourly() =>
        Assert.Equal(
            [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(13), TimeSpan.FromHours(1), TimeSpan.FromHours(1)],
            MemoryDiagnostics.Waits().Take(4).ToArray());
}
