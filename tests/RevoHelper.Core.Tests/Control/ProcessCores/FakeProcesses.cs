using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Core.Tests.Control.ProcessCores;

/// <summary>A made-up table of processes on 24 logical processors. Children take over their parent's cores, as on Windows.</summary>
internal sealed class FakeProcesses : IProcessCoreApi
{
    public const ulong Everything = 0xFFFFFF;

    public sealed class Fake(ProcessEntry entry, ulong cores)
    {
        public ProcessEntry Entry { get; } = entry;
        public ulong Cores { get; set; } = cores;
        public bool Protected { get; set; }
        /// <summary>What it has cannot be read back after a change.</summary>
        public bool AnswersNothing { get; set; }
        /// <summary>What happens right after a change, before it is read back.</summary>
        public Action<Fake>? AfterWrite { get; set; }
        public int Writes { get; set; }
    }

    private readonly List<Fake> running = [];
    public long Now { get; set; } = 1000;
    public ulong AllCores { get; init; } = Everything;
    public int Lists { get; private set; }
    /// <summary>Windows does not tell what is running.</summary>
    public bool Silent { get; set; }

    public Fake Start(string program, Fake? parent = null, ulong? cores = null, int? id = null, bool partOfWindows = false)
    {
        Now += 10;
        var process = new Fake(new(new(id ?? 100 + running.Count * 4 + (int)Now, Now), parent?.Entry.Instance.Id ?? 1, program,
            Path: (partOfWindows ? @"C:\Windows\System32\" : @"C:\Apps\") + program, IsPartOfWindows: partOfWindows), cores ?? parent?.Cores ?? AllCores);
        running.Add(process);
        return process;
    }

    public void End(Fake process)
    {
        Now += 10;
        running.Remove(process);
    }

    public IReadOnlyList<ProcessEntry> List()
    {
        Lists++;
        return Silent ? [] : [.. running.Select(process => process.Entry)];
    }

    public CoreChange Read(ProcessInstance process) =>
        Find(process) is { } found ? new(CoreAccess.Done, found.Cores, found.Cores) : new(CoreAccess.Gone);

    public CoreChange Set(ProcessInstance process, ulong cores, ulong? onlyFrom = null)
    {
        Now++;
        if (Find(process) is not { } found) return new(CoreAccess.Gone);
        var before = found.Cores;
        if (before == cores || (onlyFrom is { } expected && before != expected)) return new(CoreAccess.Done, before, before);
        if (found.Protected || found.Entry.IsPartOfWindows) return new(CoreAccess.Refused, before, before);
        found.Cores = cores;
        found.Writes++;
        found.AfterWrite?.Invoke(found);
        return new(CoreAccess.Done, before, found.AnswersNothing ? 0 : found.Cores);
    }

    private Fake? Find(ProcessInstance process) => running.FirstOrDefault(entry => entry.Entry.Instance == process);
}
