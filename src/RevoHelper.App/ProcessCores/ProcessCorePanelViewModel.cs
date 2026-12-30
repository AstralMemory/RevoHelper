using System.Collections.ObjectModel;
using System.ComponentModel;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control.ProcessCores;
using static RevoHelper.App.ProcessCores.ProgramRow;

namespace RevoHelper.App.ProcessCores;

/// <summary>
/// The page that keeps programs on chosen cores: the programs in the drawer, the logical processors beside it. It holds
/// what is shown and what the user is about to choose; <see cref="ProcessCoreController"/> does the rest.
/// </summary>
public sealed class ProcessCorePanelViewModel : INotifyPropertyChanged
{
    private readonly Dictionary<string, ProgramRow> rows = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ProgramFacts> facts = [];
    private IReadOnlyDictionary<string, CoreOutcome> outcomes = new Dictionary<string, CoreOutcome>();
    private ProcessCoreSettings settings = new ProcessCoreSettings().Normalize();
    private ProgramRow? selected;
    private ulong allCores;
    private string searchText = "";
    private string totalLoadText = "";
    private bool replacingRows;
    private bool settingChoice;
    private (int From, bool Choosing, ulong Before)? drag;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>The user gave a program these cores.</summary>
    public event Action<ProgramRow, ulong>? AssignRequested;
    public event Action<ProgramRow>? RemoveRequested;
    public event Action<bool>? EnabledRequested;
    public event Action<bool>? ShownChanged;
    /// <summary>The line under the page's title, or the notice above it, changed.</summary>
    public event Action? StatusChanged;

    public IReadOnlyList<CoreCell> Cores { get; private set; } = [];
    public ObservableCollection<ProgramRow> Programs { get; } = [];
    public PageStatus Status { get; private set; } = new("", PageStatusKind.Ready);

    /// <summary>False on a machine whose processors Windows splits into groups; no laptop does.</summary>
    public bool IsSupported => allCores != 0;
    public bool IsUnsupported => !IsSupported;
    public string CoreCountText => IsUnsupported ? "" : Say($"{Cores.Count} 个逻辑处理器", $"{Cores.Count} logical processors");
    public string TotalLoadText { get => totalLoadText; private set { if (totalLoadText == value) return; totalLoadText = value; Notify(nameof(TotalLoadText)); } }

    /// <summary>The page is open, and its processors stand in for the home page below the header.</summary>
    public bool IsOpen { get; private set; }
    public bool IsHomeShown => !IsOpen;
    /// <summary>It can also be seen: the window is neither minimized nor in the tray. Only then is anything read.</summary>
    public bool IsShown { get; private set; }

    public void SetPage(bool open, bool windowShown)
    {
        var shown = open && windowShown;
        if (IsOpen == open && IsShown == shown) return;
        var opened = IsOpen != open;
        (IsOpen, IsShown) = (open, shown);
        if (!open) ForgetPage();
        // The time out of sight would be missing from the graphs.
        else if (!shown) ForgetLoads();
        if (opened)
        {
            Notify(nameof(IsOpen));
            Notify(nameof(IsHomeShown));
            StatusChanged?.Invoke();
        }
        ShownChanged?.Invoke(shown);
    }

