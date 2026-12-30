using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.Core.Tests.Control.ProcessCores;

public sealed class ProcessCoreEngineTests
{
    private const ulong Small = 0x0003FC; // 2–9
    private const ulong Big = 0xC03C03; // 0, 1, 10–13, 22, 23
    private const ulong Everything = FakeProcesses.Everything;

    private readonly FakeProcesses windows = new();
    private readonly ProcessCoreEngine engine;

    public ProcessCoreEngineTests() => engine = new(windows);

    private static Dictionary<string, ulong> Choose(params (string Program, ulong Cores)[] choices) =>
        choices.ToDictionary(choice => choice.Program, choice => choice.Cores);

    [Fact]
    public void Apply_PlacesEveryProcessOfTheProgram_AndNoOther()
    {
        var edge = windows.Start("msedge.exe");
        var tab = windows.Start("MSEdge.EXE");
        var game = windows.Start("game.exe");

        var outcome = engine.Apply(Choose(("msedge.exe", Small)));

        Assert.Equal((Small, Small, Everything), (edge.Cores, tab.Cores, game.Cores));
        Assert.Equal(new CoreOutcome(2, 2, 0), Assert.Single(outcome).Value);
        Assert.Equal(0, game.Writes);
    }

    [Fact]
    public void Check_PlacesWhatStartedSince_AndWritesNothingTwice()
    {
        var first = windows.Start("QQ.exe");
        engine.Apply(Choose(("QQ.exe", Small)));
        var later = windows.Start("QQ.exe");

        engine.Check();
        engine.Check();

        Assert.Equal((Small, Small), (first.Cores, later.Cores));
        Assert.Equal((1, 1), (first.Writes, later.Writes));
    }

    [Fact]
    public void WithoutAChoice_NothingIsEvenListed()
    {
        windows.Start("QQ.exe");
        Assert.Empty(engine.Check());
        Assert.Empty(engine.Apply(Choose()));
        Assert.Equal(0, windows.Lists);
    }

    [Fact]
    public void AProgramThatIsNotRunning_IsReportedAsSuch()
    {
        Assert.Equal(CoreOutcome.NotRunning, engine.Apply(Choose(("game.exe", Big)))["GAME.EXE"]);
    }

    [Fact]
    public void Removing_GivesEachProcessItsOwnCoresBack()
    {
        var free = windows.Start("app.exe");
        var limited = windows.Start("app.exe", cores: 0x00FFFF);
        engine.Apply(Choose(("app.exe", Small)));

        engine.Apply(Choose());

        Assert.Equal((Everything, 0x00FFFFUL), (free.Cores, limited.Cores));
    }

    [Fact]
    public void Removing_LeavesWhatSomeoneElseSetSince()
    {
        var process = windows.Start("app.exe");
        engine.Apply(Choose(("app.exe", Small)));
        process.Cores = 0x1;

        engine.Apply(Choose());

        Assert.Equal(0x1UL, process.Cores);
    }

    [Fact]
    public void ANewChoice_MovesTheProcesses_AndStillGivesBackTheFirstCores()
    {
        var process = windows.Start("app.exe", cores: 0x00FFFF);
        engine.Apply(Choose(("app.exe", Small)));
        engine.Apply(Choose(("app.exe", Big)));
        Assert.Equal(Big, process.Cores);

        engine.Apply(Choose());

        Assert.Equal(0x00FFFFUL, process.Cores);
    }

