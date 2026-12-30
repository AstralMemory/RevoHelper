using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control.ProcessCores;
using RevoHelper.Hardware.Windows.ProcessCores;
using static RevoHelper.App.ProcessCores.ProgramRow;

namespace RevoHelper.App.ProcessCores;

/// <summary>
/// Keeps the user's core assignments, holds programs to them in the background, and feeds the page while it is shown.
/// Without an assignment and with the page closed nothing runs. Used from the UI thread; the work is done off it.
/// </summary>
public sealed class ProcessCoreController : IAsyncDisposable
{
    public const string FileName = "core-assignments.json";
    /// <summary>A program that starts gets its cores within this time. One look at all processes takes some milliseconds.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LoadInterval = TimeSpan.FromMilliseconds(500);

    private readonly ProcessCoreSettingsStore store;
    private readonly ProcessCorePanelViewModel panel;
    private readonly ulong allCores;
    private readonly ProcessCoreEngine engine;
    private readonly ProgramReader programs;
    private readonly CoreLoadMeter loads;
    private readonly Func<string, Task<ImageSource?>> loadIcon;
    private readonly Action<string, string>? log;
    private readonly DispatcherTimer checkTimer;
    private readonly DispatcherTimer loadTimer;
    private readonly Dictionary<string, ImageSource?> icons = new(StringComparer.OrdinalIgnoreCase);
    private ProcessCoreSettings settings;
    private Request? requested;
    private bool working;
    private bool again;
    private bool closing;

    /// <summary>What the user did, told on the page once it is done.</summary>
    private enum Step { Started, Assigned, Removed, Switched }
    private sealed record Request(Step Step, string? Program = null, string? SaveError = null);

    public ProcessCoreController(string path, ProcessCorePanelViewModel panel, IProcessCoreApi? api = null,
        ICoreTimesSource? times = null, ProgramReader? programs = null, Func<string, Task<ImageSource?>>? loadIcon = null,
        Action<string, string>? log = null)
    {
        this.panel = panel;
        api ??= new WindowsProcessCoreApi();
        allCores = api.AllCores;
        engine = new(api);
        this.programs = programs ?? new(api);
        loads = new(times ?? new WindowsCoreTimesSource());
        this.loadIcon = loadIcon ?? (path => ProgramIcon.LoadAsync(path));
        this.log = log;
        store = new(path);
        settings = store.Load();
        checkTimer = new(DispatcherPriority.Background) { Interval = CheckInterval };
        checkTimer.Tick += (_, _) => _ = RefreshAsync();
        loadTimer = new(DispatcherPriority.Background) { Interval = LoadInterval };
        loadTimer.Tick += (_, _) => ReadLoads();
        panel.UseCores(allCores);
        panel.ShowSettings(settings);
        panel.AssignRequested += Assign;
        panel.RemoveRequested += Remove;
        panel.EnabledRequested += SetEnabled;
        panel.ShownChanged += OnShownChanged;
    }

    private bool IsActive => allCores != 0 && settings is { Enabled: true, Assignments.Length: > 0 };

    /// <summary>Puts the assignments of the last run into effect.</summary>
    public void Initialize()
    {
        if (!IsActive) return;
        requested = new(Step.Started);
        UpdateTimers();
        _ = RefreshAsync();
    }

    private void Assign(ProgramRow program, ulong cores) => Change(settings with
    {
        Assignments = [.. Others(program), new(program.Program, CoreSet.Members(cores), program.DisplayName, program.Path)]
    }, Step.Assigned, program.Program);

    private void Remove(ProgramRow program) => Change(settings with { Assignments = [.. Others(program)] }, Step.Removed);

    private void SetEnabled(bool enabled) => Change(settings with { Enabled = enabled }, Step.Switched);

    private IEnumerable<ProcessCoreAssignment> Others(ProgramRow program) => (settings.Assignments ?? [])
        .Where(assignment => !assignment.Program.Equals(program.Program, StringComparison.OrdinalIgnoreCase));

