using System.Diagnostics;
using RevoHelper.Core.Control.ProcessCores;
using RevoHelper.Hardware.Windows.ProcessCores;

namespace RevoHelper.Hardware.Windows.Tests.ProcessCores;

/// <summary>Changes only a process these tests start themselves; every other process is only read.</summary>
public sealed class WindowsProcessCoreApiTests : IDisposable
{
    private readonly WindowsProcessCoreApi api = new();
    private readonly string directory = Directory.CreateTempSubdirectory("RevoHelper.Cores.").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void SetAndRead_WorkOnAProcessOfOurOwn_AndNoticeItsEnd()
    {
        using var process = StartIdleProcess();
        try
        {
            var instance = InstanceOf(process);
            var all = api.AllCores;
            var one = all & (~all + 1);

            Assert.Equal(new CoreChange(CoreAccess.Done, all, all), api.Read(instance));
            Assert.Equal(new CoreChange(CoreAccess.Done, all, one), api.Set(instance, one));
            process.Refresh();
            Assert.Equal((long)one, process.ProcessorAffinity.ToInt64());
            Assert.Equal(new CoreChange(CoreAccess.Done, one, one), api.Set(instance, all, onlyFrom: all & ~one));
            Assert.Equal(new CoreChange(CoreAccess.Done, one, all), api.Set(instance, all, onlyFrom: one));

            // The same number, but another run.
            Assert.Equal(CoreAccess.Gone, api.Set(instance with { StartedAt = instance.StartedAt - 1 }, one).Access);
            Assert.Equal(all, api.Read(instance).After);

            process.Kill();
            process.WaitForExit();
            Assert.Equal(CoreAccess.Gone, api.Read(instance).Access);
        }
        finally { End(process); }
    }

    [Fact]
    public void Set_NeverChangesAProgramOfWindowsItself()
    {
        using var process = StartIdleProcess(ofWindows: true);
        try
        {
            var all = api.AllCores;
            Assert.Equal(new CoreChange(CoreAccess.Refused, all, all), api.Set(InstanceOf(process), all & (~all + 1)));
            process.Refresh();
            Assert.Equal((long)all, process.ProcessorAffinity.ToInt64());
        }
        finally { End(process); }
    }

    [Fact]
    public void Set_TellsWhenWindowsRefuses()
    {
        using var process = StartIdleProcess();
        try
        {
            // A processor this machine does not have.
            if (api.AllCores == ulong.MaxValue) return;
            var change = api.Set(InstanceOf(process), 1UL << 63);
            Assert.Equal(CoreAccess.Refused, change.Access);
            Assert.Equal(api.AllCores, api.Read(InstanceOf(process)).After);
        }
        finally { End(process); }
    }

    [Fact]
    public void List_HoldsThisSessionsPrograms_WithoutUsAndWhatWeRun()
    {
        using var child = StartIdleProcess();
        try
        {
            var processes = WindowsProcessTable.Read(Process.GetCurrentProcess().SessionId, new Dictionary<ProcessInstance, ProcessEntry>());
            var own = Assert.Single(processes, process => process.Instance.Id == Environment.ProcessId);
            Assert.Equal(Path.GetFileName(Environment.ProcessPath), own.Program, ignoreCase: true);
            Assert.True(own.ProcessorTime > 0);
            var ours = Assert.Single(processes, process => process.Instance == InstanceOf(child));
            Assert.Equal((IdleProgram, Environment.ProcessId), (ours.Program, ours.ParentId));
            Assert.Equal(processes.Count, processes.Select(process => process.Instance).Distinct().Count());

            var listed = api.List();
            Assert.DoesNotContain(listed, process => process.Instance.Id == Environment.ProcessId || process.ParentId == Environment.ProcessId);
            Assert.DoesNotContain(listed, process => process.Instance.Id <= 4);
            // Every desktop has its Explorer, and the program that runs these tests lies elsewhere.
            Assert.All(listed.Where(process => process.Path is not null), process => Assert.Equal(process.Program, Path.GetFileName(process.Path), ignoreCase: true));
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";
            Assert.All(listed, process => Assert.Equal(process.Path?.StartsWith(windows, StringComparison.OrdinalIgnoreCase) == true, process.IsPartOfWindows));
            // What was read once is used again.
            var again = api.List();
            var known = again.Where(process => process.Path is not null).Join(listed, process => process.Instance, process => process.Instance, (now, before) => (now, before)).ToArray();
            Assert.NotEmpty(known);
            Assert.All(known, pair => Assert.Same(pair.before.Program, pair.now.Program));
        }
        finally { End(child); }
    }

    [Fact]
    public void CoreTimes_HaveOneEntryForEachProcessor_AndGrow()
    {
        var source = new WindowsCoreTimesSource();
        var first = source.Read();
        Assert.Equal(CoreSet.Count(api.AllCores), first.Count);
        Thread.Sleep(60);
        var second = source.Read();
        Assert.All(first.Zip(second), pair => Assert.True(pair.Second.Total > pair.First.Total && pair.Second.Idle >= pair.First.Idle));
        Assert.All(second, core => Assert.True(core.Idle <= core.Total));
    }

    [Fact]
    public void AProgramWithoutAWindow_IsNotAmongTheOwnersOfOpenOnes()
    {
        using var process = StartIdleProcess();
        try { Assert.DoesNotContain(process.Id, WindowsOpenWindows.Owners()); }
        finally { End(process); }
    }

    private static ProcessInstance InstanceOf(Process process) => new(process.Id, process.StartTime.ToFileTimeUtc());

    private const string IdleProgram = "RevoHelperTestPing.exe";

    private Process StartIdleProcess(bool ofWindows = false)
    {
        var file = Path.Combine(Environment.SystemDirectory, "ping.exe");
        if (!ofWindows) File.Copy(file, file = Path.Combine(directory, IdleProgram));
        return Process.Start(new ProcessStartInfo(file, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
    }

    private static void End(Process process)
    {
        if (!process.HasExited) process.Kill();
        process.WaitForExit();
    }
}
