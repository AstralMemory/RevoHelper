namespace RevoHelper.Core.Control.ProcessCores;

/// <summary>
/// Keeps programs on the cores their user chose, and gives the cores back. A choice belongs to a program's file name and
/// covers every process of that name, also the ones that start later.
/// <para>
/// Windows hands a process's cores on to whatever it starts. Such a program goes along with the one that started it: its
/// cores change or come back together with that one's. Nothing else without a choice of its own is ever changed.
/// </para>
/// </summary>
public sealed class ProcessCoreEngine(IProcessCoreApi api)
{
    /// <summary>A program that keeps moving itself back is left alone after this many corrections, until the user applies again.</summary>
    public const int MaximumCorrections = 5;

    /// <summary>A process that has other cores than by itself, because of a choice.</summary>
    private sealed class Hold(ProcessEntry process, string source, ulong original, ulong written)
    {
        public ProcessEntry Process { get; } = process;
        /// <summary>The program whose choice it is: its own, or the one that started it.</summary>
        public string Source { get; set; } = source;
        /// <summary>
        /// What it gets back: the last cores it had that were not chosen here, as read from Windows. For what was started
        /// with chosen cores, that is what its starter gets back.
        /// </summary>
        public ulong Original { get; set; } = original;
        /// <summary>What was written last. When it has any other cores, someone else has set them since.</summary>
        public ulong Written { get; set; } = written;
        public int Corrections { get; set; }
    }

    private readonly Lock sync = new();
    private readonly Dictionary<ProcessInstance, Hold> holds = [];
    private readonly HashSet<ProcessInstance> refused = [];
    /// <summary>What ran at the last look. Anything else is new.</summary>
    private HashSet<ProcessInstance> seen = [];
    private Dictionary<string, ulong> choices = new(StringComparer.OrdinalIgnoreCase);
    private bool released;

    /// <summary>
    /// Takes these choices in place of the earlier ones. A program without one gets back what it had, or goes along with
    /// the one that started it. It is in the result only while that is not certain for some of its processes: they did not
    /// allow it, or could not be read back. Those count as refused.
    /// </summary>
    public IReadOnlyDictionary<string, CoreOutcome> Apply(IReadOnlyDictionary<string, ulong> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        lock (sync)
        {
            choices = new(StringComparer.OrdinalIgnoreCase);
            if (!released)
                foreach (var (program, cores) in requested)
                    if ((cores & api.AllCores) is var usable and not 0) choices[program] = usable;
            // The user asked, so what was given up on is tried again.
            refused.Clear();
            foreach (var hold in holds.Values) hold.Corrections = 0;
            return Pass();
        }
    }

    /// <summary>Looks for processes that started since, and for ones that no longer have their chosen cores.</summary>
    public IReadOnlyDictionary<string, CoreOutcome> Check()
    {
        lock (sync) return Pass();
    }

    /// <summary>
    /// Gives every program its cores back, for good: an <see cref="Apply"/> still on its way does nothing more. Returns
    /// the number of processes that did not allow it.
    /// </summary>
    public int Release()
    {
        lock (sync)
        {
            released = true;
            choices = new(StringComparer.OrdinalIgnoreCase);
            refused.Clear();
            return Pass().Values.Sum(outcome => outcome.Refused);
        }
    }

    private Dictionary<string, CoreOutcome> Pass()
    {
        var outcomes = choices.Keys.ToDictionary(program => program, _ => CoreOutcome.NotRunning, StringComparer.OrdinalIgnoreCase);
        if (choices.Count == 0 && holds.Count == 0) return outcomes;
        var processes = api.List();
        // Something always runs. None at all means that Windows did not answer, not that every program has ended.
        if (processes.Count > 0) RememberInherited(processes);
        foreach (var process in processes)
            if (ChoiceOf(process) is { } cores && Place(process, cores) is { } placed) Count(process, placed);
        // The others are known, with or without the list.
        foreach (var hold in holds.Values.Where(hold => ChoiceOf(hold.Process) is null).ToArray())
            if (!Follow(hold)) Count(hold.Process, placed: false);
        return outcomes;

        void Count(ProcessEntry process, bool placed)
        {
            var count = outcomes.GetValueOrDefault(process.Program, CoreOutcome.NotRunning);
            outcomes[process.Program] = new(count.Running + 1, count.Placed + (placed ? 1 : 0),
                count.Refused + (refused.Contains(process.Instance) ? 1 : 0));
        }
    }