    /// <summary>The switch of the whole feature. Off, every program has its own cores back and the assignments stay.</summary>
    public bool IsEnabled { get => settings.Enabled; set { if (value != IsEnabled) EnabledRequested?.Invoke(value); } }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (searchText == value) return;
            searchText = value ?? "";
            Notify(nameof(SearchText));
            Notify(nameof(IsSearchEmpty));
            ShowRows();
        }
    }

    public bool IsSearchEmpty => SearchText.Length == 0;
    public bool HasNoPrograms => Programs.Count == 0;
    public string NoProgramsText => IsSearchEmpty ? Say("正在读取程序…", "Reading the programs…") : Say("没有找到这个程序", "No program with this name");

    public ProgramRow? Selected
    {
        get => selected;
        set
        {
            // The list clears its selection for a moment while its rows are being replaced.
            if (replacingRows || ReferenceEquals(selected, value)) return;
            selected = value;
            drag = null;
            foreach (var core in Cores) core.IsChoosing = value is not null;
            // Without an assignment nothing is chosen yet: a drag over the wanted cores is all it takes.
            Choose(value?.Assigned ?? 0);
            Notify(nameof(Selected));
            Notify(nameof(HasSelection));
            Notify(nameof(IsWaitingForProgram));
            NotifyChoice();
        }
    }

    public bool HasSelection => Selected is not null;
    public bool IsWaitingForProgram => IsSupported && !HasSelection;
    private ulong Chosen => CoreSet.Of(Cores.Where(core => core.IsChosen).Select(core => core.Number));
    public string ChoiceText => Chosen is var cores && cores == 0
        ? Say("点上面的格子选核心", "Click the cells above") + (Selected?.Current is { } current ? Say(" · 现在能用：", " · Now: ") + CoresText(current, allCores) : "")
        : cores == allCores ? CoresText(cores, allCores)
        : Say($"已选 {CoreSet.Count(cores)} / {Cores.Count} · ", $"{CoreSet.Count(cores)} of {Cores.Count} · ") + CoresText(cores, allCores);
    public bool CanAssign => Selected is { } program && Chosen is > 0 and var cores &&
        (program.Assigned != cores || program.State == AssignmentState.Problem);
    public bool CanRemove => Selected is { Assigned: not null };

    public void ChooseAll() => Choose(allCores);
    public void ChooseNone() => Choose(0);
    public void InvertChoice() => Choose(allCores & ~Chosen);
    public void ClearSelection() => Selected = null;

    /// <summary>
    /// A press turns one processor over, and dragging on gives every one up to the pointer the same state. It goes by
    /// number, not by place: what belongs together, such as one half of a processor, has neighboring numbers.
    /// </summary>
    public void BeginDrag(CoreCell core)
    {
        if (!HasSelection) return;
        drag = (core.Number, !core.IsChosen, Chosen);
        DragTo(core);
    }

    public void DragTo(CoreCell core)
    {
        if (drag is not { } start) return;
        var range = CoreSet.Of(Enumerable.Range(Math.Min(start.From, core.Number), Math.Abs(start.From - core.Number) + 1)) & allCores;
        Choose(start.Choosing ? start.Before | range : start.Before & ~range);
    }

    public void EndDrag() => drag = null;

    public void Assign() { if (CanAssign) AssignRequested?.Invoke(Selected!, Chosen); }
    public void Remove() { if (CanRemove) RemoveRequested?.Invoke(Selected!); }

    /// <summary>Which logical processors this machine has. Called once, before anything is shown.</summary>
    public void UseCores(ulong cores)
    {
        foreach (var core in Cores) core.PropertyChanged -= CoreChanged;
        allCores = cores;
        Cores = [.. CoreSet.Members(cores).Select(number => new CoreCell(number))];
        foreach (var core in Cores) core.PropertyChanged += CoreChanged;
        foreach (var property in new[] { nameof(Cores), nameof(IsSupported), nameof(IsUnsupported), nameof(IsWaitingForProgram), nameof(CoreCountText) }) Notify(property);
        NotifyChoice();
    }

    public void ShowLoads(IReadOnlyList<double> loads)
    {
        foreach (var core in Cores)
            if (core.Number < loads.Count) core.Add(loads[core.Number]);
        TotalLoadText = loads.Count == 0 ? "" : $"{loads.Average():0}%";
    }

    public void ShowSettings(ProcessCoreSettings value)
    {
        settings = value.Normalize();
        Notify(nameof(IsEnabled));
        ShowRows();
    }

    /// <param name="programs">Null when they were not read this time.</param>
    public void ShowPrograms(IReadOnlyDictionary<string, CoreOutcome> assigned, IReadOnlyList<ProgramFacts>? programs)
    {
        outcomes = assigned;
        // A look that was still under way when the page was closed is not kept for the next time.
        facts = IsOpen ? programs ?? facts : [];
        ShowRows();
    }

    /// <summary>The rows whose icons have not been looked for yet.</summary>
    public IReadOnlyList<ProgramRow> RowsWithoutIcon() => [.. rows.Values.Where(row => row is { Icon: null, Path: not null })];

    public void Report(string text, PageStatusKind kind)
    {
        Status = new(text, kind);
        StatusChanged?.Invoke();
    }

    public void RefreshLanguage()
    {
        Report("", PageStatusKind.Ready);
        ShowRows();
        Notify(nameof(CoreCountText));
        NotifyChoice();
    }

    // What the page showed is worth nothing once it is closed, and holds some memory: the icons above all.
    private void ForgetPage()
    {
        Selected = null;
        facts = [];
        rows.Clear();
        Programs.Clear();
        SearchText = "";
        ForgetLoads();
        Status = new("", PageStatusKind.Ready);
        Notify(nameof(HasNoPrograms));
    }

    private void ForgetLoads()
    {
        TotalLoadText = "";
        foreach (var core in Cores) core.Clear();
    }

    private void Choose(ulong cores)
    {
        settingChoice = true;
        foreach (var core in Cores) core.IsChosen = CoreSet.Contains(cores, core.Number);
        settingChoice = false;
        NotifyChoice();
    }

    private void CoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoreCell.IsChosen) && !settingChoice) NotifyChoice();
    }

    private void NotifyChoice()
    {
        var chosen = Chosen;
        foreach (var core in Cores) core.IsLeftOut = chosen != 0 && !core.IsChosen;
        Notify(nameof(ChoiceText));
        Notify(nameof(CanAssign));
        Notify(nameof(CanRemove));
    }

    private void ShowRows()
    {
        if (!IsOpen) return;
        var assignments = (settings.Assignments ?? []).ToDictionary(assignment => assignment.Program, StringComparer.OrdinalIgnoreCase);
        var running = facts.ToDictionary(program => program.Program, StringComparer.OrdinalIgnoreCase);
        // The program being decided about stays, even if it ends meanwhile.
        var names = assignments.Keys.Union(running.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(selected is null ? [] : [selected.Program], StringComparer.OrdinalIgnoreCase).ToArray();
        var before = (selected?.Assigned, selected?.State, selected?.Current);
        foreach (var name in rows.Keys.Except(names, StringComparer.OrdinalIgnoreCase).ToArray()) rows.Remove(name);
        foreach (var name in names)
        {
            if (!rows.TryGetValue(name, out var row)) rows[name] = row = new(name);
            row.Show(running.GetValueOrDefault(name), assignments.GetValueOrDefault(name), outcomes.GetValueOrDefault(name), settings.Enabled, allCores);
        }
        var shown = rows.Values
            .Where(row => ReferenceEquals(row, selected) || SearchText.Length == 0 ||
                row.DisplayName.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
                row.Program.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.Section).ThenBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Program, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ProgramSection? section = null;
        foreach (var row in shown)
        {
            row.SectionTitle = row.Section == section ? "" : row.Section switch
            {
                ProgramSection.Assigned => Say("已分配", "Assigned"),
                ProgramSection.Open => Say("打开的程序", "Open programs"),
                _ => Say("后台程序", "Background programs")
            };
            section = row.Section;
        }
        Arrange(shown);
        Notify(nameof(HasNoPrograms));
        Notify(nameof(NoProgramsText));
        if (before != (selected?.Assigned, selected?.State, selected?.Current)) NotifyChoice();
    }

    // Rows are moved, not made anew, so the list keeps its place and its selection.
    private void Arrange(IReadOnlyList<ProgramRow> shown)
    {
        replacingRows = true;
        try
        {
            // What is gone goes first, or every row below it would be moved up one by one.
            for (var index = Programs.Count - 1; index >= 0; index--)
                if (!shown.Contains(Programs[index])) Programs.RemoveAt(index);
            for (var index = 0; index < shown.Count; index++)
            {
                if (index < Programs.Count && ReferenceEquals(Programs[index], shown[index])) continue;
                var at = Programs.IndexOf(shown[index]);
                if (at >= 0) Programs.Move(at, index);
                else Programs.Insert(index, shown[index]);
            }
        }
        finally { replacingRows = false; }
        // Whatever the list made of its selection meanwhile, it shows the kept one again.
        Notify(nameof(Selected));
    }

    private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
}
