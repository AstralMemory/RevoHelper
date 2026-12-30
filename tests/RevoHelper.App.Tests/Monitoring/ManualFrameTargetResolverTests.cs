using RevoHelper.App.Monitoring;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class ManualFrameTargetResolverTests
{
    private static readonly DateTimeOffset Started = new(2026, 10, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Resolver_OnlyProbesExplicitExeName_AndChecksFullPath()
    {
        var probe = new FakeProbe([
            new(100, Started, @"D:\Other\javaw.exe"),
            new(101, Started.AddMinutes(1), @"C:\Games\Minecraft\javaw.exe")]);

        var target = new WindowsManualFrameTargetResolver(probe).FindRunning(@"C:\Games\Minecraft\javaw.exe");

        Assert.Equal(new[] { "javaw" }, probe.RequestedNames);
        Assert.Equal(101, target!.ProcessId);
        Assert.Equal(Started.AddMinutes(1), target.StartedAtUtc);
        Assert.Equal("javaw", target.ProcessName);
        Assert.Equal("javaw.exe", target.DisplayName);
    }

    [Theory]
    [InlineData("ra3_demo.game")]
    [InlineData("client.Win64.BIN")]
    public void SavedGameImage_KeepsSuffixAndRequiresExactPath(string image)
    {
        var path = @"C:\Games\" + image;
        var probe = new FakeProbe([
            new(100, Started, path),
            new(101, Started.AddMinutes(1), @"D:\Other\" + image)]);

        var target = new WindowsManualFrameTargetResolver(probe).FindRunning(path);

        Assert.Equal(new[] { image }, probe.RequestedNames);
        Assert.Equal(100, target!.ProcessId);
        Assert.Equal(image, target.ProcessName);
        Assert.Equal(image, target.DisplayName);
    }

    [Fact]
    public void ChosenWindow_ReadsOnlyThatInstance_AndReturnsTheImagePath()
    {
        var probe = new FakeProbe([new(100, Started, @"C:\Games\folder\..\ra3_demo.game")]);
        var path = new WindowsManualFrameTargetResolver(probe).GetWindowExecutablePath(
            new(100, Started, "ra3_demo.game", "A window title"));

        Assert.Equal(@"C:\Games\ra3_demo.game", path);
        Assert.Equal(100, probe.RequestedId);
        Assert.Equal(Started, probe.ExpectedStart);
        Assert.Empty(probe.RequestedNames);
    }

    [Fact]
    public void ChosenWindow_RejectsReusedPidMissingProcessAndInvalidImages()
    {
        ManualExecutableProcess[] candidates =
        [
            new(100, Started.AddTicks(1), @"C:\Games\ra3_demo.game"),
            new(101, Started, @"C:\Games\ra3_demo.game"),
            new(100, Started, @"C:\Games\script.bat"),
            new(100, Started, @"C:\Games\game.exe:alternate.bin")
        ];
        foreach (var candidate in candidates)
        {
            var resolver = new WindowsManualFrameTargetResolver(new FakeProbe([candidate]));
            Assert.Null(resolver.GetWindowExecutablePath(new(100, Started, "ra3_demo.game", "A window title")));
        }
        var missing = new WindowsManualFrameTargetResolver(new FakeProbe([]));
        Assert.Null(missing.GetWindowExecutablePath(new(100, Started, "ra3_demo.game", "A window title")));
    }

    [Fact]
    public void WindowsProbe_ChecksTheStartTimeOnTheTestHostsOwnHandle()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var started = new DateTimeOffset(self.StartTime.ToUniversalTime());
        var resolver = new WindowsManualFrameTargetResolver();

        Assert.Null(resolver.GetWindowExecutablePath(new(self.Id, started.AddTicks(1), self.ProcessName, "")));
        var path = resolver.GetWindowExecutablePath(new(self.Id, started, self.ProcessName, ""));
        Assert.Equal(Environment.ProcessPath, path, ignoreCase: true);
    }

    [Fact]
    public void MatchingPath_IsCaseInsensitive_AndCanonicalized()
    {
        var probe = new FakeProbe([new(101, Started, @"C:\Games\GAME.EXE")]);

        var target = new WindowsManualFrameTargetResolver(probe).FindRunning(@"c:\games\sub\..\game.exe");

        Assert.NotNull(target);
        Assert.Equal(101, target.ProcessId);
    }

    [Fact]
    public void MissingSelectedExe_ReturnsNull_InsteadOfAnotherRunningApplication()
    {
        var probe = new FakeProbe([new(100, Started, @"D:\Other\game.exe")]);

        Assert.Null(new WindowsManualFrameTargetResolver(probe).FindRunning(@"C:\Saved\game.exe"));
    }

    [Fact]
    public void SameProgramMultipleInstances_UsesNewestStartedIdentity()
    {
        var probe = new FakeProbe([
            new(100, Started, @"C:\Games\game.exe"),
            new(101, Started.AddMinutes(1), @"C:\Games\game.exe")]);

        var target = new WindowsManualFrameTargetResolver(probe).FindRunning(@"C:\Games\game.exe");

        Assert.Equal(101, target!.ProcessId);
        Assert.Equal(Started.AddMinutes(1), target.StartedAtUtc);
    }

    [Theory]
    [InlineData("game.exe")]
    [InlineData(@"C:\Games\game.bat")]
    [InlineData(@"C:\Games\*.exe")]
    public void InvalidSavedPath_DoesNotProbeOtherProcesses(string path)
    {
        var probe = new FakeProbe([]);

        Assert.Null(new WindowsManualFrameTargetResolver(probe).FindRunning(path));
        Assert.Empty(probe.RequestedNames);
    }

    private sealed class FakeProbe(IReadOnlyList<ManualExecutableProcess> candidates) : IManualExecutableProcessProbe
    {
        public List<string> RequestedNames { get; } = [];
        public int? RequestedId { get; private set; }
        public DateTimeOffset? ExpectedStart { get; private set; }

        public ManualExecutableProcess? ReadInstance(int processId, DateTimeOffset? expectedStart)
        {
            RequestedId = processId;
            ExpectedStart = expectedStart;
            return candidates.FirstOrDefault();
        }

        public IReadOnlyList<ManualExecutableProcess> FindByExecutableName(string processName)
        {
            RequestedNames.Add(processName);
            return candidates;
        }
    }
}