    [Fact]
    public void AProcessThatMovesItselfBack_IsCorrectedSomeTimes_ThenLeftAloneUntilTheNextApply()
    {
        var process = windows.Start("stubborn.exe");
        engine.Apply(Choose(("stubborn.exe", Small)));

        for (var round = 0; round < ProcessCoreEngine.MaximumCorrections; round++)
        {
            process.Cores = Everything;
            Assert.Equal(new CoreOutcome(1, 1, 0), engine.Check()["stubborn.exe"]);
        }
        process.Cores = Everything;
        Assert.Equal(new CoreOutcome(1, 0, 0), engine.Check()["stubborn.exe"]);
        Assert.Equal(Everything, process.Cores);

        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Apply(Choose(("stubborn.exe", Small)))["stubborn.exe"]);
        Assert.Equal(Small, process.Cores);
    }

    [Fact]
    public void AProtectedProcess_IsCounted_AndNotAskedAgainUntilTheNextApply()
    {
        var open = windows.Start("game.exe");
        var guarded = windows.Start("game.exe");
        guarded.Protected = true;

        Assert.Equal(new CoreOutcome(2, 1, 1), engine.Apply(Choose(("game.exe", Big)))["game.exe"]);
        guarded.Protected = false;
        Assert.Equal(new CoreOutcome(2, 1, 1), engine.Check()["game.exe"]);
        Assert.Equal((Big, Everything), (open.Cores, guarded.Cores));

        Assert.Equal(new CoreOutcome(2, 2, 0), engine.Apply(Choose(("game.exe", Big)))["game.exe"]);
    }

    [Fact]
    public void WhatAProgramStarts_KeepsTheInheritedCores_AndGetsThemAllBackWithIt()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var game = windows.Start("game.exe", launcher);
        var helper = windows.Start("helper.exe", game);

        engine.Check();
        Assert.Equal((Small, 0), (game.Cores, game.Writes));

        engine.Apply(Choose());
        Assert.Equal((Everything, Everything, Everything), (launcher.Cores, game.Cores, helper.Cores));
    }

    [Fact]
    public void AfterTheLauncherHasClosed_ItsGameStillGetsTheCoresBack()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var game = windows.Start("game.exe", launcher);
        windows.End(launcher);
        engine.Check();

        engine.Apply(Choose());

        Assert.Equal(Everything, game.Cores);
    }

    [Fact]
    public void AChildFromBeforeTheChoice_OrWithOtherCores_IsNotTouched()
    {
        var launcher = windows.Start("launcher.exe");
        // Someone gave this one the very same cores, before the launcher had them.
        var before = windows.Start("before.exe", launcher, cores: Small);
        engine.Apply(Choose(("launcher.exe", Small)));
        var other = windows.Start("other.exe", launcher, cores: 0xF);

        engine.Apply(Choose());

        Assert.Equal((Small, 0xFUL), (before.Cores, other.Cores));
        Assert.Equal((0, 0), (before.Writes, other.Writes));
    }

    [Fact]
    public void AChildWithItsOwnChoice_LeavesTheInheritedCores_AndKeepsItsOwnWhenTheParentIsFreed()
    {
        var launcher = windows.Start("launcher.exe");
        var choices = Choose(("launcher.exe", Small), ("game.exe", Big));
        engine.Apply(choices);
        var game = windows.Start("game.exe", launcher);
        Assert.Equal(Small, game.Cores);

        engine.Check();
        Assert.Equal(Big, game.Cores);

        engine.Apply(Choose(("game.exe", Big)));
        Assert.Equal((Everything, Big), (launcher.Cores, game.Cores));

        // What it had when first seen came from the launcher's choice, so that is not given back.
        engine.Apply(Choose());
        Assert.Equal(Everything, game.Cores);
    }

    [Fact]
    public void AnExplicitChoiceOfAllCores_FreesAnInheritedLimit()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small), ("game.exe", Everything)));
        var game = windows.Start("game.exe", launcher);

        engine.Check();

        Assert.Equal((Small, Everything), (launcher.Cores, game.Cores));
    }

    [Fact]
    public void ANewChoice_TakesWhatInheritedTheOldOneAlong()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var game = windows.Start("game.exe", launcher);

        engine.Apply(Choose(("launcher.exe", Big)));
        Assert.Equal((Big, Big), (launcher.Cores, game.Cores));

        engine.Apply(Choose());
        Assert.Equal((Everything, Everything), (launcher.Cores, game.Cores));
    }

    [Fact]
    public void WhateverHappensInBetween_EveryoneWhoInheritedCoresIsFreedInTheEnd()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var updater = windows.Start("updater.exe", launcher);
        var game = windows.Start("game.exe", updater);
        var crashHandler = windows.Start("handler.exe", game);
        engine.Check();
        // The one between the launcher and the game is gone, and the one between the game and its helper gets a choice.
        windows.End(updater);
        engine.Apply(Choose(("launcher.exe", Small), ("game.exe", Big)));
        Assert.Equal((Big, Small), (game.Cores, crashHandler.Cores));

        engine.Release();

        Assert.Equal((Everything, Everything, Everything), (launcher.Cores, game.Cores, crashHandler.Cores));
    }

    [Fact]
    public void AChildWhoseCoresWereChangedLater_IsNeverTouched_EvenIfTheyThenMatch()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var free = windows.Start("free.exe", launcher, cores: Everything);
        var inherited = windows.Start("inherited.exe", launcher);
        engine.Check();
        free.Cores = Small;
        inherited.Cores = 0xF;

        engine.Apply(Choose(("launcher.exe", Big)));
        engine.Release();

        Assert.Equal((Small, 0), (free.Cores, free.Writes));
        Assert.Equal((0xFUL, 0), (inherited.Cores, inherited.Writes));
    }

    [Fact]
    public void TheClockBeingSetBack_DoesNotHideWhatAProgramStarted()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        windows.Now -= 900;
        var game = windows.Start("game.exe", launcher);
        engine.Check();

        engine.Release();

        Assert.Equal(Everything, game.Cores);
    }

    [Fact]
    public void WhatAVanishedHelperStarted_IsLeftAlone_AsItsOriginIsNotKnown()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var helper = windows.Start("helper.exe", launcher);
        var game = windows.Start("game.exe", helper);
        windows.End(helper);
        engine.Check();

        engine.Apply(Choose(("launcher.exe", Big)));
        engine.Release();

        Assert.Equal((Small, 0), (game.Cores, game.Writes));
    }

    [Fact]
    public void AProgramThatMerelyHasTheSameCores_IsNeverTouched()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small), ("other.exe", Big)));
        // One started by something unknown, and one that the launcher started but that has another choice's cores.
        var stranger = windows.Start("stranger.exe", cores: Small);
        var moved = windows.Start("moved.exe", launcher, cores: Big);
        engine.Check();

        engine.Apply(Choose(("launcher.exe", 0xF), ("other.exe", Big)));
        engine.Release();

        Assert.Equal((Small, 0), (stranger.Cores, stranger.Writes));
        Assert.Equal((Big, 0), (moved.Cores, moved.Writes));
    }

    [Fact]
    public void WindowsOwnPrograms_AreNeverChanged_ButWhatTheyStartFollows()
    {
        var codex = windows.Start("codex.exe");
        var sameName = windows.Start("codex.exe", partOfWindows: true);
        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Apply(Choose(("codex.exe", Small)))["codex.exe"]);
        var shell = windows.Start("powershell.exe", codex, partOfWindows: true);
        engine.Check();
        var tool = windows.Start("node.exe", shell);
        engine.Check();
        Assert.Equal((Small, Small, Everything), (shell.Cores, tool.Cores, sameName.Cores));

        Assert.Empty(engine.Apply(Choose()));

        Assert.Equal((Everything, Everything, Small), (codex.Cores, tool.Cores, shell.Cores));
        // The shell is still open, and starts something more.
        var later = windows.Start("python.exe", shell);
        engine.Release();
        Assert.Equal(Everything, later.Cores);
        Assert.Equal((0, 0), (shell.Writes, sameName.Writes));
    }

    [Fact]
    public void TheCoresAProgramHadBefore_AreWhatItGetsBack()
    {
        var byItself = windows.Start("itself.exe", cores: Small);
        var first = windows.Start("first.exe");
        var second = windows.Start("second.exe", cores: Small);

        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Apply(Choose(("itself.exe", Small), ("first.exe", Small)))["itself.exe"]);
        engine.Apply(Choose(("itself.exe", Small), ("first.exe", Small), ("second.exe", Big)));
        engine.Apply(Choose());

        Assert.Equal((Small, 0), (byItself.Cores, byItself.Writes));
        Assert.Equal((Everything, Small), (first.Cores, second.Cores));
    }

    [Fact]
    public void WhatSomeoneElseSetSince_IsCorrected_AndIsWhatItGetsBack()
    {
        // Some games use a single core for a moment when they start, then all of them again.
        var game = windows.Start("game.exe", cores: 1);
        engine.Apply(Choose(("game.exe", Big)));
        game.Cores = Everything;

        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Check()["game.exe"]);
        Assert.Equal(Big, game.Cores);
        var started = windows.Start("helper.exe", game);
        engine.Apply(Choose());

        Assert.Equal((Everything, Everything), (game.Cores, started.Cores));
    }

    [Theory]
    [InlineData(Big, 1)] // Just what the user chooses next: nothing needs to be written, so nothing is ours.
    [InlineData(0x55UL, 3)]
    public void WhatSomeoneElseSetRightBeforeANewChoice_IsWhatItGetsBack(ulong set, int writes)
    {
        var app = windows.Start("app.exe");
        engine.Apply(Choose(("app.exe", Small)));
        app.Cores = set;

        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Apply(Choose(("app.exe", Big)))["app.exe"]);
        Assert.Equal(Big, app.Cores);
        Assert.Empty(engine.Apply(Choose()));

        Assert.Equal((set, writes), (app.Cores, app.Writes));
    }

    [Fact]
    public void WhatMovedAlong_ButCouldNotBeReadBack_IsReported_AndStillGivenBack()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var game = windows.Start("game.exe", launcher);
        engine.Check();
        game.AnswersNothing = true;

        Assert.Equal(new CoreOutcome(1, 0, 1), engine.Apply(Choose(("launcher.exe", Big)))["game.exe"]);
        Assert.Equal(new CoreOutcome(1, 0, 1), engine.Check()["game.exe"]);
        Assert.Equal(Big, game.Cores);
        game.AnswersNothing = false;

        Assert.Equal(0, engine.Release());
        Assert.Equal((Everything, Everything), (launcher.Cores, game.Cores));
    }

    [Fact]
    public void CoresGivenBack_ButNotReadBack_AreReported_UntilTheyAreKnown()
    {
        var app = windows.Start("app.exe");
        engine.Apply(Choose(("app.exe", Small)));
        app.AnswersNothing = true;

        Assert.Equal(new CoreOutcome(1, 0, 1), Assert.Single(engine.Apply(Choose())).Value);
        app.AnswersNothing = false;
        Assert.Empty(engine.Apply(Choose()));

        Assert.Equal((Everything, 2), (app.Cores, app.Writes));
    }

    [Fact]
    public void WhatAnotherToolSetsRightAfterwards_IsNotTakenForOurs()
    {
        var process = windows.Start("app.exe");
        process.AfterWrite = other => other.Cores = Big;

        Assert.Equal(new CoreOutcome(1, 0, 0), engine.Apply(Choose(("app.exe", Small)))["app.exe"]);
        for (var look = 0; look < 20; look++) engine.Check();
        engine.Apply(Choose());

        Assert.Equal((Big, 1 + ProcessCoreEngine.MaximumCorrections), (process.Cores, process.Writes));
    }

    [Fact]
    public void CoresThatCannotBeReadBack_DoNotCountAsPlaced_ButAreGivenBack()
    {
        var process = windows.Start("app.exe");
        process.AnswersNothing = true;
        Assert.Equal(new CoreOutcome(1, 0, 0), engine.Apply(Choose(("app.exe", Small)))["app.exe"]);
        process.AnswersNothing = false;
        Assert.Equal(new CoreOutcome(1, 1, 0), engine.Check()["app.exe"]);

        Assert.Equal(0, engine.Release());
        Assert.Equal(Everything, process.Cores);
    }

    [Fact]
    public void AProtectionLoadedAfterwards_IsReported_UntilTheCoresCanBeGivenBack()
    {
        var game = windows.Start("game.exe");
        engine.Apply(Choose(("game.exe", Big)));
        game.Protected = true;

        Assert.Equal(new CoreOutcome(1, 0, 1), Assert.Single(engine.Apply(Choose())).Value);
        game.Protected = false;
        // Only asked again when the user applies something, and at the end.
        Assert.Equal(new CoreOutcome(1, 0, 1), Assert.Single(engine.Check()).Value);
        Assert.Equal(Big, game.Cores);
        Assert.Empty(engine.Apply(Choose()));
        Assert.Equal(Everything, game.Cores);
    }

    [Fact]
    public void Release_TellsWhatDidNotAllowIt()
    {
        var game = windows.Start("game.exe");
        var app = windows.Start("app.exe");
        engine.Apply(Choose(("game.exe", Big), ("app.exe", Small)));
        game.Protected = true;

        Assert.Equal(1, engine.Release());

        Assert.Equal((Big, Everything), (game.Cores, app.Cores));
    }

    [Fact]
    public void WithoutTheListOfProcesses_NothingIsForgotten_AndTheCoresAreGivenBack()
    {
        var launcher = windows.Start("launcher.exe");
        engine.Apply(Choose(("launcher.exe", Small)));
        var helper = windows.Start("helper.exe", launcher);
        engine.Check();

        windows.Silent = true;
        engine.Check();
        Assert.Empty(engine.Apply(Choose()));

        Assert.Equal((Everything, Everything), (launcher.Cores, helper.Cores));
    }

    [Fact]
    public void AProcessNumberUsedAgain_IsAnotherProcess()
    {
        var desktop = windows.Start("explorer.exe");
        var first = windows.Start("app.exe", desktop, id: 500);
        engine.Apply(Choose(("app.exe", Small)));
        windows.End(first);
        var second = windows.Start("other.exe", desktop, cores: Small, id: 500);
        var child = windows.Start("child.exe", second);

        engine.Apply(Choose());

        Assert.Equal((Small, 0), (second.Cores, second.Writes));
        Assert.Equal((Small, 0), (child.Cores, child.Writes));
    }

    [Fact]
    public void Release_FreesEverything_AndIgnoresAnApplyStillOnItsWay()
    {
        var process = windows.Start("app.exe");
        engine.Apply(Choose(("app.exe", Small)));

        engine.Release();
        engine.Apply(Choose(("app.exe", Small)));
        engine.Check();

        Assert.Equal(Everything, process.Cores);
        Assert.Equal(2, process.Writes);
    }

    [Fact]
    public void CoresThisMachineDoesNotHave_AreLeftOut()
    {
        var process = windows.Start("app.exe");
        engine.Apply(Choose(("app.exe", 0xFF000003), ("other.exe", 0xFF000000)));
        Assert.Equal(0x3UL, process.Cores);

        Assert.DoesNotContain("other.exe", engine.Check().Keys);
    }
}