    private ulong? ChoiceOf(ProcessEntry process) =>
        !process.IsPartOfWindows && choices.TryGetValue(process.Program, out var cores) ? cores : null;

    /// <summary>
    /// Looks once at each new process: whether it was started by one with chosen cores and has exactly those. Done before
    /// anything is changed, and before a program that has ended is forgotten: launchers often close once a game runs.
    /// </summary>
    private void RememberInherited(IReadOnlyList<ProcessEntry> processes)
    {
        var running = new Dictionary<int, ProcessInstance>(processes.Count);
        foreach (var process in processes) running[process.Instance.Id] = process.Instance;
        var alive = running.Values.ToHashSet();
        var ended = holds.Values.Where(hold => !alive.Contains(hold.Process.Instance)).ToArray();
        if (holds.Count > 0)
            foreach (var process in processes.Where(process => !seen.Contains(process.Instance)).OrderBy(process => process.Instance.StartedAt))
                if (StarterOf(process) is { } starter && api.Read(process.Instance) is { Access: CoreAccess.Done, After: var cores } && cores == starter.Written)
                    holds[process.Instance] = new(process, starter.Source, starter.Original, cores);
        foreach (var hold in ended) holds.Remove(hold.Process.Instance);
        refused.IntersectWith(alive);
        seen = alive;

        // Windows uses process numbers again. The running process with the parent's number is the parent if it is the older
        // one of the two; if not, the parent has ended.
        Hold? StarterOf(ProcessEntry process) =>
            running.TryGetValue(process.ParentId, out var parent) && (seen.Contains(parent) || parent.StartedAt < process.Instance.StartedAt)
                ? holds.GetValueOrDefault(parent) : ended.FirstOrDefault(hold => hold.Process.Instance.Id == process.ParentId);
    }

    /// <summary>True when the process has its program's chosen cores, false when it does not, null when it has just ended.</summary>
    private bool? Place(ProcessEntry process, ulong cores)
    {
        // Asking a protected program again and again gains nothing.
        if (refused.Contains(process.Instance)) return false;
        var hold = holds.GetValueOrDefault(process.Instance);
        var change = hold is { Corrections: >= MaximumCorrections } ? api.Read(process.Instance) : api.Set(process.Instance, cores);
        if (change.Access == CoreAccess.Refused) refused.Add(process.Instance);
        if (change.Access != CoreAccess.Done) return change.Access == CoreAccess.Gone ? null : false;
        if (hold is null)
        {
            // One that had these cores by itself was not changed, so there is nothing to give back.
            if (change.Before != cores) holds[process.Instance] = new(process, process.Program, change.Before, cores);
            return change.After == cores;
        }
        // Someone else has set it since, perhaps the program itself. Then that is what it gets back.
        if (change.Before != hold.Written) hold.Original = change.Before;
        if (hold.Written != cores || !hold.Source.Equals(process.Program, StringComparison.OrdinalIgnoreCase))
            (hold.Source, hold.Written) = (process.Program, cores);
        else if (change.Before != cores) hold.Corrections++;
        return change.After == cores;
    }

    /// <summary>
    /// The process's own program has no choice, or none any more. It goes along with the choice of the one that started it,
    /// or back to what it had, but only while it still has what was written: anything else was set by someone else since.
    /// False when it could not be changed, as with a game whose protection was loaded only after it had its cores, and when
    /// the change could not be read back.
    /// </summary>
    private bool Follow(Hold hold)
    {
        // Windows' own programs keep what they have. They are only remembered, for as long as they run, for what they start.
        if (hold.Process.IsPartOfWindows) return true;
        var instance = hold.Process.Instance;
        if (refused.Contains(instance)) return false;
        var stays = choices.TryGetValue(hold.Source, out var cores);
        if (stays && cores == hold.Written) return true;
        if (!stays) cores = hold.Original;
        var change = api.Set(instance, cores, onlyFrom: hold.Written);
        var isOurs = change.Access == CoreAccess.Done && change.Before == hold.Written;
        // Also when it cannot be read back: Windows has accepted it.
        if (isOurs) hold.Written = cores;
        if (change.Access == CoreAccess.Refused || (isOurs && change.After != cores))
        {
            // Tried again when the user next applies something, and at the end.
            refused.Add(instance);
            return false;
        }
        if (!stays || !isOurs) holds.Remove(instance);
        return true;
    }
}
