using RevoHelper.App.Settings;

namespace RevoHelper.App.Tests.ProcessCores;

public sealed class ProcessCoreSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "RevoHelper.Cores." + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(directory, "core-assignments.json");
    private ProcessCoreSettingsStore Store => new(FilePath);

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }

    [Fact]
    public void WithoutAFile_ItIsSwitchedOnAndEmpty()
    {
        var settings = Store.Load();
        Assert.True(settings.Enabled);
        Assert.Empty(settings.Assignments!);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void SaveAndLoad_KeepEverything_AndTheProcessorsReadable()
    {
        Store.Save(new(false, [new("msedge.exe", [2, 3, 63], "Microsoft Edge", @"C:\Edge\msedge.exe")]));

        var loaded = Store.Load();
        Assert.False(loaded.Enabled);
        var assignment = Assert.Single(loaded.Assignments!);
        Assert.Equal(("msedge.exe", "Microsoft Edge", @"C:\Edge\msedge.exe"), (assignment.Program, assignment.DisplayName, assignment.Path));
        Assert.Equal([2, 3, 63], assignment.Processors);
        Assert.Equal(0x800000000000000CUL, assignment.Cores);
        var text = File.ReadAllText(FilePath);
        Assert.Contains("63", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cores", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_LeavesOutWhatCannotBeUsed()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, """
            { "Enabled": true, "Assignments": [
              { "Program": "one.exe", "Processors": [3, 1, 1, 64, -2] },
              { "Program": "ONE.EXE", "Processors": [5] },
              { "Program": "", "Processors": [1] },
              { "Program": "C:\\folder\\two.exe", "Processors": [1] },
              { "Program": "three.exe", "Processors": [] },
              { "Program": "four.exe" },
              null
            ] }
            """);
        var assignment = Assert.Single(Store.Load().Assignments!);
        Assert.Equal("one.exe", assignment.Program);
        Assert.Equal([1, 3], assignment.Processors);
    }

    [Fact]
    public void EvenThousandsOfAssignments_AreReadAgain()
    {
        var many = Enumerable.Range(0, 5000).Select(number => new ProcessCoreAssignment($"program{number}.exe", [0, 1, 2, 3], $"Program {number}",
            @"C:\Program Files\" + new string('x', 200) + $@"\program{number}.exe"));
        Store.Save(new(false, [.. many]));

        var loaded = Store.Load();

        Assert.Equal((false, 5000), (loaded.Enabled, loaded.Assignments!.Length));
        Assert.True(new FileInfo(FilePath).Length > 1024 * 1024);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    public void ABrokenFile_FallsBackToTheOneBefore_AndIsNotTouchedByReading(string content)
    {
        Store.Save(new(true, [new("first.exe", [1])]));
        Store.Save(new(true, [new("second.exe", [2])]));
        File.WriteAllText(FilePath, content);

        Assert.Equal("first.exe", Assert.Single(Store.Load().Assignments!).Program);
        Assert.Equal(content, File.ReadAllText(FilePath));

        // Saving does not put the broken file in the good one's place.
        Store.Save(new(true, [new("third.exe", [3])]));
        File.WriteAllText(FilePath, content);
        Assert.Equal("first.exe", Assert.Single(Store.Load().Assignments!).Program);
    }
}
