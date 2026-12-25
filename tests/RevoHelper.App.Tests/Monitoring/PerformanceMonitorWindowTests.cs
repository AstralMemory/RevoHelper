using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using RevoHelper.App.Monitoring;
using RevoHelper.App.Settings;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class PerformanceMonitorWindowTests
{
    [Theory]
    [InlineData(-1, 8)]
    [InlineData(0, 10)]
    [InlineData(1, 12)]
    [InlineData(2, 15)]
    [InlineData(3, 18)]
    [InlineData(4, 21)]
    public void FontPresets_KeepTheBoldMeterAtSixDefinedSizes(int preset, double expected) => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.ApplyPreferences(new(SizePreset: preset));
            Assert.Equal(expected, window.FontSize);
            Assert.Equal(FontWeights.Bold, window.FontWeight);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LockedWindow_IsClickThroughAndNonActivating_AndUnlockRestoresInput() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            var original = GetWindowLongPtr(handle, -20).ToInt64();
            window.ApplyPreferences(new(IsPositionLocked: true));

            var locked = GetWindowLongPtr(handle, -20).ToInt64();
            Assert.NotEqual(0, locked & 0x00080000); // WPF layered surface.
            Assert.NotEqual(0, locked & 0x00000020); // Mouse input passes to underlying windows.
            Assert.NotEqual(0, locked & 0x08000000); // Does not activate on click.
            Assert.False(window.IsHitTestVisible);

            window.ApplyPreferences(new(IsPositionLocked: false));
            var unlocked = GetWindowLongPtr(handle, -20).ToInt64();
            Assert.Equal(original & 0x08000020, unlocked & 0x08000020);
            Assert.True(window.IsHitTestVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LockSetBeforeSourceInitialization_IsAppliedToTheCreatedHiddenHandle() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.ApplyPreferences(new(IsPositionLocked: true));
            var handle = new WindowInteropHelper(window).EnsureHandle();
            Assert.NotEqual(0, GetWindowLongPtr(handle, -20).ToInt64() & 0x08000020);
            Assert.False(window.IsHitTestVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NewNumbers_ReplaceTextInPlace_ButANewLayoutRearranges() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            var items = new HashSet<MonitorItem>(PerformanceMonitorSettings.DefaultItems);
            window.SetView(MonitorLineFormatter.Build(new(null, 60, 50), items, MonitorLayout.Vertical));
            var grid = Assert.IsType<Grid>(Assert.IsType<Border>(window.Content).Child);
            var before = grid.Children.Cast<TextBlock>().ToArray();
            Assert.Equal(before.Length, grid.RowDefinitions.Count);
            Assert.Single(grid.ColumnDefinitions);

            window.SetView(MonitorLineFormatter.Build(new(null, 144, 98), items, MonitorLayout.Vertical));
            Assert.Equal(before, grid.Children.Cast<TextBlock>());
            Assert.Contains(before, block => Text(block) == "FPS  144 | 98");

            window.SetView(MonitorLineFormatter.Build(new(null, 144, 98), items, MonitorLayout.Horizontal));
            var line = Assert.Single(grid.Children.Cast<TextBlock>());
            Assert.StartsWith("FPS 144 | 98    CPU:", Text(line));
            Assert.Single(grid.RowDefinitions);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NothingChosen_SaysSoInsteadOfAnEmptyBox() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.SetView(MonitorLineFormatter.Build(new(null, 60), new HashSet<MonitorItem>(), MonitorLayout.Vertical));
            var grid = Assert.IsType<Grid>(Assert.IsType<Border>(window.Content).Child);
            Assert.Contains(Text(Assert.Single(grid.Children.Cast<TextBlock>())), new[] { "未选择显示内容", "No readings selected" });
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ColumnGaps_FollowTheFontSize() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.ApplyPreferences(new(SizePreset: 1));
            window.SetView(MonitorLineFormatter.Build(new(null, 60), new HashSet<MonitorItem>(PerformanceMonitorSettings.DefaultItems),
                MonitorLayout.TwoRows));
            var grid = Assert.IsType<Grid>(Assert.IsType<Border>(window.Content).Child);
            TextBlock At(int row, int column) => grid.Children.Cast<TextBlock>().Single(block => Grid.GetRow(block) == row && Grid.GetColumn(block) == column);
            Assert.Equal(12 * 0.9, At(0, 1).Margin.Left, 6);
            Assert.Equal(12 * 2.2, At(0, 2).Margin.Left, 6);

            window.ApplyPreferences(new(SizePreset: 3));
            Assert.Equal(18 * 0.9, At(0, 1).Margin.Left, 6);
            Assert.Equal(18 * 2.2, At(0, 2).Margin.Left, 6);
            Assert.Equal(0, At(0, 0).Margin.Left);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ColumnLayouts_OnlyWiden_SoAShorterValueDoesNotMoveTheColumnsAfterIt() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            var items = new HashSet<MonitorItem>(PerformanceMonitorSettings.DefaultItems);
            RevoHelper.Core.Telemetry.HardwareTelemetrySnapshot Cpu(double usage) => new(DateTimeOffset.UtcNow,
                [new(RevoHelper.Core.Dashboard.DeviceKind.Cpu, "CPU", usage, 50, 20, 4000)]);
            var grid = Assert.IsType<Grid>(Assert.IsType<Border>(window.Content).Child);

            // CPU usage sits in the fifth column of the two rows.
            window.SetView(MonitorLineFormatter.Build(new(Cpu(9), 60), items, MonitorLayout.TwoRows));
            var narrow = grid.ColumnDefinitions[4].MinWidth;
            var narrowPanel = grid.MinWidth;
            window.SetView(MonitorLineFormatter.Build(new(Cpu(100), 60), items, MonitorLayout.TwoRows));
            var wide = grid.ColumnDefinitions[4].MinWidth;
            var widePanel = grid.MinWidth;
            window.SetView(MonitorLineFormatter.Build(new(Cpu(9), 60), items, MonitorLayout.TwoRows));

            Assert.True(wide > narrow, "The usage column widens for \"100 %\".");
            Assert.True(widePanel > narrowPanel, "The panel widens with it.");
            Assert.Equal(wide, grid.ColumnDefinitions[4].MinWidth);
            Assert.Equal(widePanel, grid.MinWidth);

            // One column holds the width of its longest line as well, so a panel at the right edge stands still.
            window.SetView(MonitorLineFormatter.Build(new(Cpu(9), 144, 98), items, MonitorLayout.Vertical));
            var column = grid.MinWidth;
            Assert.InRange(column, 1, narrowPanel);
            window.SetView(MonitorLineFormatter.Build(new(Cpu(9), 9, 8), items, MonitorLayout.Vertical));
            Assert.Equal(column, grid.MinWidth);
            window.SetView(MonitorLineFormatter.Build(new(Cpu(9), 60), items, MonitorLayout.Horizontal));
            Assert.Equal(0, grid.MinWidth);
        }
        finally { window.Close(); }
    });

    private static string Text(TextBlock block) => string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text));

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "The hidden-window check did not complete.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Fact]
    public void GroupGaps_OfTheColumn_FollowTheFontSize() => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.ApplyPreferences(new(SizePreset: 1));
            window.SetView(MonitorLineFormatter.Build(new(null, 60), new HashSet<MonitorItem>(PerformanceMonitorSettings.DefaultItems),
                MonitorLayout.Vertical));
            var grid = Assert.IsType<Grid>(Assert.IsType<Border>(window.Content).Child);
            double Above(string text) => grid.Children.Cast<TextBlock>().Single(block => Text(block) == text).Margin.Top;
            Assert.Equal(6, Above("CPU"), 6);
            Assert.Equal(6, Above("RAM"), 6);

            window.ApplyPreferences(new(SizePreset: -1));
            Assert.Equal(4, Above("GPU"), 6);
            Assert.Equal(0, grid.Children.Cast<TextBlock>().First().Margin.Top);
        }
        finally { window.Close(); }
    });

    // Shown only over a full-screen program, it would be of no use below that program.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void OnlyInFullScreen_StaysOnTopWhateverTheSwitchAboveSays(bool alwaysOnTop, bool onlyInFullScreen, bool expected) => OnSta(() =>
    {
        var window = new PerformanceMonitorWindow();
        try
        {
            window.ApplyPreferences(new(AlwaysOnTop: alwaysOnTop, OnlyInFullScreen: onlyInFullScreen));
            Assert.Equal(expected, window.Topmost);
        }
        finally { window.Close(); }
    });

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    // A game that makes its own window topmost covers the overlay; an ordinary window cannot.
    [Theory]
    [InlineData(true, true, true)]      // topmost game above us: raise
    [InlineData(true, false, false)]    // topmost window already below us
    [InlineData(false, true, false)]    // ordinary window
    public void OverlayIsRaisedOnlyOverATopmostForegroundWindowAboveIt(bool topmost, bool above, bool expected)
    {
        IntPtr self = 10, game = 20, other = 30;
        var order = above ? new[] { other, game, self } : new[] { other, self, game };   // top to bottom
        IntPtr Previous(IntPtr window) { var i = Array.IndexOf(order, window); return i > 0 ? order[i - 1] : IntPtr.Zero; }
        Assert.Equal(expected, RevoHelper.App.Monitoring.MonitorZOrder.ShouldRaise(self, game, _ => topmost, Previous));
    }
}
