using RevoHelper.App.Monitoring;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class FullScreenWatchTests
{
    private static readonly PixelRect Screen = new(0, 0, 2560, 1600);
    private static readonly PixelRect AboveTaskbar = new(0, 0, 2560, 1540);
    private static readonly PixelRect SecondScreen = new(2560, 0, 4480, 1080);

    private static ScreenWindow Window(PixelRect content, PixelRect? work = null, bool framedMaximized = false,
        bool system = false, int screen = 1) =>
        new(screen, screen == 1 ? Screen : SecondScreen, work ?? AboveTaskbar, content, framedMaximized, system);

    [Fact]
    public void AWindowCoveringTheWholeScreen_IsFullScreen()
    {
        Assert.True(Window(Screen).FillsScreen);
        // Some games keep a frame and push it past the edges.
        Assert.True(Window(new(-8, -31, 2568, 1608)).FillsScreen);
        // A screen with another scaling: Windows rounds the coordinates.
        Assert.True(Window(new(1, 0, 2559, 1599)).FillsScreen);
    }

    [Fact]
    public void OrdinaryWindows_AreNot()
    {
        Assert.False(Window(new(200, 100, 1800, 1200)).FillsScreen);
        // Maximized above the taskbar, with or without a title bar of its own.
        Assert.False(Window(new(0, 0, 2560, 1540), framedMaximized: true).FillsScreen);
        Assert.False(Window(new(0, 30, 2560, 1540), framedMaximized: true).FillsScreen);
    }

    [Fact]
    public void AMaximizedWindow_OnAScreenWithoutAVisibleTaskbar_IsNot()
    {
        // The taskbar hides itself, or this is a second screen without one: the browser covers everything, still with tabs.
        Assert.False(Window(Screen, work: Screen, framedMaximized: true).FillsScreen);
        // A borderless game there has no frame.
        Assert.True(Window(Screen, work: Screen).FillsScreen);
        // With the taskbar visible, only a full-screen window can cover it, whatever styles it keeps.
        Assert.True(Window(Screen, framedMaximized: true).FillsScreen);
    }

    [Fact]
    public void TheDesktopTheStartMenuAndScreenshotCovers_AreNot() =>
        Assert.False(Window(Screen, system: true).FillsScreen);

    [Fact]
    public void FollowsTheWindowInFront_AndNothingInFrontChangesNothing()
    {
        var context = new Context();
        context.Windows[10] = Window(Screen);
        context.Windows[20] = Window(new(200, 100, 1800, 1200));

        context.Front = 20;
        Assert.False(context.Watch.IsFullScreen(99));
        context.Front = 10;
        Assert.True(context.Watch.IsFullScreen(99));
        context.Front = 0;
        Assert.Null(context.Watch.IsFullScreen(99));
        // Alt+Tab to an ordinary window on the same screen, over the game.
        context.Front = 20;
        Assert.False(context.Watch.IsFullScreen(99));
    }

    [Fact]
    public void ClickingTheMonitorItself_DoesNotEndTheGamesFullScreen()
    {
        var context = new Context();
        context.Windows[10] = Window(Screen);
        context.Windows[99] = Window(new(0, 0, 300, 40), system: true);
        // Nothing was full screen before: the monitor in front does not make it so.
        context.Front = 99;
        Assert.False(context.Watch.IsFullScreen(99));

        context.Front = 10;
        Assert.True(context.Watch.IsFullScreen(99));
        context.Front = 99;
        Assert.True(context.Watch.IsFullScreen(99));
        // The game was closed or minimized meanwhile.
        context.Windows.Remove(10);
        Assert.False(context.Watch.IsFullScreen(99));
    }

    [Fact]
    public void WorkingOnAnotherScreen_LeavesTheGameFullScreenOnItsOwn()
    {
        var context = new Context();
        context.Windows[10] = Window(Screen);
        context.Windows[30] = Window(new(2700, 100, 3700, 900), screen: 2);
        context.Windows[20] = Window(new(200, 100, 1800, 1200));
        context.Front = 10;
        Assert.True(context.Watch.IsFullScreen(99));

        context.Front = 30;
        Assert.True(context.Watch.IsFullScreen(99));
        // An ordinary window over the game, on its own screen, ends it; going back to the second screen does not revive it.
        context.Front = 20;
        Assert.False(context.Watch.IsFullScreen(99));
        context.Front = 30;
        Assert.False(context.Watch.IsFullScreen(99));
    }

    [Fact]
    public void AskingWindowsItself_AnswersWithoutFailing()
    {
        // Read-only calls about whatever is in front while the tests run; only that they work is checked here.
        var watch = FullScreenWatch.OnWindows();
        for (var step = 0; step < 3; step++) _ = watch.IsFullScreen(IntPtr.Zero);
    }

    private sealed class Context
    {
        public Dictionary<IntPtr, ScreenWindow> Windows { get; } = [];
        public IntPtr Front { get; set; }
        public FullScreenWatch Watch { get; }
        public Context() => Watch = new(() => Front, window => Windows.GetValueOrDefault(window));
    }
}
