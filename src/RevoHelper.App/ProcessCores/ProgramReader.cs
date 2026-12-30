using System.Diagnostics;
using System.IO;
using RevoHelper.Core.Control.ProcessCores;
using RevoHelper.Hardware.Windows.ProcessCores;

namespace RevoHelper.App.ProcessCores;

/// <summary>All running processes of one program.</summary>
/// <param name="Load">Its share of the whole processor since the last look, in percent; null at the first look.</param>
/// <param name="Cores">What its processes may use; null when they differ.</param>
/// <param name="HasWindow">It is open on the desktop, rather than only in the background.</param>
public sealed record ProgramFacts(string Program, string DisplayName, string? Path, int Processes, double? Load, ulong? Cores, bool HasWindow);

/// <summary>
/// Finds the programs a user may want to place: all but Windows' own, which are never changed. Not safe for two callers
/// at once.
/// </summary>
public sealed class ProgramReader(IProcessCoreApi api, Func<IReadOnlySet<int>>? windowOwners = null, Func<string, string?>? describe = null, Func<long>? clock = null)
{
    private readonly Func<IReadOnlySet<int>> windowOwners = windowOwners ?? WindowsOpenWindows.Owners;
    private readonly Func<string, string?> describe = describe ?? Describe;
    private readonly Func<long> clock = clock ?? (() => Stopwatch.GetElapsedTime(0).Ticks);
    private readonly Dictionary<string, string> displayNames = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<ProcessInstance, long> previous = [];
    private long previousAt;

    public IReadOnlyList<ProgramFacts> Read()
    {
        var owners = windowOwners();
        var at = clock();
        var seen = new Dictionary<ProcessInstance, long>();
        var programs = new Dictionary<string, (string? Path, int Processes, long Time, ulong? Cores, bool HasWindow)>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var process in api.List())
        {
            seen[process.Instance] = process.ProcessorTime;
            // What cannot even be read cannot be placed.
            if (process.IsPartOfWindows || api.Read(process.Instance) is not { Access: CoreAccess.Done, After: var cores }) continue;
            var time = previous.TryGetValue(process.Instance, out var before) ? Math.Max(0, process.ProcessorTime - before) : 0;
            var hasWindow = owners.Contains(process.Instance.Id);
            if (programs.TryGetValue(process.Program, out var program))
                programs[process.Program] = (program.Path ?? process.Path, program.Processes + 1, program.Time + time,
                    program.Cores == cores ? cores : null, program.HasWindow || hasWindow);
            else
            {
                names.Add(process.Program);
                programs[process.Program] = (process.Path, 1, time, cores, hasWindow);
            }
        }
        var capacity = Math.Max(1, at - previousAt) * (double)Math.Max(1, CoreSet.Count(api.AllCores));
        var first = previousAt == 0;
        (previous, previousAt) = (seen, at);
        return [.. names.Select(name =>
        {
            var program = programs[name];
            return new ProgramFacts(name, DisplayName(name, program.Path), program.Path, program.Processes,
                first ? null : Math.Clamp(100 * program.Time / capacity, 0, 100), program.Cores, program.HasWindow);
        })];
    }

    /// <summary>Forgets what was read, once the page closes.</summary>
    public void Reset()
    {
        previous = [];
        previousAt = 0;
        displayNames.Clear();
    }

    private string DisplayName(string program, string? path)
    {
        var bare = Path.GetFileNameWithoutExtension(program);
        if (path is null) return bare;
        if (displayNames.TryGetValue(path, out var name)) return name;
        name = describe(path)?.Trim();
        // Some programs leave their description empty, or put a whole sentence there.
        return displayNames[path] = string.IsNullOrEmpty(name) || name.Length > 60 ? bare : name;
    }

    private static string? Describe(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).FileDescription; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
