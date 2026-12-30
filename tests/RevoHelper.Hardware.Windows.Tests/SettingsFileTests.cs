namespace RevoHelper.Hardware.Windows.Tests;

public sealed class SettingsFileTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("RevoHelper.SettingsFile.").FullName;
    private string Target => Path.Combine(directory, "settings.json");
    private string Finished => Target + ".tmp";

    public SettingsFileTests()
    {
        File.WriteAllText(Target, "old");
        File.WriteAllText(Finished, "new");
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public async Task Replace_WaitsForAnotherProgramThatReadsTheOldFile()
    {
        var reader = new FileStream(Target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var closed = Task.Run(async () => { await Task.Delay(60); reader.Dispose(); });

        SettingsFile.Replace(Finished, Target);

        await closed;
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.False(File.Exists(Finished));
    }

    [Fact]
    public void Replace_GivesUpWithTheReason_WhenTheFileStaysOpen()
    {
        using (new FileStream(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(Record.Exception(() => SettingsFile.Replace(Finished, Target)) is IOException or UnauthorizedAccessException);
        Assert.Equal("old", File.ReadAllText(Target));
        Assert.Equal("new", File.ReadAllText(Finished));
    }

    [Fact]
    public void Replace_DoesNotWaitWhereWaitingCannotHelp()
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        for (var round = 0; round < 10; round++)
            Assert.Throws<FileNotFoundException>(() => SettingsFile.Replace(Finished + "missing", Target));

        // With waiting, each of them would take 0.3 seconds.
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(1.5), time.Elapsed.ToString());
        Assert.Equal("old", File.ReadAllText(Target));
    }
}
