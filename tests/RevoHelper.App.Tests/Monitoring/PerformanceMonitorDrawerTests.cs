using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoHelper.Core.Monitoring;
using System.Windows.Threading;
using System.Xml.Linq;
using RevoHelper.App.Monitoring;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Monitoring;

[Collection("Display language")]
public sealed class PerformanceMonitorDrawerTests
{
    [Fact]
    public void Snapshot2_MonitorSettingsUseExistingDrawerAndKeepExplicitProgramActions()
    {
        var document = XDocument.Load(Locate("src", "RevoHelper.App", "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
        var drawer = Named("PerformanceMonitorDrawerContent");
        Assert.Equal("{Binding Monitor}", (string?)drawer.Attribute("DataContext"));
        Assert.Equal("{StaticResource PageScrollStyle}", (string?)drawer.Attribute("Style"));
        var scrolling = document.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PageScrollStyle").Elements()
            .ToDictionary(setter => (string?)setter.Attribute("Property") ?? "", setter => (string?)setter.Attribute("Value"));
        Assert.Equal(("Auto", "Disabled"), (scrolling["VerticalScrollBarVisibility"], scrolling["HorizontalScrollBarVisibility"]));
        var positions = Named("MonitorPositionPresets").Descendants().Where(element => element.Name.LocalName == "RadioButton").ToArray();
        Assert.Equal(new[] { "TopLeft", "TopCenter", "TopRight", "BottomLeft", "BottomCenter", "BottomRight" },
            positions.Select(element => (string?)element.Attribute("Tag")));
        Assert.All(positions, element => Assert.Equal("MonitorPosition_Click", (string?)element.Attribute("Click")));
        Assert.Equal("{Binding Programs}", (string?)Named("MonitorProgramsList").Attribute("ItemsSource"));
        Assert.Equal("AddMonitorProgram_Click", (string?)Named("AddMonitorProgramButton").Attribute("Click"));
        Assert.Equal("RemoveMonitorProgram_Click", (string?)Named("RemoveMonitorProgramButton").Attribute("Click"));
        var chips = Named("MonitorItemChoices").Descendants().Where(element => element.Name.LocalName == "CheckBox").ToArray();
        Assert.Equal(12, chips.Length);
        Assert.All(chips, element => Assert.Equal("{StaticResource MonitorItemChipStyle}", (string?)element.Attribute("Style")));
        Assert.Equal(Enum.GetNames<MonitorItem>().Select(name => "{Binding Shows" + name + ", Mode=TwoWay}"),
            chips.Select(element => (string?)element.Attribute("IsChecked")));
        Assert.Equal("{Binding CanChooseOnePercentLow}", (string?)Named("MonitorShowsOnePercentLow").Attribute("IsEnabled"));
        // Order in the drawer: appearance, position, readings, then the FPS source.
        var headings = drawer.Descendants().Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => (string?)element.Attribute("Text"))
            .Where(text => text is "{presentation:UiText '显示样式'}" or "{presentation:UiText '小窗位置'}" or
                "{presentation:UiText '显示内容'}" or "{presentation:UiText 'FPS 来源'}").ToArray();
        Assert.Equal(new[] { "{presentation:UiText '显示样式'}", "{presentation:UiText '小窗位置'}",
            "{presentation:UiText '显示内容'}", "{presentation:UiText 'FPS 来源'}" }, headings);
        var layouts = Named("MonitorLayoutChoices").Descendants().Where(element => element.Name.LocalName == "RadioButton").ToArray();
        Assert.Equal(new[] { "{Binding IsHorizontalLayout, Mode=TwoWay}", "{Binding IsTwoRowLayout, Mode=TwoWay}", "{Binding IsVerticalLayout, Mode=TwoWay}" },
            layouts.Select(element => (string?)element.Attribute("IsChecked")));
        // Six sizes of one letter, from the smallest. Each says its name.
        var sizes = Named("MonitorSizeSelector");
        Assert.Equal("{Binding SelectedSizeIndex, Mode=TwoWay}", (string?)sizes.Attribute("SelectedIndex"));
        var letters = sizes.Elements().Where(element => element.Name.LocalName == "ListBoxItem").ToArray();
        Assert.Equal(new[] { "最小", "较小", "小", "中", "大", "最大" }.Select(name => "{presentation:UiText '" + name + "'}"),
            letters.Select(element => (string?)element.Attribute("AutomationProperties.Name")));
        var drawn = letters.Select(element => double.Parse((string)element.Attribute("FontSize")!, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(drawn.Order(), drawn);
        Assert.Equal("{StaticResource HomeEntryTitleStyle}", (string?)Named("MonitorEntryTitle").Attribute("Style"));
        // The switches at the top, in the user's words and order.
        var switches = new[] { "MonitorEnabledToggle", "MonitorTopmostToggle", "MonitorFullScreenToggle" }.Select(Named).ToArray();
        Assert.Equal(new[] { "{presentation:UiText '开启显示小窗'}", "{presentation:UiText '始终置顶'}", "{presentation:UiText '仅在全屏下显示'}" },
            switches.Select(element => (string?)element.Parent!.Attribute("Title")));
        Assert.Equal(new[] { "{Binding IsEnabled, Mode=TwoWay}", "{Binding AlwaysOnTop, Mode=TwoWay}", "{Binding OnlyInFullScreen, Mode=TwoWay}" },
            switches.Select(element => (string?)element.Attribute("IsChecked")));
        Assert.Equal(switches.Select(element => element.Parent), switches[0].Parent!.Parent!.Elements());
    }

    [Theory]
    [InlineData(70)]
    [InlineData(100)]
    [InlineData(130)]
    public void Snapshot2_MonitorDrawerControlsRemainReachableAtSupportedScales(int percent)
    {
        RunOnSta(() =>
        {
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
                new MachineIdentity("MECHREVO", "Offline", "Preview", "CPU", "test"), []));
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                window.ShowPerformanceMonitorSettings();
                Assert.Equal(HomeDrawer.PerformanceMonitor, vm.ActiveDrawer);
                Assert.Equal("性能监控", vm.DrawerTitle);
                vm.WindowScalePercent = percent;
                var viewport = Assert.IsType<Viewbox>(window.Content);
                window.Content = null;
                viewport.DataContext = vm;
                // The rows and question marks take their looks from the window.
                viewport.Resources.MergedDictionaries.Add(window.Resources);
                var size = new Size(940 * percent / 100d, WindowScaleGeometry.LogicalHeight * percent / 100d);
                viewport.Measure(size);
                viewport.Arrange(new Rect(size));
                Flush(viewport);
                var scroll = Assert.IsType<ScrollViewer>(window.FindName("PerformanceMonitorDrawerContent"));
                Assert.Equal(Visibility.Visible, scroll.Visibility);
                Assert.Same(vm.Monitor, scroll.DataContext);
                var sizes = Assert.IsType<ListBox>(window.FindName("MonitorSizeSelector"));
                Assert.Equal(6, sizes.Items.Count);
                Assert.Equal(Visibility.Visible, Assert.IsAssignableFrom<FrameworkElement>(window.FindName("PerformanceMonitorDrawerHeaderIcon")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsAssignableFrom<FrameworkElement>(window.FindName("PerformanceDrawerContent")).Visibility);
                Assert.True(vm.Monitor.IsAutomatic);
                Assert.True(Assert.IsType<RadioButton>(window.FindName("MonitorAutomaticSource")).IsChecked);
                Assert.False(Assert.IsType<RadioButton>(window.FindName("MonitorManualSource")).IsChecked);

                foreach (var name in new[]
                {
                    "MonitorEnabledToggle", "MonitorTopmostToggle", "MonitorFullScreenToggle", "MonitorSizeSelector", "MonitorOpacitySlider",
                    "MonitorPositionLockToggle", "MonitorTopLeftPosition", "MonitorTopCenterPosition", "MonitorTopRightPosition",
                    "MonitorBottomLeftPosition", "MonitorBottomCenterPosition", "MonitorBottomRightPosition", "MonitorAutomaticSource", "MonitorManualSource",
                    "MonitorShowsFps", "MonitorShowsOnePercentLow", "MonitorShowsCpuTemperature", "MonitorShowsCpuUsage", "MonitorShowsCpuPower",
                    "MonitorShowsCpuFrequency", "MonitorShowsGpuTemperature", "MonitorShowsGpuUsage", "MonitorShowsGpuPower", "MonitorShowsGpuFrequency",
                    "MonitorShowsMemoryUsed", "MonitorShowsMemoryPercent", "MonitorHorizontalLayout", "MonitorTwoRowLayout", "MonitorVerticalLayout"
                })
                    AssertReachable(Assert.IsAssignableFrom<FrameworkElement>(window.FindName(name)), scroll, viewport);

                vm.Monitor.IsManual = true;
                Flush(viewport);
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(window.FindName("MonitorManualProgramsSection")).Visibility);
                foreach (var name in new[] { "ChooseMonitorWindowButton", "AddMonitorProgramButton", "RemoveMonitorProgramButton", "MonitorProgramsEmptyText", "MonitorStatusText" })
                    AssertReachable(Assert.IsAssignableFrom<FrameworkElement>(window.FindName(name)), scroll, viewport);
                Assert.False(Assert.IsType<Button>(window.FindName("RemoveMonitorProgramButton")).IsEnabled);
                var footer = Assert.IsType<TextBlock>(window.FindName("SettingsVersionFooter"));
                var scrollBounds = scroll.TransformToAncestor(viewport).TransformBounds(new Rect(scroll.RenderSize));
                // It ends the settings page, so it takes no room here.
                Assert.Equal(0, footer.ActualHeight);
                Assert.True(scrollBounds.Bottom <= size.Height + 1, "Monitor settings must stay inside the scaled window after removing the duplicate footer.");
            }
            finally { window.Close(); }
        });
    }

