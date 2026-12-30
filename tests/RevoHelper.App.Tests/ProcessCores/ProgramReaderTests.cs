using RevoHelper.App.ProcessCores;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.Tests.ProcessCores;

public sealed class ProgramReaderTests
{
    private sealed class Table : IProcessCoreApi
    {
        public List<(ProcessEntry Process, CoreChange Cores)> Processes { get; } = [];
        public ulong AllCores => 0xF;
        public IReadOnlyList<ProcessEntry> List() => [.. Processes.Select(entry => entry.Process)];
        public CoreChange Read(ProcessInstance process) => Processes.First(entry => entry.Process.Instance == process).Cores;
        public CoreChange Set(ProcessInstance process, ulong cores, ulong? onlyFrom = null) => throw new InvalidOperationException("Reading must not write.");

        public void Add(int id, string program, ulong cores = 0xF, long time = 0, CoreAccess access = CoreAccess.Done, bool partOfWindows = false) => Processes.Add(
            (new(new(id, id), 0, program, time, @"C:\Apps\" + program, partOfWindows), access == CoreAccess.Done ? new(access, cores, cores) : new(access)));
    }

    private readonly Table table = new();
    private readonly HashSet<int> windows = [];
    private readonly List<string> described = [];
    private long now = 1;

    private ProgramReader CreateReader() => new(table, () => windows,
        path => { described.Add(path); return path.Contains("edge") ? " Microsoft Edge " : path.Contains("long") ? new string('x', 80) : ""; }, () => now);

    [Fact]
    public void Read_PutsTheProcessesOfAProgramTogether()
    {
        table.Add(1, "edge.exe");
        table.Add(2, "EDGE.exe");
        table.Add(3, "long.exe", cores: 0x3);
        windows.Add(2);

        var programs = CreateReader().Read();

        Assert.Equal(["edge.exe", "long.exe"], programs.Select(program => program.Program));
        var edge = programs[0];
        Assert.Equal(("Microsoft Edge", @"C:\Apps\edge.exe", 2, 0xFUL, true), (edge.DisplayName, edge.Path, edge.Processes, edge.Cores, edge.HasWindow));
        // A description that is no name, and a program without a window.
        Assert.Equal(("long", 0x3UL, false), (programs[1].DisplayName, programs[1].Cores, programs[1].HasWindow));
        Assert.All(programs, program => Assert.Null(program.Load));
    }

    [Fact]
    public void Read_LeavesOutWindowsItself_AndWhatCannotBeRead()
    {
        table.Add(1, "taskhostw.exe", partOfWindows: true);
        table.Add(2, "app.exe");
        table.Add(3, "app.exe", partOfWindows: true);
        table.Add(4, "guarded.exe", access: CoreAccess.Refused);
        table.Add(5, "ended.exe", access: CoreAccess.Gone);

        var program = Assert.Single(CreateReader().Read());

        Assert.Equal(("app.exe", 1), (program.Program, program.Processes));
    }

    [Fact]
    public void Cores_AreNotTold_WhenTheProcessesDiffer()
    {
        table.Add(1, "app.exe", cores: 0xF);
        table.Add(2, "app.exe", cores: 0x1);
        table.Add(3, "app.exe", cores: 0xF);
        Assert.Null(Assert.Single(CreateReader().Read()).Cores);
    }

    [Fact]
    public void Load_IsTheShareOfTheWholeProcessor_SinceTheLastLook()
    {
        table.Add(1, "app.exe", time: 5000);
        table.Add(2, "app.exe", time: 100);
        var reader = CreateReader();
        reader.Read();

        // One second on four processors is four seconds of work; the program did half a second of it and 0.3 in another process.
        table.Processes.Clear();
        table.Add(1, "app.exe", time: 5000 + 5_000_000);
        table.Add(2, "app.exe", time: 100 + 3_000_000);
        table.Add(3, "app.exe", time: 9_000_000);
        now += 10_000_000;
        Assert.Equal(20, Assert.Single(reader.Read()).Load!.Value, 6);

        // Names and files are looked up once.
        Assert.Single(described);
        reader.Reset();
        Assert.Null(Assert.Single(reader.Read()).Load);
    }
}
