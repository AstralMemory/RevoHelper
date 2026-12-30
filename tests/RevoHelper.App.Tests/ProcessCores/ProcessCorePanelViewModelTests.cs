using RevoHelper.App.Presentation;
using RevoHelper.App.ProcessCores;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.Tests.ProcessCores;

[Collection("Display language")]
public sealed class ProcessCorePanelViewModelTests : IDisposable
{
    private const ulong All = 0xFFFF;
    private readonly ProcessCorePanelViewModel panel = new();
    private readonly List<(string Program, ulong Cores)> assigned = [];

    public ProcessCorePanelViewModelTests()
    {
        UiLanguageService.Current.SetLanguage("zh-CN");
        panel.UseCores(All);
        panel.AssignRequested += (program, cores) => assigned.Add((program.Program, cores));
        panel.SetPage(open: true, windowShown: true);
    }

    public void Dispose() => UiLanguageService.Current.SetLanguage("zh-CN");

    private static ProgramFacts Program(string program, bool open = false, ulong? cores = All, int processes = 1, string? name = null) =>
        new(program, name ?? Path.GetFileNameWithoutExtension(program), @"C:\Apps\" + program, processes, 1.25, cores, open);

    private void Show(ProcessCoreAssignment[] assignments, ProgramFacts[] programs, params (string Program, CoreOutcome Outcome)[] outcomes)
    {
        panel.ShowSettings(new(true, assignments));
        panel.ShowPrograms(outcomes.ToDictionary(pair => pair.Program, pair => pair.Outcome, StringComparer.OrdinalIgnoreCase), programs);
    }

    private ProgramRow Row(string program) => panel.Programs.Single(row => row.Program == program);
    private ulong Chosen => CoreSet.Of(panel.Cores.Where(core => core.IsChosen).Select(core => core.Number));

    [Fact]
    public void Programs_StandInThreeSections_EachWithItsTitleOnTheFirstRow()
    {
        Show([new("zebra.exe", [1]), new("gone.exe", [0, 1, 2], "Old game")],
            [Program("beta.exe"), Program("window.exe", open: true), Program("zebra.exe", open: true, cores: 0x2), Program("alpha.exe"), Program("app.exe", open: true)],
            ("zebra.exe", new(1, 1, 0)));

        Assert.Equal(["gone.exe", "zebra.exe", "app.exe", "window.exe", "alpha.exe", "beta.exe"], panel.Programs.Select(row => row.Program));
        Assert.Equal(["已分配", "", "打开的程序", "", "后台程序", ""], panel.Programs.Select(row => row.SectionTitle));
        Assert.Equal(("Old game", "CPU 0–2 · 未运行", AssignmentState.Waiting, ""), (Row("gone.exe").DisplayName, Row("gone.exe").Note, Row("gone.exe").State, Row("gone.exe").LoadText));
        Assert.Equal(("CPU 1 · 1 个进程", AssignmentState.Placed), (Row("zebra.exe").Note, Row("zebra.exe").State));
        Assert.Equal(("1 个进程 · app.exe", AssignmentState.None), (Row("app.exe").Note, Row("app.exe").State));
    }

    [Fact]
    public void AProgramThatEndsOrStarts_LeavesTheOtherRowsWhereTheyAre()
    {
        ProgramFacts[] Without(string program) => [.. "abcdef".Select(letter => Program(letter + ".exe", name: "Program " + letter)).Where(facts => facts.Program != program)];
        Show([], Without(""));
        var changes = new List<string>();
        panel.Programs.CollectionChanged += (_, change) => changes.Add($"{change.Action} {change.NewStartingIndex} {change.OldStartingIndex}");

        Show([], Without("b.exe"));
        Show([], Without(""));

        Assert.Equal(["Remove -1 1", "Add 1 -1"], changes);
        // Typing in the list looks for the name that is shown.
        Assert.Equal("Program b", panel.Programs[1].ToString());
    }

    [Fact]
    public void Notes_TellALimitThatCameFromElsewhere_AndWhatWentWrong()
    {
        Show([new("guarded.exe", [1]), new("stubborn.exe", [1]), new("moved.exe", [40])],
            [Program("child.exe", cores: 0x3FC, processes: 2), Program("mixed.exe", cores: null, processes: 3), Program("guarded.exe", processes: 5), Program("stubborn.exe", processes: 4)],
            ("guarded.exe", new(5, 3, 2)), ("stubborn.exe", new(4, 3, 0)));

        Assert.Equal("CPU 2–9 · 2 个进程 · child.exe", Row("child.exe").Note);
        Assert.Equal("部分进程受限 · 3 个进程 · mixed.exe", Row("mixed.exe").Note);
        Assert.Equal(("CPU 1 · 2 个进程没能设置", AssignmentState.Problem), (Row("guarded.exe").Note, Row("guarded.exe").State));
        Assert.Equal(("CPU 1 · 1 个进程未确认生效", AssignmentState.Problem), (Row("stubborn.exe").Note, Row("stubborn.exe").State));
        // From a settings file of a machine with more processors.
        Assert.Equal(AssignmentState.Problem, Row("moved.exe").State);
        Assert.Contains("重新选择", Row("moved.exe").Note, StringComparison.Ordinal);
    }

    [Fact]
    public void SwitchedOff_NoProgramIsShownAsPlaced()
    {
        panel.ShowSettings(new(false, [new("app.exe", [1])]));
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), [Program("app.exe")]);
        Assert.False(panel.IsEnabled);
        Assert.Equal(("CPU 1 · 1 个进程", AssignmentState.Waiting), (Row("app.exe").Note, Row("app.exe").State));
    }

    [Fact]
    public void SelectingAProgram_ShowsItsAssignment_OrNothingChosenYet()
    {
        Show([new("one.exe", [1, 2])], [Program("one.exe"), Program("two.exe", cores: 0xF0)], ("one.exe", new(1, 1, 0)));
        Assert.True(panel.IsWaitingForProgram);
        Assert.All(panel.Cores, core => Assert.False(core.IsChoosing));

        panel.Selected = Row("one.exe");
        Assert.Equal((0x6UL, "已选 2 / 16 · CPU 1–2"), (Chosen, panel.ChoiceText));
        Assert.All(panel.Cores, core => Assert.True(core.IsChoosing));
        Assert.Equal(14, panel.Cores.Count(core => core.IsLeftOut));
        Assert.Equal((false, true), (panel.CanAssign, panel.CanRemove));

        panel.Selected = Row("two.exe");
        Assert.Equal((0UL, "点上面的格子选核心 · 现在能用：CPU 4–7"), (Chosen, panel.ChoiceText));
        Assert.DoesNotContain(panel.Cores, core => core.IsLeftOut);
        Assert.Equal((false, false), (panel.CanAssign, panel.CanRemove));

        panel.ClearSelection();
        Assert.All(panel.Cores, core => Assert.False(core.IsChosen || core.IsChoosing || core.IsLeftOut));
    }

    [Fact]
    public void Dragging_ChoosesByNumber_FollowsThePointerBack_AndCanTakeAway()
    {
        Show([], [Program("app.exe")]);
        panel.BeginDrag(panel.Cores[3]); // Without a program there is nothing to choose for.
        panel.DragTo(panel.Cores[5]);
        Assert.Equal(0UL, Chosen);

        panel.Selected = Row("app.exe");
        panel.BeginDrag(panel.Cores[2]);
        panel.DragTo(panel.Cores[12]);
        Assert.Equal(CoreSet.Of(Enumerable.Range(2, 11)), Chosen);
        panel.DragTo(panel.Cores[9]);
        panel.EndDrag();
        Assert.Equal(CoreSet.Of(Enumerable.Range(2, 8)), Chosen);

        // From a chosen one the same movement takes away, also backwards.
        panel.BeginDrag(panel.Cores[9]);
        panel.DragTo(panel.Cores[8]);
        panel.EndDrag();
        panel.DragTo(panel.Cores[0]);
        Assert.Equal(CoreSet.Of(Enumerable.Range(2, 6)), Chosen);
        Assert.Equal("已选 6 / 16 · CPU 2–7", panel.ChoiceText);
    }

    [Fact]
    public void Assign_AsksForExactlyTheChosenCores_OnceTheyDiffer()
    {
        Show([], [Program("app.exe")]);
        panel.Selected = Row("app.exe");
        panel.Assign();
        panel.InvertChoice();
        Assert.Equal("全部核心", panel.ChoiceText);
        panel.InvertChoice();
        panel.Cores[7].IsChosen = true;
        Assert.True(panel.CanAssign);
        panel.Assign();
        Assert.Equal(("app.exe", 0x80UL), Assert.Single(assigned));

        Show([new("app.exe", [7])], [Program("app.exe", cores: 0x80)], ("app.exe", new(1, 1, 0)));
        Assert.Equal((false, true), (panel.CanAssign, panel.CanRemove));
        // What did not work can be tried again with the same cores.
        Show([new("app.exe", [7])], [Program("app.exe")], ("app.exe", new(1, 0, 1)));
        Assert.True(panel.CanAssign);
    }

    [Fact]
    public void TheChosenProgram_StaysWhenItEnds_AndWhenTheSearchLeavesItOut()
    {
        Show([], [Program("app.exe"), Program("steam.exe", name: "Steam"), Program("wechat.exe", name: "微信")]);
        panel.Selected = Row("app.exe");
        panel.ChooseAll();
        Show([], [Program("steam.exe", name: "Steam"), Program("wechat.exe", name: "微信")]);
        Assert.Equal("未运行 · app.exe", Row("app.exe").Note);
        Assert.Equal(All, Chosen);

        panel.SearchText = " STEAM ";
        Assert.Equal(["app.exe", "steam.exe"], panel.Programs.Select(row => row.Program));
        panel.ClearSelection();
        panel.SearchText = "微信";
        Assert.Equal(["wechat.exe"], panel.Programs.Select(row => row.Program));
        panel.SearchText = "nothing like it";
        Assert.True(panel.HasNoPrograms);
        Assert.Equal("没有找到这个程序", panel.NoProgramsText);
    }

    [Fact]
    public void ClosingThePage_ForgetsWhatItShowed_ButHidingTheWindowOnlyTheGraphs()
    {
        Show([], [Program("app.exe")]);
        panel.Selected = Row("app.exe");
        panel.ChooseAll();
        panel.ShowLoads([.. Enumerable.Repeat(50d, 16)]);
        Assert.Equal(("50%", 1), (panel.TotalLoadText, panel.Cores[0].Trace.Count));
        var shown = new List<bool>();
        panel.ShownChanged += shown.Add;

        panel.SetPage(open: true, windowShown: false);
        Assert.Equal(("", 0, All), (panel.TotalLoadText, panel.Cores[0].Trace.Count, Chosen));
        panel.SetPage(open: true, windowShown: true);
        panel.SetPage(open: false, windowShown: true);
        panel.SetPage(open: false, windowShown: false);

        Assert.Equal([false, true, false], shown);
        Assert.Empty(panel.Programs);
        Assert.Null(panel.Selected);
        Assert.True(panel.IsHomeShown);
    }

    [Fact]
    public void ALookThatEndsAfterThePageWasClosed_IsNotShownTheNextTime()
    {
        panel.SetPage(open: false, windowShown: true);
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), [Program("old.exe")]);

        panel.SetPage(open: true, windowShown: true);
        Show([], []);
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), null);

        Assert.Empty(panel.Programs);
    }

    [Fact]
    public void English_IsUsedThroughout()
    {
        Show([new("one.exe", [1, 2])], [Program("one.exe", processes: 2), Program("two.exe", open: true)], ("one.exe", new(2, 2, 0)));
        UiLanguageService.Current.SetLanguage("en-US");
        panel.RefreshLanguage();
        Assert.Equal(["Assigned", "Open programs"], panel.Programs.Select(row => row.SectionTitle));
        Assert.Equal(["CPU 1–2 · 2 processes", "1 process · two.exe"], panel.Programs.Select(row => row.Note));
        Assert.Equal("16 logical processors", panel.CoreCountText);
        panel.Selected = Row("two.exe");
        Assert.Equal("Click the cells above · Now: All cores", panel.ChoiceText);
    }
}