    private void Change(ProcessCoreSettings value, Step step, string? program = null)
    {
        if (closing) return;
        settings = value.Normalize();
        string? saveError = null;
        try { store.Save(settings); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { saveError = exception.Message.TrimEnd('.', '。'); }
        requested = new(step, program, saveError);
        panel.ShowSettings(settings);
        UpdateTimers();
        _ = RefreshAsync();
    }

    private void OnShownChanged(bool shown)
    {
        if (closing || allCores == 0) return;
        loads.Reset();
        UpdateTimers();
        if (shown) ReadLoads();
        else if (!panel.IsOpen) icons.Clear();
        // Also when it is closed: what was read for the list is forgotten then.
        _ = RefreshAsync();
    }

    private void UpdateTimers()
    {
        var shown = panel.IsShown && allCores != 0;
        if (shown) loadTimer.Start(); else loadTimer.Stop();
        if (shown || IsActive) checkTimer.Start(); else checkTimer.Stop();
    }

    private void ReadLoads()
    {
        // A tick may still be waiting when the page is closed.
        if (panel.IsShown && loads.Next() is { } values) panel.ShowLoads(values);
    }

    /// <summary>One look at all processes: the engine's, and the page's list while that is shown.</summary>
    private async Task RefreshAsync()
    {
        if (working) { again = true; return; }
        working = true;
        try
        {
            do
            {
                again = false;
                var request = requested;
                requested = null;
                var choices = request is null ? null : Choices();
                var list = panel.IsShown;
                var (outcomes, listed) = await Task.Run(() => Work(choices, list));
                if (closing) return;
                panel.ShowPrograms(outcomes, listed);
                ShowIcons();
                // With more to do already, its result is told instead.
                if (request is not null && requested is null) Report(request, outcomes);
            } while (again);
        }
        finally { working = false; }
    }

    private (IReadOnlyDictionary<string, CoreOutcome> Outcomes, IReadOnlyList<ProgramFacts>? Programs) Work(
        IReadOnlyDictionary<string, ulong>? choices, bool list)
    {
        var outcomes = choices is null ? engine.Check() : engine.Apply(choices);
        if (list) return (outcomes, programs.Read());
        programs.Reset();
        return (outcomes, null);
    }

    private Dictionary<string, ulong> Choices() => !IsActive ? []
        : settings.Assignments!.ToDictionary(assignment => assignment.Program, assignment => assignment.Cores, StringComparer.OrdinalIgnoreCase);

    // Read once for each file while the page is open.
    private async void ShowIcons()
    {
        foreach (var row in panel.RowsWithoutIcon())
        {
            if (row.Path is not { } path) continue;
            if (!icons.TryGetValue(path, out var icon))
            {
                icons[path] = null;
                icon = await loadIcon(path);
                if (closing || !panel.IsOpen) return;
                icons[path] = icon;
            }
            row.Icon = icon;
        }
    }

    private void Report(Request request, IReadOnlyDictionary<string, CoreOutcome> outcomes)
    {
        // Counts only: the log goes into diagnostic reports, and which programs someone uses is their own business.
        log?.Invoke("cores", $"{request.Step}: enabled={settings.Enabled}, programs={outcomes.Count}, processes={outcomes.Values.Sum(outcome => outcome.Running)}, " +
            $"placed={outcomes.Values.Sum(outcome => outcome.Placed)}, refused={outcomes.Values.Sum(outcome => outcome.Refused)}{(request.SaveError is null ? "" : ", not saved")}");
        var outcome = request.Program is { } program && outcomes.TryGetValue(program, out var found) ? found : CoreOutcome.NotRunning;
        // Without an assignment, a program is in the outcomes only while it is not certain that its cores were given back,
        // or that they went along with those of the program that started it.
        var choices = Choices();
        var unconfirmed = outcomes.Sum(entry => choices.ContainsKey(entry.Key) ? 0 : entry.Value.Refused);
        var (text, kind) = request.Step switch
        {
            _ when request.SaveError is { } error => (Say("设置未保存：", "Not saved: ") + error, PageStatusKind.Attention),
            Step.Assigned when !settings.Enabled => (Say("已保存，打开开关后生效", "Saved; it applies once switched on"), PageStatusKind.Done),
            Step.Assigned when outcome.Running == 0 => (Say("已保存，程序启动后生效", "Saved; it applies when the program starts"), PageStatusKind.Done),
            Step.Assigned when outcome.Refused > 0 => (Say(
                $"{outcome.Running} 个进程里有 {outcome.Refused} 个没能设置：Windows 或程序自身不允许",
                $"{outcome.Refused} of {outcome.Running} processes could not be set: Windows or the program itself does not allow it"), PageStatusKind.Attention),
            Step.Assigned when outcome.Placed < outcome.Running => (Say(
                $"{outcome.Running} 个进程里有 {outcome.Running - outcome.Placed} 个未能确认使用所选核心",
                $"{outcome.Running - outcome.Placed} of {outcome.Running} processes could not be confirmed on the chosen cores"), PageStatusKind.Attention),
            Step.Assigned => (Say($"已应用到 {outcome.Placed} 个进程", outcome.Placed == 1 ? "Applied to 1 process" : $"Applied to {outcome.Placed} processes"), PageStatusKind.Done),
            // The list shows which cores a program has now.
            Step.Removed => (Say("已取消分配", "Removed"), PageStatusKind.Done),
            Step.Switched => (settings.Enabled ? Say("已开启", "On") : Say("已关闭", "Off"), PageStatusKind.Done),
            _ => ("", PageStatusKind.Ready)
        };
        if (unconfirmed > 0)
            (text, kind) = (text + Say($"；有 {unconfirmed} 个进程的核心未能确认，请重新打开相关程序", unconfirmed == 1
                ? "; 1 process could not be confirmed, so restart that program"
                : $"; {unconfirmed} processes could not be confirmed, so restart those programs"), PageStatusKind.Attention);
        panel.Report(text, kind);
    }

    /// <summary>Gives every program its cores back. The assignments stay for the next start.</summary>
    public async ValueTask DisposeAsync()
    {
        closing = true;
        var kept = await Task.Run(engine.Release).ConfigureAwait(false);
        if (kept > 0) log?.Invoke("cores", $"Closed: {kept} processes may still have the chosen cores");
    }

    /// <summary>Stops the timers, on the UI thread, before <see cref="DisposeAsync"/>.</summary>
    public void Stop()
    {
        closing = true;
        checkTimer.Stop();
        loadTimer.Stop();
    }
}
