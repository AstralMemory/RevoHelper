using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

/// <summary>
/// Offline-only presentation checks: no HWND, startup registration or hardware controller.
/// </summary>
public sealed class Snapshot3ThemeVisualTests
{
    [Theory]
    [InlineData("zh-CN", AppTheme.Light)]
    [InlineData("zh-CN", AppTheme.Dark)]
    [InlineData("en-US", AppTheme.Light)]
    [InlineData("en-US", AppTheme.Dark)]
    public void Home_BothLanguagesAndThemesKeepReadableTextModeColorsAndOriginalSize(string language, string theme)
    {
        RunOnSta(() =>
        {
            var vm = CreateViewModel(new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme), new MemorySettings());
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var host = ArrangeOffline(window, vm, drawer: false);
                var root = Assert.IsType<Border>(window.FindName("WindowLogicalRoot"));
                var title = Assert.IsType<TextBlock>(window.FindName("HomeBrandTitle"));
                Assert.Equal(580, root.Width);
                Assert.Equal(WindowScaleGeometry.LogicalHeight, root.Height);
                Assert.Equal(580, host.ActualWidth);
                Assert.Equal(WindowScaleGeometry.LogicalHeight, host.ActualHeight);
                AssertProfileGroup(window, LocalizedUiCopy.For(language).HomeTitle);
                Assert.True(Contrast(ReadColor(title.Foreground), ReadColor(root.Background)) >= 7,
                    "The main title must stay readable against its neutral surface.");

                foreach (var mode in new[] { "Office", "Balanced", "Turbo", "Custom" }) AssertModeCard(window, mode, theme);
            }
            finally { window.Close(); }
        });
    }

    // V1.1.1 S5: the current card has an outline in its own color and a check in its corner; the others have neither, so
    // the current mode is not told by its color alone. Until then a dark edge and, in the dark theme, a white ring did this.
    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Home_OnlyTheSelectedModeCardHasAnOutlineInItsColorAndACheck(string theme)
    {
        RunOnSta(() =>
        {
            var vm = CreateViewModel(new ApplicationSettings(UiThemeCode: theme), new MemorySettings());
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var host = ArrangeOffline(window, vm, drawer: false);
                var surface = ReadColor(Assert.IsType<Border>(window.FindName("WindowLogicalRoot")).Background);
                foreach (var mode in new[] { "Office", "Balanced", "Turbo", "Custom" })
                {
                    vm.SelectProfile(mode.ToLowerInvariant());
                    Flush(host);
                    foreach (var other in new[] { "Office", "Balanced", "Turbo", "Custom" })
                    {
                        var radio = Assert.IsType<RadioButton>(window.FindName($"{other}ProfileRadio"));
                        var expected = other == mode ? Visibility.Visible : Visibility.Collapsed;
                        Assert.Equal(other == mode, radio.IsChecked);
                        Assert.Equal(expected, PartOf(radio, "Edge").Visibility);
                        Assert.Equal(expected, PartOf(radio, "CurrentMark").Visibility);
                        AssertModeCard(window, other, theme);
                    }

                    var selected = Assert.IsType<RadioButton>(window.FindName($"{mode}ProfileRadio"));
                    var edge = PartOf(selected, "Edge");
                    var mark = PartOf(selected, "CurrentMark");
                    var line = (Color)ColorConverter.ConvertFromString(AppTheme.ColorOf($"{mode}LineBrush", theme));
                    Assert.Equal(line, ReadColor(edge.BorderBrush));
                    Assert.Equal(1, edge.Opacity);
                    Assert.Equal(2, edge.BorderThickness.Left);
                    Assert.Equal(line, ReadColor(mark.Background));
                    var check = Assert.IsType<System.Windows.Shapes.Path>(mark.Child);
                    // The check itself and the outline against the window both reach the 3:1 a control's state needs.
                    Assert.True(Contrast(ReadColor(check.Stroke), line) >= 3, $"{mode}'s check is too faint in {theme}.");
                    Assert.True(Contrast(line, surface) >= 3, $"{mode}'s outline is too faint against the {theme} window.");
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ExistingWindow_LanguageAndThemeSwitchImmediatelyAndCanBeRestored()
    {
        RunOnSta(() =>
        {
            var settings = new MemorySettings();
            var vm = CreateViewModel(new(), settings);
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var host = ArrangeOffline(window, vm, drawer: false);
                var root = Assert.IsType<Border>(window.FindName("WindowLogicalRoot"));
                var title = Assert.IsType<TextBlock>(window.FindName("HomeBrandTitle"));
                var lightSurface = ReadColor(root.Background);
                var lightForeground = ReadColor(title.Foreground);
                AssertProfileGroup(window, LocalizedUiCopy.Chinese.HomeTitle);

                vm.SelectedUiLanguageCode = "en-US";
                vm.SelectedUiThemeCode = AppTheme.Dark;
                Flush(host);
                AssertProfileGroup(window, LocalizedUiCopy.English.HomeTitle);
                Assert.NotEqual(lightSurface, ReadColor(root.Background));
                Assert.NotEqual(lightForeground, ReadColor(title.Foreground));
                Assert.True(Contrast(ReadColor(title.Foreground), ReadColor(root.Background)) >= 7);
                Assert.Equal("en-US", settings.Saved!.UiLanguageCode);
                Assert.Equal(AppTheme.Dark, settings.Saved.UiThemeCode);
                AssertModeCard(window, "Office", AppTheme.Dark);

                vm.SelectedUiLanguageCode = "zh-CN";
                vm.SelectedUiThemeCode = AppTheme.Light;
                Flush(host);
                AssertProfileGroup(window, LocalizedUiCopy.Chinese.HomeTitle);
                Assert.Equal(lightSurface, ReadColor(root.Background));
                Assert.Equal(lightForeground, ReadColor(title.Foreground));
                AssertModeCard(window, "Office", AppTheme.Light);
                Assert.Equal(580, root.Width);
                Assert.Equal(WindowScaleGeometry.LogicalHeight, root.Height);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void MonitorDrawer_ThemeSwitchUpdatesRealCardAndInputTextWithoutResizing(string language)
    {
        RunOnSta(() =>
        {
            var vm = CreateViewModel(new ApplicationSettings(UiLanguageCode: language), new MemorySettings());
            vm.OpenPerformanceMonitor();
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var host = ArrangeOffline(window, vm, drawer: true);
                var root = Assert.IsType<Border>(window.FindName("WindowLogicalRoot"));
                var selector = Assert.IsType<ListBox>(window.FindName("MonitorSizeSelector"));
                var card = Ancestors(selector).OfType<Border>().First(border => border.CornerRadius.TopLeft >= 10);
                var sizes = selector.Items.Cast<ListBoxItem>().ToArray();
                Border Chip(ListBoxItem item) => Assert.IsType<Border>(item.Template.FindName("Chip", item));
                var inputLightSurface = ReadColor(Chip(sizes[0]).Background);
                var cardLightSurface = ReadColor(card.Background);
                Assert.Equal(Colors.White, cardLightSurface);

                vm.SelectedUiThemeCode = AppTheme.Dark;
                Flush(host);
                Assert.NotEqual(inputLightSurface, ReadColor(Chip(sizes[0]).Background));
                Assert.NotEqual(cardLightSurface, ReadColor(card.Background));
                Assert.Single(sizes, item => item.IsSelected);
                foreach (var item in sizes)
                    Assert.True(Contrast(ReadColor(item.Foreground), ReadColor(Chip(item).Background)) >= 7,
                        "The monitor font sizes must not inherit dark text on a dark input.");
                Assert.Equal(940, root.Width);
                Assert.Equal(WindowScaleGeometry.LogicalHeight, root.Height);
                Assert.Equal(940, host.ActualWidth);
                Assert.Equal(WindowScaleGeometry.LogicalHeight, host.ActualHeight);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ThemePreference_SaveFailureKeepsCurrentThemeAndSuccessfulSaveRestoresOnNextViewModel()
    {
        var failingStore = new MemorySettings { FailSave = true };
        var original = CreateViewModel(new(), failingStore);
        original.SelectedUiThemeCode = AppTheme.Dark;
        Assert.Equal(AppTheme.Light, original.SelectedUiThemeCode);

        var store = new MemorySettings();
        var first = CreateViewModel(new(), store);
        first.SelectedUiThemeCode = AppTheme.Dark;
        Assert.Equal(AppTheme.Dark, store.Saved!.UiThemeCode);
        var next = CreateViewModel(store.Saved, new MemorySettings());
        Assert.Equal(AppTheme.Dark, next.SelectedUiThemeCode);
    }

    private static MainWindowViewModel CreateViewModel(ApplicationSettings settings, IApplicationSettingsStore store) =>
        new(HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline Snapshot 3 theme test", "Core Ultra 9 275HX", "test", 24, 24),
            ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]), settings, store, new NoStartup());

    private static Border ArrangeOffline(MainWindow window, MainWindowViewModel vm, bool drawer)
    {
        if (drawer)
            typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        var viewport = Assert.IsType<Viewbox>(window.Content);
        window.Content = null;
        viewport.DataContext = vm;
        var host = new Border { Child = viewport, DataContext = vm };
        TextElement.SetFontFamily(host, window.FontFamily);
        TextElement.SetForeground(host, window.Foreground);
        // Keep real dynamic-resource lookup alive after detaching from the never-shown window.
        host.Resources.MergedDictionaries.Add(window.Resources);
        var size = new Size(drawer ? 940 : 580, WindowScaleGeometry.LogicalHeight);
        host.Measure(size);
        host.Arrange(new Rect(size));
        Flush(host);
        return host;
    }

    // The old heading no longer takes a line; screen readers still get it as the name of the group that holds
    // the four mode cards, and the group adds no tab stop.
    private static void AssertProfileGroup(MainWindow window, string expectedName)
    {
        var group = Assert.IsType<GroupBox>(window.FindName("ProfileModeGroup"));
        Assert.False(group.Focusable);
        Assert.False(group.IsTabStop);
        var peer = UIElementAutomationPeer.CreatePeerForElement(group);
        Assert.Equal(AutomationControlType.Group, peer.GetAutomationControlType());
        Assert.Equal(expectedName, peer.GetName());
        var options = peer.GetChildren()
            .Where(child => child.GetAutomationControlType() == AutomationControlType.RadioButton)
            .Select(child => child.GetName())
            .ToArray();
        foreach (var name in new[] { "OfficeProfileRadio", "BalancedProfileRadio", "TurboProfileRadio", "CustomProfileRadio" })
            Assert.Contains(Assert.IsType<string>(Assert.IsType<RadioButton>(window.FindName(name)).Content), options);
        Assert.DoesNotContain(Descendants(Ancestors(group).Last()), element => element is TextBlock text && text.Text == expectedName);
    }

    private static Border PartOf(RadioButton profile, string part)
    {
        profile.ApplyTemplate();
        return Assert.IsType<Border>(profile.Template.FindName(part, profile));
    }

    // Each mode keeps its hue in both themes: a pastel card in the light one, a deep one in the dark one.
    private static void AssertModeCard(MainWindow window, string mode, string theme)
    {
        var expected = (mode, theme == AppTheme.Dark) switch
        {
            ("Office", false) => "#DDF8E8", ("Office", true) => "#1F3A31",
            ("Balanced", false) => "#DCEEFF", ("Balanced", true) => "#1E3654",
            ("Turbo", false) => "#EEDCFF", ("Turbo", true) => "#352B55",
            ("Custom", false) => "#FFF0D8", _ => "#42341F"
        };
        var profile = Assert.IsType<RadioButton>(window.FindName($"{mode}ProfileRadio"));
        var background = ReadColor(PartOf(profile, "Card").Background);
        Assert.Equal((Color)ColorConverter.ConvertFromString(expected), background);
        var title = Descendants(profile).OfType<TextBlock>().First(text => text.FontWeight == FontWeights.SemiBold);
        Assert.True(Contrast(ReadColor(title.Foreground), background) >= 7, $"{mode}'s title must stay readable on its card in {theme}.");
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static Color ReadColor(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static double Contrast(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte value)
            {
                var channel = value / 255d;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
        }
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void Flush(FrameworkElement element)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        element.UpdateLayout();
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Offline Snapshot 3 theme check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public bool FailSave { get; init; }
        public ApplicationSettings? Saved { get; private set; }
        public ApplicationSettings Load() => Saved ?? new();
        public void Save(ApplicationSettings settings)
        {
            if (FailSave) throw new IOException("Test settings store is read-only.");
            Saved = settings;
        }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in presentation tests.");
    }
}
