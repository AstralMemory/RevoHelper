using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoHelper.App.Controls;
using RevoHelper.App.Presentation;
using RevoHelper.App.ProcessCores;
using RevoHelper.App.Tests.Presentation;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.Tests.ProcessCores;

/// <summary>The page in the real window, laid out but never shown.</summary>
[Collection("Display language")]
public sealed class ProcessCorePageTests
{
    [Theory]
    [InlineData(4, 4, 1)]
    [InlineData(8, 4, 2)]
    [InlineData(12, 4, 3)]
    [InlineData(16, 4, 4)]
    [InlineData(20, 5, 4)]
    [InlineData(22, 6, 4)]
    [InlineData(24, 6, 4)]
    [InlineData(28, 7, 4)]
    [InlineData(32, 8, 4)]
    [InlineData(64, 8, 8)]
    public void Shape_FitsEveryProcessor(int cells, int columns, int rows) => Assert.Equal((columns, rows), CoreGridPanel.Shape(cells));

    [Theory]
    [InlineData(1, 24)]
    [InlineData(1.25, 24)]
    [InlineData(1.25, 32)]
    [InlineData(1.5, 14)]
    [InlineData(1.75, 64)]
    public void Cells_StandOnWholePixels_WithEqualGaps(double scale, int count) => OfflineHomeWindow.RunOnSta(() =>
    {
        var panel = new CoreGridPanel { UseLayoutRounding = true };
        for (var index = 0; index < count; index++) panel.Children.Add(new Border());
        VisualTreeHelper.SetRootDpi(panel, new DpiScale(scale, scale));
        var size = new Size(Math.Round(542 * scale) / scale, Math.Round(338 * scale) / scale);
        panel.Measure(size);
        panel.Arrange(new Rect(size));

        var (columns, _) = CoreGridPanel.Shape(count);
        var places = panel.Children.OfType<Border>().Select(child => new Rect(child.TranslatePoint(default, panel), child.RenderSize)).ToArray();
        Assert.All(places, place => Assert.Equal(Math.Round(place.X * scale), place.X * scale, 6));
        var gap = Math.Round(4 * scale, MidpointRounding.AwayFromZero);
        for (var index = 0; index < count; index++)
        {
            if (index % columns > 0) Assert.Equal(gap, (places[index].Left - places[index - 1].Right) * scale, 6);
            if (index >= columns) Assert.Equal(gap, (places[index].Top - places[index - columns].Bottom) * scale, 6);
        }
        Assert.True(places.Max(place => place.Width) - places.Min(place => place.Width) <= 1.000001 / scale);
        Assert.True(places.Max(place => place.Right) <= size.Width + 0.001 && places.Max(place => place.Bottom) <= size.Height + 0.001);
    });

    // The user wanted no animation: what is drawn moves on by whole pixels and is otherwise the same picture.
    [Theory]
    [InlineData(1, 2)]
    [InlineData(1.25, 2)]
    [InlineData(1.5, 2)]
    [InlineData(2, 3)]
    public void Graph_MovesByWholePixels(double scale, int step) => OfflineHomeWindow.RunOnSta(() =>
    {
        var trace = new LoadTrace();
        var random = new Random(3);
        for (var index = 0; index < 100; index++) trace.Add(random.Next(101));
        var graph = new LoadGraph { Trace = trace, Stroke = Brushes.Black, Width = 80, Height = 40 };
        VisualTreeHelper.SetRootDpi(graph, new DpiScale(scale, scale));
        graph.Measure(new Size(80, 40));
        graph.Arrange(new Rect(0, 0, 80, 40));
        var before = Draw(graph, scale, out var width, out var height);
        trace.Add(random.Next(101));
        graph.Tick++;
        graph.UpdateLayout();
        var after = Draw(graph, scale, out _, out _);

        Assert.Contains(before, value => value != 0);
        // The two newest pieces of the line meet the last pixels, so those are drawn anew.
        for (var y = 0; y < height; y++)
            for (var x = step; x < width - 3 * step; x++)
                Assert.Equal(before[y * width + x], after[y * width + x - step]);
    });

    [Fact]
    public void TheTab_PutsTheProcessorsInTheHomePagesPlace_AndTakesThemBack() => WithWindow((window, vm) =>
    {
        vm.OpenPerformance();
        var home = new[] { "HomeModes", "HomeDevices", "HomeEntries" }.Select(name => Find<FrameworkElement>(window, name)).ToArray();
        var page = new[] { "CorePane", "ProcessCoresPart" }.Select(name => Find<FrameworkElement>(window, name)).ToArray();
        void AssertShown(bool cores)
        {
            Flush();
            Assert.Equal(cores, vm.ProcessCores.IsOpen);
            Assert.All(home, part => Assert.Equal(cores ? Visibility.Collapsed : Visibility.Visible, part.Visibility));
            Assert.All(page, part => Assert.Equal(cores ? Visibility.Visible : Visibility.Collapsed, part.Visibility));
        }

        AssertShown(cores: false);
        Find<RadioButton>(window, "PerformanceCoresTab").IsChecked = true;
        AssertShown(cores: true);
        // The window was never shown, so nothing is read.
        Assert.False(vm.ProcessCores.IsShown);
        Assert.Equal("让程序只在选中的核心上运行", vm.DrawerSubtitle);
        Assert.False(vm.HasDrawerNotice);
        Find<RadioButton>(window, "PerformanceGpuTab").IsChecked = true;
        AssertShown(cores: false);
        Find<RadioButton>(window, "PerformanceCoresTab").IsChecked = true;
        vm.CloseDrawer();
        AssertShown(cores: false);
        // The page opens again where it was left; any other page shows the home page beside it.
        vm.OpenPerformance();
        AssertShown(cores: true);
        vm.OpenSettings();
        AssertShown(cores: false);
    });