    // V1.1.1 S6: a chosen reading is framed in the color it has in the monitor; its text keeps the color of all text.
    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void ChosenReadings_AreFramedInTheMonitorsColors(string theme)
    {
        RunOnSta(() => WithMonitorPage(theme, (window, _, vm) =>
        {
            Border Edge(string name)
            {
                var chip = Assert.IsType<CheckBox>(window.FindName(name));
                return Assert.IsType<Border>(chip.Template.FindName("Edge", chip));
            }
            Color Frame(string name) => Assert.IsType<SolidColorBrush>(Edge(name).BorderBrush).Color;
            var groups = new Dictionary<string, string[]>
            {
                ["MonitorFpsBrush"] = ["MonitorShowsFps", "MonitorShowsOnePercentLow"],
                ["MonitorCpuBrush"] = ["MonitorShowsCpuTemperature", "MonitorShowsCpuUsage", "MonitorShowsCpuPower"],
                ["MonitorCpuFrequencyBrush"] = ["MonitorShowsCpuFrequency"],
                ["MonitorGpuBrush"] = ["MonitorShowsGpuTemperature", "MonitorShowsGpuUsage", "MonitorShowsGpuPower"],
                ["MonitorGpuFrequencyBrush"] = ["MonitorShowsGpuFrequency"],
                ["MonitorMemoryBrush"] = ["MonitorShowsMemoryUsed", "MonitorShowsMemoryPercent"]
            };
            foreach (var (key, names) in groups)
                foreach (var name in names)
                {
                    Assert.Equal((Color)ColorConverter.ConvertFromString(AppTheme.ColorOf(key, theme)), Frame(name));
                    Assert.Equal(Visibility.Visible, Edge(name).Visibility);
                }
            Assert.Equal(6, groups.Values.Select(names => Frame(names[0])).Distinct().Count());
            if (theme == AppTheme.Dark)
                Assert.Equal(new[] { MonitorLineFormatter.FpsColor, MonitorLineFormatter.CpuColor, MonitorLineFormatter.CpuFrequencyColor,
                    MonitorLineFormatter.GpuColor, MonitorLineFormatter.GpuFrequencyColor, MonitorLineFormatter.MemoryColor },
                    groups.Keys.Select(key => AppTheme.ColorOf(key, theme)));

            var usage = Assert.IsType<CheckBox>(window.FindName("MonitorShowsGpuUsage"));
            var ink = Assert.IsType<SolidColorBrush>(usage.Foreground).Color;
            vm.Monitor.ShowsGpuUsage = false;
            Assert.Equal(Visibility.Collapsed, Edge("MonitorShowsGpuUsage").Visibility);
            Assert.Equal(ink, Assert.IsType<SolidColorBrush>(usage.Foreground).Color);
            Assert.Equal((Color)ColorConverter.ConvertFromString(AppTheme.ColorOf("TextBrush", theme)), ink);
        }));
    }

