using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.ProcessCores;
using RevoHelper.App.Settings;
using RevoHelper.App.Tests.Presentation;
using RevoHelper.Core.Control.ProcessCores;
using RevoHelper.Core.Tests.Control.ProcessCores;

namespace RevoHelper.App.Tests.ProcessCores;

/// <summary>The whole feature on a made-up table of processes: no real one is read or changed.</summary>
[Collection("Display language")]
public sealed class ProcessCoreControllerTests
{
    private const ulong Everything = FakeProcesses.Everything;

    [Fact]
    public void Assigning_PlacesTheProgram_SavesIt_AndSaysSo() => Run(context =>
    {
        var edge = context.Windows.Start("msedge.exe");
        context.Windows.Start("msedge.exe", edge);
        context.Open();
        context.Select("msedge.exe");
        context.Choose(2, 9);

        context.Panel.Assign();
        context.Settle();

        Assert.Equal(0x3FCUL, edge.Cores);
        Assert.Equal(new PageStatus("已应用到 2 个进程", PageStatusKind.Done), context.Panel.Status);
        var saved = Assert.Single(context.Saved.Assignments!);
        Assert.Equal(("msedge.exe", 0x3FCUL, @"C:\Apps\msedge.exe"), (saved.Program, saved.Cores, saved.Path));
        var row = context.Row("msedge.exe");
        Assert.Equal((ProgramSection.Assigned, AssignmentState.Placed, "CPU 2–9 · 2 个进程"), (row.Section, row.State, row.Note));
        // The log names no program.
        Assert.Equal("Assigned: enabled=True, programs=1, processes=2, placed=2, refused=0", Assert.Single(context.Log));
    });

    [Fact]
    public void TheLastRunsAssignments_AreInEffectAfterTheStart_WithoutThePageOpen() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        var other = context.Windows.Start("other.exe");
        context.Store.Save(new(true, [new("app.exe", [0])]));
        context.Restart();

        context.Settle();