    [Fact]
    public void TheHeader_ShowsWhatThisPartReports_AndOnlyWhileItIsOpen() => WithWindow((window, vm) =>
    {
        vm.OpenPerformance();
        var usual = vm.DrawerSubtitle;
        Find<RadioButton>(window, "PerformanceCoresTab").IsChecked = true;
        vm.ProcessCores.Report("已应用到 3 个进程", PageStatusKind.Done);
        Assert.Equal(("已应用到 3 个进程", ""), (vm.DrawerSubtitle, vm.DrawerNotice));
        vm.ProcessCores.Report("2 个没能设置", PageStatusKind.Attention);
        Assert.Equal(("让程序只在选中的核心上运行", "2 个没能设置"), (vm.DrawerSubtitle, vm.DrawerNotice));
        Find<RadioButton>(window, "PerformanceCpuTab").IsChecked = true;
        Assert.Equal((usual, ""), (vm.DrawerSubtitle, vm.DrawerNotice));
    });

    [Fact]
    public void TheList_KeepsItsSelection_WhileRowsMove() => WithWindow((window, vm) =>
    {
        vm.OpenPerformance();
        var panel = vm.ProcessCores;
        panel.UseCores(0xFF);
        Find<RadioButton>(window, "PerformanceCoresTab").IsChecked = true;
        ProgramFacts Program(string name, bool open) => new(name + ".exe", name, null, 1, null, 0xFF, open);
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), [Program("a", false), Program("b", false), Program("c", false), Program("d", false)]);
        Arrange(window, vm);
        var list = Find<ListBox>(window, "ProgramList");
        list.SelectedIndex = 2;
        Assert.Equal("c.exe", panel.Selected?.Program);
        panel.ChooseAll();

        // It opens a window and moves to the top; others end, start and move too.
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), [Program("e", true), Program("c", true), Program("b", false), Program("d", true)]);
        Flush();

        Assert.Equal(["c.exe", "d.exe", "e.exe", "b.exe"], panel.Programs.Select(row => row.Program));
        Assert.Equal("c.exe", panel.Selected?.Program);
        Assert.Same(panel.Selected, list.SelectedItem);
        Assert.All(panel.Cores, core => Assert.True(core.IsChosen));

        list.SelectedIndex = 3;
        Assert.Equal("b.exe", panel.Selected?.Program);
        Assert.All(panel.Cores, core => Assert.False(core.IsChosen));
    });

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void EveryProcessor_HasACell_ThatCanBeTurnedOverOnceAProgramIsChosen(int count) => WithWindow((window, vm) =>
    {
        vm.OpenPerformance();
        var panel = vm.ProcessCores;
        panel.UseCores(CoreSet.All(count));
        Find<RadioButton>(window, "PerformanceCoresTab").IsChecked = true;
        panel.ShowPrograms(new Dictionary<string, CoreOutcome>(), [new("app.exe", "app", null, 1, null, null, true)]);
        Arrange(window, vm);

        var cells = Descendants(Find<ItemsControl>(window, "CoreCells")).OfType<ToggleButton>().ToArray();
        Assert.Equal(count, cells.Length);
        Assert.All(cells, cell => Assert.False(cell.IsEnabled));
        panel.Selected = panel.Programs[0];
        Flush();
        Assert.All(cells, cell => Assert.True(cell.IsEnabled && cell.ActualWidth > 40 && cell.ActualHeight > 24));
        cells[3].IsChecked = true;
        Assert.True(panel.Cores[3].IsChosen);
        Assert.True(panel.CanAssign);
        Assert.True(Find<Button>(window, "ApplyCoreAssignmentButton").IsEnabled);
    });

    private static uint[] Draw(Visual visual, double scale, out int width, out int height)
    {
        (width, height) = ((int)(80 * scale), (int)(40 * scale));
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static T Find<T>(Window window, string name) where T : class => Assert.IsAssignableFrom<T>(window.FindName(name));

    private static void Arrange(MainWindow window, MainWindowViewModel vm)
    {
        var root = Assert.IsType<Viewbox>(window.Content);
        var size = new Size(940, WindowScaleGeometry.LogicalHeight);
        typeof(MainWindow).GetMethod("OpenDrawer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
        root.Measure(size);
        root.Arrange(new Rect(size));
        Flush();
        root.UpdateLayout();
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void WithWindow(Action<MainWindow, MainWindowViewModel> test) => OfflineHomeWindow.RunOnSta(() =>
    {
        UiLanguageService.Current.SetLanguage("zh-CN");
        var vm = OfflineHomeWindow.CreateViewModel("zh-CN");
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try { test(window, vm); }
        finally { window.Close(); vm.Experiments.Dispose(); }
    });
}