    [Fact]
    public void ChosenPlace_IsTheOnlyOneFramedAtItsCorners()
    {
        RunOnSta(() => WithMonitorPage(AppTheme.Light, (window, viewport, vm) =>
        {
            var places = Assert.IsType<Grid>(window.FindName("MonitorPositionPresets")).Children.OfType<RadioButton>().ToArray();
            string[] Framed() => [.. places.Where(place => ((Grid)place.Template.FindName("Corners", place)).Visibility == Visibility.Visible).Select(place => (string)place.Tag)];
            Assert.Equal(["TopCenter"], Framed());

            vm.Monitor.SelectPosition(MonitorPositionPreset.BottomLeft);
            Flush(viewport);
            Assert.Equal(["BottomLeft"], Framed());

            // Dragged somewhere else: none of the six.
            vm.Monitor.ApplyPreferences(vm.Monitor.Preferences with { PositionPreset = MonitorPositionPreset.Custom });
            Flush(viewport);
            Assert.Empty(Framed());
        }));
    }

    // V1.1.1 S6: the sample leaves room around it, a larger text size draws it larger even where the box limits it, and a
    // column gets a taller box in which it stands at the left.
    [Fact]
    public void Preview_FitsEveryLayoutWithRoomToSpare_AndShowsTheTextSize()
    {
        RunOnSta(() => WithMonitorPage(AppTheme.Light, (window, viewport, vm) =>
        {
            var preview = Assert.IsType<MonitorPreview>(window.FindName("MonitorPreview"));
            var box = Assert.IsType<Grid>(preview.Child);
            var sample = Assert.IsType<StackPanel>(box.Children[0]);
            var caption = Assert.IsType<TextBlock>(box.Children[1]);
            Rect Place(FrameworkElement element) => element.TransformToAncestor(preview).TransformBounds(new Rect(element.RenderSize));
            (Rect Place, double Text) Draw(MonitorLayout layout, int size)
            {
                vm.Monitor.SelectLayout(layout);
                vm.Monitor.SelectedSizeIndex = size;
                Flush(viewport); Flush(viewport);
                var place = Place(sample);
                Assert.True(place.Left >= 15 && place.Right <= preview.ActualWidth - 15 && place.Top >= 7 && place.Bottom <= preview.ActualHeight - 7,
                    $"{layout} at size {size} fills {place} of {preview.ActualWidth:0} x {preview.ActualHeight:0}.");
                Assert.False(place.IntersectsWith(Place(caption)), $"{layout} at size {size} runs into the caption.");
                var text = System.Windows.Documents.TextElement.GetFontSize((Border)sample.Children[0]) * sample.LayoutTransform.Value.M11;
                return (place, text);
            }

            foreach (var layout in Enum.GetValues<MonitorLayout>())
            {
                var drawn = Enumerable.Range(0, 6).Select(size => Draw(layout, size)).ToArray();
                for (var size = 1; size < drawn.Length; size++)
                    Assert.True(drawn[size].Text > drawn[size - 1].Text, $"{layout}: size {size} looks no larger than the one before.");
                Assert.Equal(layout == MonitorLayout.Vertical ? 184 : 84, preview.ActualHeight);
            }
            var column = Draw(MonitorLayout.Vertical, 2).Place;
            Assert.True(column.Height > column.Width * 2, "One column, not columns side by side.");
            Assert.Equal(16, column.Left, 1);
        }));
    }