        Assert.Equal((1UL, Everything), (app.Cores, other.Cores));
        Assert.Empty(context.Panel.Programs);
        Assert.Equal(0, context.ProgramLooks);
    });

    [Fact]
    public void WithoutAssignments_NothingIsRead_UntilThePageOpens() => Run(context =>
    {
        context.Windows.Start("app.exe");
        context.Restart();
        context.Settle();
        Assert.Equal(0, context.Windows.Lists);

        context.Open();
        Assert.Equal("app.exe", Assert.Single(context.Panel.Programs).Program);
        Assert.Equal(1, context.ProgramLooks);
    });

    [Fact]
    public void RemovingAndSwitchingOff_GiveTheCoresBack_AndSwitchingOnTakesThemAgain() => Run(context =>
    {
        var one = context.Windows.Start("one.exe");
        var two = context.Windows.Start("two.exe", cores: 0xFF);
        context.Store.Save(new(true, [new("one.exe", [1]), new("two.exe", [2])]));
        context.Restart();
        context.Settle();
        context.Open();
        Assert.Equal((2UL, 4UL), (one.Cores, two.Cores));

        context.Panel.IsEnabled = false;
        context.Settle();
        Assert.Equal((Everything, 0xFFUL), (one.Cores, two.Cores));
        Assert.Equal((false, 2), (context.Saved.Enabled, context.Saved.Assignments!.Length));
        Assert.Equal("已关闭", context.Panel.Status.Text);

        context.Panel.IsEnabled = true;
        context.Settle();
        Assert.Equal((2UL, 4UL), (one.Cores, two.Cores));

        context.Select("two.exe");
        context.Panel.Remove();
        context.Settle();
        Assert.Equal((2UL, 0xFFUL), (one.Cores, two.Cores));
        Assert.Equal("one.exe", Assert.Single(context.Saved.Assignments!).Program);
        Assert.Equal("已取消分配", context.Panel.Status.Text);
        // The choice is still on the page, so it can be taken back.
        Assert.True(context.Panel.CanAssign);
    });

    [Fact]
    public void Status_TellsWhatStandsInTheWay() => Run(context =>
    {
        var free = context.Windows.Start("game.exe");
        context.Windows.Start("game.exe").Protected = true;
        context.Open();
        context.Select("game.exe");
        context.Choose(0, 1);
        context.Panel.Assign();
        context.Settle();
        Assert.Equal(new PageStatus("2 个进程里有 1 个没能设置：Windows 或程序自身不允许", PageStatusKind.Attention), context.Panel.Status);
        Assert.Equal(3UL, free.Cores);

        context.Panel.IsEnabled = false;
        context.Settle();
        context.Choose(5, 5);
        context.Panel.Assign();
        context.Settle();
        Assert.Equal(new PageStatus("已保存，打开开关后生效", PageStatusKind.Done), context.Panel.Status);
        Assert.Equal(Everything, free.Cores);
    });

    [Fact]
    public void CoresThatCannotBeGivenBack_AreNotReportedAsGivenBack() => Run(context =>
    {
        var one = context.Windows.Start("one.exe");
        var two = context.Windows.Start("two.exe");
        context.Store.Save(new(true, [new("one.exe", [1]), new("two.exe", [2])]));
        context.Restart();
        context.Open();
        // A game's protection is often loaded some time after the game.
        one.Protected = two.Protected = true;

        context.Select("one.exe");
        context.Panel.Remove();
        context.Settle();
        Assert.Equal(new PageStatus("已取消分配；有 1 个进程的核心未能确认，请重新打开相关程序", PageStatusKind.Attention), context.Panel.Status);
        Assert.Equal("CPU 1 · 1 个进程 · one.exe", context.Row("one.exe").Note);

        context.Panel.IsEnabled = false;
        context.Settle();
        Assert.Equal(new PageStatus("已关闭；有 2 个进程的核心未能确认，请重新打开相关程序", PageStatusKind.Attention), context.Panel.Status);

        context.Controller.Stop();
        Assert.True(Task.Run(async () => await context.Controller.DisposeAsync()).Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal("Closed: 2 processes may still have the chosen cores", context.Log[^1]);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatCouldNotGoAlongWithItsLauncher_IsTold_AndNotCalledARemoval(bool refuses) => Run(context =>
    {
        var launcher = context.Windows.Start("launcher.exe");
        context.Store.Save(new(true, [new("launcher.exe", [1])]));
        context.Restart();
        context.Settle();
        var game = context.Windows.Start("game.exe", launcher);
        context.Open();
        (game.Protected, game.AnswersNothing) = (refuses, !refuses);

        context.Select("launcher.exe");
        context.Choose(2, 3);
        context.Panel.Assign();
        context.Settle();

        Assert.Equal((0xCUL, refuses ? 2UL : 0xCUL), (launcher.Cores, game.Cores));
        Assert.Equal(new PageStatus("已应用到 1 个进程；有 1 个进程的核心未能确认，请重新打开相关程序", PageStatusKind.Attention), context.Panel.Status);
        Assert.Equal((refuses ? "CPU 1" : "CPU 2–3") + " · 1 个进程 · game.exe", context.Row("game.exe").Note);

        UiLanguageService.Current.SetLanguage("en-US");
        context.Panel.Remove();
        context.Settle();
        Assert.Equal("Removed; 1 process could not be confirmed, so restart that program", context.Panel.Status.Text);
        UiLanguageService.Current.SetLanguage("zh-CN");
    });

    [Fact]
    public void CoresThatCouldNotBeReadBack_AreCalledUnconfirmed_UntilTheyAreRead() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        context.Open();
        context.Select("app.exe");
        context.Choose(3, 3);
        app.AnswersNothing = true;

        context.Panel.Assign();
        context.Settle();

        Assert.Equal(8UL, app.Cores);
        Assert.Equal(new PageStatus("1 个进程里有 1 个未能确认使用所选核心", PageStatusKind.Attention), context.Panel.Status);
        Assert.Equal(("CPU 3 · 1 个进程未确认生效", AssignmentState.Problem), (context.Row("app.exe").Note, context.Row("app.exe").State));

        // The next look. In use, the timer does it every three seconds.
        app.AnswersNothing = false;
        context.Panel.SetPage(open: true, windowShown: false);
        context.Open();
        Assert.Equal(("CPU 3 · 1 个进程", AssignmentState.Placed), (context.Row("app.exe").Note, context.Row("app.exe").State));
    });

    [Fact]
    public void AProblemOfOneStep_IsStillTold_WhenTheNextFollowsAtOnce() => Run(context =>
    {
        var one = context.Windows.Start("one.exe");
        context.Windows.Start("two.exe");
        context.Store.Save(new(true, [new("one.exe", [1])]));
        context.Restart();
        context.Open();
        one.Protected = true;

        context.Select("one.exe");
        context.Panel.Remove();
        context.Select("two.exe");
        context.Choose(3, 4);
        context.Panel.Assign();
        context.Settle();

        Assert.Equal(new PageStatus("已应用到 1 个进程；有 1 个进程的核心未能确认，请重新打开相关程序", PageStatusKind.Attention), context.Panel.Status);
        // Only the last step is told, with what both of them left.
        Assert.Equal("Assigned: enabled=True, programs=2, processes=2, placed=1, refused=1", context.Log[^1]);
    });

    [Fact]
    public void WithoutTheListOfProcesses_RemovingStillGivesTheCoresBack() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        context.Store.Save(new(true, [new("app.exe", [1])]));
        context.Restart();
        context.Open();
        Assert.Equal(2UL, app.Cores);

        context.Select("app.exe");
        context.Windows.Silent = true;
        context.Panel.Remove();
        context.Settle();

        Assert.Equal(Everything, app.Cores);
        Assert.Equal("已取消分配", context.Panel.Status.Text);
    });

    [Fact]
    public void AfterTheListWasClosed_NoLoadIsShownForTheTimeInBetween() => Run(context =>
    {
        context.Windows.Start("app.exe");
        context.Open();
        context.Panel.IsEnabled = false;
        context.Settle();
        Assert.Equal("0.0%", context.Row("app.exe").LoadText);

        context.Panel.SetPage(open: false, windowShown: true);
        context.Settle();
        context.Open();

        Assert.Equal("", context.Row("app.exe").LoadText);
    });

    [Fact]
    public void AProgramThatEnded_CanStillBeAssigned_ForItsNextStart() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        context.Open();
        context.Select("app.exe");
        context.Windows.End(app);
        context.Choose(3, 3);
        context.Panel.Assign();
        context.Settle();
        Assert.Equal("已保存，程序启动后生效", context.Panel.Status.Text);
        Assert.Equal("CPU 3 · 未运行", context.Row("app.exe").Note);
    });

    [Fact]
    public void WhenSavingFails_ItStillTakesEffect_AndThePageSaysThatItIsNotSaved() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        context.Open();
        // A folder where the file belongs.
        Directory.CreateDirectory(context.FilePath + ".tmp");
        context.Select("app.exe");
        context.Choose(3, 3);
        context.Panel.Assign();
        context.Settle();

        Assert.Equal(8UL, app.Cores);
        Assert.Equal(PageStatusKind.Attention, context.Panel.Status.Kind);
        Assert.StartsWith("设置未保存：", context.Panel.Status.Text, StringComparison.Ordinal);
        Assert.EndsWith(", not saved", context.Log[^1], StringComparison.Ordinal);

        // It does not hide that a program has not got its cores back.
        app.Protected = true;
        context.Panel.Remove();
        context.Settle();
        Assert.Equal(PageStatusKind.Attention, context.Panel.Status.Kind);
        Assert.StartsWith("设置未保存：", context.Panel.Status.Text, StringComparison.Ordinal);
        Assert.EndsWith("；有 1 个进程的核心未能确认，请重新打开相关程序", context.Panel.Status.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void Closing_GivesEveryProgramItsCoresBack_AndKeepsTheAssignments() => Run(context =>
    {
        var app = context.Windows.Start("app.exe");
        context.Store.Save(new(true, [new("app.exe", [1])]));
        context.Restart();
        context.Settle();
        Assert.Equal(2UL, app.Cores);

        // As at exit: the UI thread waits and handles nothing more, even with a look still under way.
        context.Panel.SetPage(open: true, windowShown: true);
        context.Controller.Stop();
        Assert.True(Task.Run(async () => await context.Controller.DisposeAsync()).Wait(TimeSpan.FromSeconds(5)));
        context.Settle();

        Assert.Equal(Everything, app.Cores);
        Assert.Single(context.Saved.Assignments!);
    });

    [Fact]
    public void Icons_AreReadOnceForEachFile() => Run(context =>
    {
        context.Windows.Start("app.exe");
        context.Windows.Start("none.exe");
        context.Open();
        context.Panel.IsEnabled = false;
        context.Settle();
        Assert.Equal([@"C:\Apps\app.exe", @"C:\Apps\none.exe"], context.IconFiles.Order());
        Assert.Equal((true, false), (context.Row("app.exe").HasIcon, context.Row("none.exe").HasIcon));
        Assert.Equal("N", context.Row("none.exe").Initial);
    });

    private static void Run(Action<Context> test) => OfflineHomeWindow.RunOnSta(() =>
    {
        UiLanguageService.Current.SetLanguage("zh-CN");
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        using var context = new Context();
        test(context);
    });

    private sealed class Context : IDisposable
    {
        private static readonly ImageSource Icon = Freeze(new DrawingImage());
        private readonly string directory = Path.Combine(Path.GetTempPath(), "RevoHelper.Cores." + Guid.NewGuid().ToString("N"));

        public Context() => (Panel, Controller) = Create();

        public string FilePath => Path.Combine(directory, ProcessCoreController.FileName);
        public ProcessCoreSettingsStore Store => new(FilePath);
        public ProcessCoreSettings Saved => Store.Load();
        public FakeProcesses Windows { get; } = new();
        public ProcessCorePanelViewModel Panel { get; private set; }
        public ProcessCoreController Controller { get; private set; }
        public int ProgramLooks { get; private set; }
        public List<string> IconFiles { get; } = [];
        public List<string> Log { get; } = [];

        private (ProcessCorePanelViewModel, ProcessCoreController) Create()
        {
            var panel = new ProcessCorePanelViewModel();
            var names = new ProgramReader(Windows, () => { ProgramLooks++; return new HashSet<int>(); }, _ => null);
            return (panel, new(FilePath, panel, Windows, new NoTimes(), names,
                file => { IconFiles.Add(file); return Task.FromResult(file.Contains("app") ? Icon : null); }, (_, line) => Log.Add(line)));
        }

        public void Restart()
        {
            Controller.Stop();
            (Panel, Controller) = Create();
            Controller.Initialize();
        }

        public void Open()
        {
            Panel.SetPage(open: true, windowShown: true);
            Settle();
        }

        public ProgramRow Row(string program) => Panel.Programs.Single(row => row.Program == program);
        public void Select(string program) => Panel.Selected = Row(program);
        public void Choose(int first, int last)
        {
            Panel.ChooseNone();
            Panel.BeginDrag(Panel.Cores[first]);
            Panel.DragTo(Panel.Cores[last]);
            Panel.EndDrag();
        }

        /// <summary>Runs the dispatcher until the work under way has come back to it.</summary>
        public void Settle()
        {
            for (var round = 0; round < 6; round++)
            {
                Thread.Sleep(15);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Normal);
            }
        }

        public void Dispose()
        {
            Controller.Stop();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }

        private static ImageSource Freeze(ImageSource image) { image.Freeze(); return image; }

        private sealed class NoTimes : ICoreTimesSource { public IReadOnlyList<CoreTimes> Read() => []; }
    }
}
