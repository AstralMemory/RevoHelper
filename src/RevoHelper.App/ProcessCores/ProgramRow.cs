using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.ProcessCores;

public enum ProgramSection { Assigned, Open, Background }

/// <summary>How an assigned program stands, as a dot before its line.</summary>
public enum AssignmentState { None, Waiting, Placed, Problem }

/// <summary>One program in the list.</summary>
public sealed class ProgramRow(string program) : INotifyPropertyChanged
{
    private string displayName = program;
    private string? path;
    private ImageSource? icon;
    private string note = "";
    private string loadText = "";
    private string sectionTitle = "";
    private AssignmentState state;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Program { get; } = program;
    public string DisplayName { get => displayName; set { if (Set(ref displayName, value)) Notify(nameof(Initial)); } }
    public string? Path { get => path; set => Set(ref path, value); }
    public ImageSource? Icon { get => icon; set { if (Set(ref icon, value)) Notify(nameof(HasIcon)); } }
    public bool HasIcon => Icon is not null;
    /// <summary>Stands in for an icon the program does not have.</summary>
    public string Initial => DisplayName.Length > 0 ? DisplayName[..1].ToUpperInvariant() : "?";
    public string Note { get => note; private set => Set(ref note, value); }
    public string LoadText { get => loadText; private set => Set(ref loadText, value); }
    /// <summary>Set on the first row of a section only.</summary>
    public string SectionTitle { get => sectionTitle; set { if (Set(ref sectionTitle, value)) Notify(nameof(StartsSection)); } }
    public bool StartsSection => SectionTitle.Length > 0;
    public AssignmentState State { get => state; private set { if (Set(ref state, value)) Notify(nameof(HasState)); } }
    public bool HasState => State != AssignmentState.None;

    public ProgramSection Section { get; private set; } = ProgramSection.Background;
    /// <summary>The cores the user gave it; null without an assignment.</summary>
    public ulong? Assigned { get; private set; }
    /// <summary>What its processes may use now; null when they differ, or while it is not running.</summary>
    public ulong? Current { get; private set; }
    public int Processes { get; private set; }

    public void Show(ProgramFacts? facts, ProcessCoreAssignment? assignment, CoreOutcome? outcome, bool enabled, ulong allCores)
    {
        if (facts is not null) (DisplayName, Path) = (facts.DisplayName, facts.Path ?? Path);
        else if (assignment is not null) (DisplayName, Path) = (assignment.DisplayName ?? DisplayName, assignment.Path ?? Path);
        Processes = facts?.Processes ?? outcome?.Running ?? 0;
        Current = facts?.Cores;
        Assigned = assignment is null ? null : assignment.Cores & allCores;
        Section = assignment is not null ? ProgramSection.Assigned : facts is { HasWindow: true } ? ProgramSection.Open : ProgramSection.Background;
        LoadText = facts?.Load is { } load ? $"{load:0.0}%" : "";
        State = assignment is null ? AssignmentState.None
            : Assigned == 0 ? AssignmentState.Problem
            : !enabled || Processes == 0 || outcome is null or { Running: 0 } ? AssignmentState.Waiting
            : outcome.Placed == outcome.Running ? AssignmentState.Placed : AssignmentState.Problem;
        Note = Describe(outcome, enabled, allCores);
    }

    private string Describe(CoreOutcome? outcome, bool enabled, ulong allCores)
    {
        var count = Processes switch { 0 => Say("未运行", "Not running"), 1 => Say("1 个进程", "1 process"), _ => Say($"{Processes} 个进程", $"{Processes} processes") };
        if (Assigned is not { } cores)
        {
            // Without an assignment of its own it can still be limited: by what started it, or by another tool.
            var limit = Processes == 0 || Current == allCores ? null : Current is { } current ? CoresText(current, allCores) : Say("部分进程受限", "Partly limited");
            return string.Join(" · ", new[] { limit, count, Program }.Where(part => part is not null));
        }
        if (cores == 0) return Say("这些核心在这台电脑上不存在，请重新选择", "These cores are not on this PC; choose again");
        return string.Join(" · ", CoresText(cores, allCores), State != AssignmentState.Problem || outcome is null ? count
            : outcome.Refused > 0 ? Say($"{outcome.Refused} 个进程没能设置", $"{outcome.Refused} could not be set")
            : Say($"{outcome.Running - outcome.Placed} 个进程未确认生效", $"{outcome.Running - outcome.Placed} not confirmed"));
    }

    /// <summary>What typing in the list looks for, and what a screen reader says.</summary>
    public override string ToString() => DisplayName;

    public static string CoresText(ulong cores, ulong allCores) =>
        cores == allCores ? Say("全部核心", "All cores") : $"CPU {CoreSet.Describe(cores)}";

    public static string Say(string chinese, string english) => UiLanguageService.Current.Code == "en-US" ? english : chinese;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(property);
        return true;
    }

    private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
}