    [Theory]
    [InlineData("zh-CN", AppTheme.Light)]
    [InlineData("en-US", AppTheme.Dark)]
    public void PickingAWindowOnlyReadsOnRequestAndDropsTitlesAfterSelection(string language, string theme) => RunOnSta(() =>
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            WithMonitorPage(theme, (window, viewport, vm) =>
            {
                var reads = 0;
                var first = new ProcessTarget(21180, DateTimeOffset.UnixEpoch, "ra3_demo.game", "Command & Conquer Red Alert 3");
                vm.Monitor.WindowTargetsRequested += () =>
                {
                    Interlocked.Increment(ref reads);
                    return [first, new(10556, DateTimeOffset.UnixEpoch, "RA3Demo", "Red Alert 3 Launcher"),
                        new(5214, DateTimeOffset.UnixEpoch, "Sample", new string('X', 160)),
                        new(9321, DateTimeOffset.UnixEpoch, "AnotherGame", "Another game")];
                };
                ProcessTarget? chosen = null;
                vm.Monitor.WindowAddRequested += target => { chosen = target; return true; };
                vm.Monitor.IsManual = true;
                Flush(viewport);
                var scroll = (ScrollViewer)window.FindName("PerformanceMonitorDrawerContent");
                var list = (ItemsControl)window.FindName("MonitorWindowChoices");
                var open = (Button)window.FindName("ChooseMonitorWindowButton");
                scroll.ScrollToBottom();
                Flush(viewport);
                Assert.Equal(0, reads);
                Assert.Equal(UiTextCatalog.Translate("选择窗口…", language), open.Content);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (list.Items.Count == 0 && DateTime.UtcNow < deadline) Flush(viewport);
                Flush(viewport);
                Assert.Equal(1, reads);
                Assert.Equal(4, list.Items.Count);
                var picker = (StackPanel)window.FindName("MonitorWindowPicker");
                Assert.Equal(Visibility.Visible, picker.Visibility);
                AssertReachable(picker, scroll, viewport);
                var item = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                var button = Assert.IsType<Button>(VisualTreeHelper.GetChild(item, 0));
                Assert.Same(first, button.DataContext);
                Assert.True(button.ActualWidth > 170);
                if (Environment.GetEnvironmentVariable("REVOHELPER_TEST_VISUAL_DIR") is { Length: > 0 } output)
                {
                    var bitmap = new RenderTargetBitmap(940, (int)WindowScaleGeometry.LogicalHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(viewport);
                    Directory.CreateDirectory(output);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(output, $"monitor-picker-{language}.png"));
                    encoder.Save(stream);
                }
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(first, chosen);
                Assert.Null(list.ItemsSource);
                Assert.Equal(Visibility.Collapsed, picker.Visibility);
            }, language);
        }
        finally
        {
            UiLanguageService.Current.SetLanguage("zh-CN");
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    });

    private static void WithMonitorPage(string theme, Action<MainWindow, Viewbox, MainWindowViewModel> check, string language = "zh-CN")
    {
        var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "Offline", "Preview", "CPU", "test"), []),
            new ApplicationSettings { UiThemeCode = theme, UiLanguageCode = language }, new NoSettings(), new NoStartup());
        var window = new MainWindow(vm) { AllowApplicationClose = true };
        try
        {
            window.ShowPerformanceMonitorSettings();
            var viewport = Assert.IsType<Viewbox>(window.Content);
            window.Content = null;
            viewport.DataContext = vm;
            viewport.Resources.MergedDictionaries.Add(window.Resources);
            viewport.Measure(new Size(940, WindowScaleGeometry.LogicalHeight));
            viewport.Arrange(new Rect(0, 0, 940, WindowScaleGeometry.LogicalHeight));
            Flush(viewport);
            check(window, viewport, vm);
        }
        finally { window.Close(); }
    }

    private sealed class NoSettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup writes allowed.");
    }

    private static void AssertReachable(FrameworkElement control, ScrollViewer scroll, Viewbox viewport)
    {
        control.BringIntoView();
        Flush(viewport);
        var visible = scroll.TransformToAncestor(viewport).TransformBounds(new Rect(scroll.RenderSize));
        var bounds = control.TransformToAncestor(viewport).TransformBounds(new Rect(control.RenderSize));
        Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0, $"{control.Name} must have visible space.");
        Assert.True(bounds.Left >= visible.Left - 1 && bounds.Right <= visible.Right + 1,
            $"{control.Name} must fit the monitor drawer width.");
        Assert.True(bounds.Top >= visible.Top - 1 && bounds.Bottom <= visible.Bottom + 1,
            $"{control.Name} must remain reachable by scrolling.");
    }

    private static void Flush(FrameworkElement content)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        content.UpdateLayout();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Offline monitor layout timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string Locate(params string[] path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine([directory.FullName, .. path]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException(Path.Combine(path));
    }
}
