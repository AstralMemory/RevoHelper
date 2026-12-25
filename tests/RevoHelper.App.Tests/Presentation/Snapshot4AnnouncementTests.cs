using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

[Collection("Display language")]
public sealed class Snapshot4AnnouncementTests
{
    [Fact]
    public void AnnouncementNavigation_IsOptInAndDoesNotChangeSettingsOrMonitorPreferences()
    {
        var settings = new MemorySettings();
        var vm = CreateViewModel(new ApplicationSettings(), settings);
        Assert.Equal(HomeDrawer.None, vm.ActiveDrawer);
        Assert.False(vm.IsDrawerOpen);
        Assert.False(vm.Monitor.IsEnabled);

        vm.Monitor.ApplyPreferences(new PerformanceMonitorSettings(
            Enabled: true, SizePreset: 3, BackgroundOpacity: .65,
            PositionPreset: MonitorPositionPreset.BottomCenter, IsPositionLocked: true));
        var monitor = vm.Monitor.Preferences;
        var preferencesChanged = 0;
        vm.Monitor.PreferencesChanged += _ => preferencesChanged++;
        vm.OpenSettings();
        Assert.Equal(HomeDrawer.Settings, vm.ActiveDrawer);
        vm.OpenAnnouncements();
        Assert.Equal(HomeDrawer.Announcements, vm.ActiveDrawer);
        Assert.Equal(vm.Announcements.Title, vm.DrawerTitle);
        Assert.Equal(monitor, vm.Monitor.Preferences);
        Assert.Equal(0, preferencesChanged);
        Assert.Equal(0, settings.SaveCount);
        vm.OpenSettings();
        Assert.Equal(HomeDrawer.Settings, vm.ActiveDrawer);
        Assert.Equal(monitor, vm.Monitor.Preferences);
        Assert.Equal(0, settings.SaveCount);
    }

    [Theory]
    [InlineData("1.1.0-beta.12+20261206", "2026-12-06")]
    [InlineData("1.0.9+20261127.9f3c2a1", "2026-11-27")]
    [InlineData("1.1.0-beta.12", "—")]
    [InlineData("1.1.0+abc", "—")]
    [InlineData("1.1.0+20261306", "—")]
    [InlineData(null, "—")]
    public void UpdateDate_ComesFromTheBuildMetadata(string? informationalVersion, string expected) =>
        Assert.Equal(expected, AnnouncementCopy.ReadUpdateDate(informationalVersion));

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void BundledCopy_UsesReleaseVersionWithoutClaimingPublicationAndIncludesDisclosure(string language)
    {
        var copy = AnnouncementCopy.For(language, "V1.0.2");
        Assert.Equal("V1.0.2", copy.Version);
        // The date the version bump writes into the build metadata, never a date kept by hand.
        var metadata = typeof(AnnouncementCopy).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[1];
        Assert.Equal($"{metadata[..4]}-{metadata[4..6]}-{metadata[6..8]}", copy.UpdatedDate);
        Assert.Contains("MIT", copy.Release);
        Assert.Contains("GitHub Releases", copy.Release);
        Assert.DoesNotContain(language == "en-US" ? "has been publicly released" : "已正式发布", copy.Release);
        Assert.Contains(language == "en-US" ? "does not unlock GPU" : "没有 GPU 功耗解锁", copy.Release);
        Assert.Contains(language == "en-US" ? "third-party" : "第三方", copy.Release);
        Assert.Contains(language == "en-US" ? "Some models" : "部分机型", copy.Compatibility);
        Assert.Contains(language == "en-US" ? "Not every feature" : "并非所有", copy.Compatibility);
        Assert.Contains("Vibe Coding", copy.Development);
        Assert.Contains("AI", copy.Development);
        Assert.Contains("UI", copy.Development);
        Assert.Contains(language == "en-US" ? "testing" : "测试", copy.Development);
        Assert.Contains(language == "en-US" ? "never fetches" : "不会联网获取公告", copy.OfflineNote);
        Assert.Contains(language == "en-US" ? "only read the latest version number from GitHub" : "只读取 GitHub 上的最新版本号", copy.OfflineNote);
    }

    [Fact]
    public void AnnouncementLinks_OnlyAllowGitHubAndTwoNamedMirrorsOfTheSamePackage()
    {
        Assert.Equal("https://github.com/AstralMemory/RevoHelper", AnnouncementCopy.LinkFor("project"));
        Assert.Equal("https://github.com/AstralMemory/RevoHelper/releases", AnnouncementCopy.LinkFor("downloads"));
        Assert.Equal("https://github.com/AstralMemory/RevoHelper/issues", AnnouncementCopy.LinkFor("feedback"));
        // Both mirrors list this repository's releases, so no release needs a fixed-name package.
        Assert.Equal("https://gh-proxy.com/https://github.com/AstralMemory/RevoHelper", AnnouncementCopy.LinkFor("mirror"));
        Assert.Equal("https://gh-proxy.org/https://github.com/AstralMemory/RevoHelper", AnnouncementCopy.LinkFor("mirror-backup"));
        Assert.DoesNotContain("RevoHelper.zip", AnnouncementCopy.LinkFor("mirror-backup"));
        foreach (var unknown in new string?[] { null, "", "other", "PROJECT", "MIRROR", "https://example.com", "../settings", "javascript:alert(1)" })
            Assert.Null(AnnouncementCopy.LinkFor(unknown));
    }

    [Theory]
    [InlineData("zh-CN", "加速线路 1", "加速线路 2", "SHA256")]
    [InlineData("en-US", "Mirror 1", "Mirror 2", "SHA256")]
    public void MirrorCopy_NamesBothLinesAndExplainsTheThirdPartyRelay(string language, string mirror, string backup, string hash)
    {
        var copy = AnnouncementCopy.For(language, "V1.0.5");
        Assert.Equal(mirror, copy.MirrorButton);
        Assert.Equal(backup, copy.MirrorBackupButton);
        Assert.Contains(hash, copy.MirrorNote, StringComparison.Ordinal);
        Assert.Contains(language == "en-US" ? "third-party" : "第三方", copy.MirrorNote, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GitHub", copy.MirrorNote, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zh-CN", "V1.0.2")]
    [InlineData("zh-CN", "V1.0.3")]
    [InlineData("zh-CN", "Beta V1.0.4 Snapshot 1")]
    [InlineData("zh-CN", "V9.9.9")]
    [InlineData("en-US", "V1.0.2")]
    [InlineData("en-US", "V1.0.3")]
    [InlineData("en-US", "Beta V1.0.4 Snapshot 1")]
    [InlineData("en-US", "V9.9.9")]
    public void DeveloperNotice_StaysFixedForEveryVersion(string language, string version)
    {
        var copy = AnnouncementCopy.For(language, version);
        Assert.Equal(version, copy.Version);
        // 【禁止修改】这是产品负责人指定的固定公告。发版时不要为了通过测试而改这里或改公告。
        Assert.Equal(language == "en-US"
            ? "RevoHelper is a lightweight, free and open-source third-party control panel for MECHREVO laptops. It extends the functionality of the official control panel, with lower overhead and faster startup."
            : "轻量、免费且开源的机械革命笔记本第三方控制台。在官方控制台的功能基础上拓展更多功能，且性能开销更低、启动更快。",
            copy.Notice);
    }

    [Theory]
    [InlineData("zh-CN", AppTheme.Light)]
    [InlineData("zh-CN", AppTheme.Dark)]
    [InlineData("en-US", AppTheme.Light)]
    [InlineData("en-US", AppTheme.Dark)]
    public void AnnouncementPage_RealEntryCompactCopyBackNavigationAndLongMonitorTitleFitWithoutHwnd(string language, string theme)
    {
        RunOnSta(() =>
        {
            var settings = new MemorySettings();
            var vm = CreateViewModel(new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme), settings);
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var entry = Assert.IsType<Button>(window.FindName("AnnouncementsEntryButton"));
                Assert.NotNull(entry.Content);
                Assert.Equal(HomeDrawer.None, vm.ActiveDrawer);
                var monitorBefore = vm.Monitor.Preferences;
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var host = ArrangeOffline(window, vm, 100, drawer: true);
                var scroll = Assert.IsType<ScrollViewer>(window.FindName("AnnouncementsDrawerContent"));
                var version = Assert.IsType<TextBlock>(window.FindName("AnnouncementVersionText"));
                Assert.Equal(HomeDrawer.Announcements, vm.ActiveDrawer);
                Assert.Equal(Visibility.Visible, scroll.Visibility);
                Assert.Equal(vm.ReleaseVersionText, version.Text);
                AssertTitleFits(window, host, vm.Announcements.Title);
                Assert.Equal(0, scroll.ScrollableHeight);
                foreach (var removedField in new[]
                {
                    "ReleaseTitle", "Release", "CompatibilityTitle", "Compatibility", "UsageTitle", "Usage",
                    "DevelopmentTitle", "Development", "FeedbackTitle", "Feedback"
                })
                    // In English, the retained feedback button and deleted section title both read
                    // "Feedback". Check the removed section bindings rather than matching button ink.
                    Assert.DoesNotContain(Descendants(scroll).OfType<TextBlock>(), body =>
                        BindingOperations.GetBinding(body, TextBlock.TextProperty)?.Path?.Path == $"Announcements.{removedField}");
                foreach (var link in new[] { "project", "downloads", "feedback", "mirror", "mirror-backup" })
                    Assert.Contains(Descendants(scroll).OfType<Button>(), button => Equals(button.Tag, link));

                foreach (var body in Descendants(scroll).OfType<TextBlock>().Where(text => text.TextWrapping == TextWrapping.Wrap && !string.IsNullOrWhiteSpace(text.Text)))
                {
                    // Copy that runs over several lines has the page's width; a short title or note may be narrow.
                    if (body.ActualHeight > body.FontSize * 2) Assert.True(body.ActualWidth > 150, body.Text);
                    var surface = Ancestors(body).OfType<Border>().FirstOrDefault(border => border.Background is SolidColorBrush brush && brush.Color.A == 255);
                    if (surface is not null)
                        Assert.True(Contrast(ReadColor(body.Foreground), ReadColor(surface.Background)) >= 3.5,
                            $"Announcement copy needs readable contrast in {language}/{theme}: {body.Text}");
                    var bounds = body.TransformToAncestor(scroll).TransformBounds(new Rect(body.RenderSize));
                    Assert.True(bounds.Left >= -1 && bounds.Right <= scroll.ActualWidth + 1,
                        "Wrapped announcement copy must not overflow horizontally.");
                }

                var back = Assert.IsType<Button>(window.FindName("AnnouncementsBackButton"));
                back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Flush(host);
                Assert.Equal(HomeDrawer.Settings, vm.ActiveDrawer);
                Assert.Equal(Visibility.Collapsed, scroll.Visibility);
                Assert.Equal(monitorBefore, vm.Monitor.Preferences);
                Assert.Equal(0, settings.SaveCount);

                var entryRow = Assert.IsType<RevoHelper.App.Controls.SettingRow>(window.FindName("AnnouncementsEntryRow"));
                var entryTitle = Assert.IsType<TextBlock>(entryRow.Template.FindName("TitlePart", entryRow));
                Assert.Equal(vm.Announcements.Title, entryTitle.Text);
                var entryDescription = Assert.IsType<TextBlock>(window.FindName("AnnouncementsEntryDescription"));
                var titleRow = entryTitle.TransformToAncestor(entry).TransformBounds(new Rect(entryTitle.RenderSize));
                var descriptionRow = entryDescription.TransformToAncestor(entry).TransformBounds(new Rect(entryDescription.RenderSize));
                Assert.InRange(Math.Abs((titleRow.Top + titleRow.Height / 2) - (descriptionRow.Top + descriptionRow.Height / 2)), 0, .6);
                Assert.True(titleRow.Right <= descriptionRow.Left && descriptionRow.Right <= entry.ActualWidth,
                    "The announcement title and hint must share one horizontal row without overlap.");
                var hintText = new FormattedText(entryDescription.Text, CultureInfo.CurrentUICulture, entryDescription.FlowDirection,
                    new Typeface(entryDescription.FontFamily, entryDescription.FontStyle, entryDescription.FontWeight, entryDescription.FontStretch),
                    entryDescription.FontSize, entryDescription.Foreground, VisualTreeHelper.GetDpi(entryDescription).PixelsPerDip);
                Assert.True(hintText.Width <= entryDescription.ActualWidth + .5,
                    "The one-line announcement hint must fit without truncation in either language.");

                window.ShowPerformanceMonitorSettings();
                Flush(host);
                AssertTitleFits(window, host, vm.UiCopy.MonitorTitle);
                Assert.Equal(monitorBefore, vm.Monitor.Preferences);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("zh-CN", 70, AppTheme.Light)]
    [InlineData("zh-CN", 100, AppTheme.Light)]
    [InlineData("zh-CN", 130, AppTheme.Light)]
    [InlineData("en-US", 70, AppTheme.Light)]
    [InlineData("en-US", 100, AppTheme.Light)]
    [InlineData("en-US", 130, AppTheme.Light)]
    [InlineData("zh-CN", 70, AppTheme.Dark)]
    [InlineData("zh-CN", 100, AppTheme.Dark)]
    [InlineData("zh-CN", 130, AppTheme.Dark)]
    [InlineData("en-US", 70, AppTheme.Dark)]
    [InlineData("en-US", 100, AppTheme.Dark)]
    [InlineData("en-US", 130, AppTheme.Dark)]
    public void Home_ProfileSubtitlesAreSlightlySmallerQuieterAndDoNotIntersectTurboStrategyButtons(string language, int percent, string theme)
    {
        RunOnSta(() =>
        {
            var vm = CreateViewModel(new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme, WindowScalePercent: percent), new MemorySettings());
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var host = ArrangeOffline(window, vm, percent, drawer: false);
                foreach (var name in new[] { "OfficeProfileRadio", "BalancedProfileRadio", "TurboProfileRadio", "CustomProfileRadio" })
                {
                    var radio = Assert.IsType<RadioButton>(window.FindName(name));
                    radio.ApplyTemplate();
                    var subtitle = Assert.IsType<TextBlock>(radio.Template.FindName("ProfileDescription", radio));
                    Assert.Equal(8.2, subtitle.FontSize, 3);
                    Assert.Equal(.94, subtitle.Opacity, 3);
                    var background = ReadColor(radio.Background);
                    var ink = ReadColor(subtitle.Foreground);
                    var visibleInk = Color.FromRgb(
                        (byte)Math.Round(ink.R * subtitle.Opacity + background.R * (1 - subtitle.Opacity)),
                        (byte)Math.Round(ink.G * subtitle.Opacity + background.G * (1 - subtitle.Opacity)),
                        (byte)Math.Round(ink.B * subtitle.Opacity + background.B * (1 - subtitle.Opacity)));
                    // V1.0.8 Snapshot 9: the user asked for lighter subtitles. This floor only pins the grey
                    // chosen then (#8592A5, about 2.3 to 2.6:1 on these cards); it is no readability guarantee.
                    Assert.True(Contrast(visibleInk, background) >= 2.25,
                        $"{name}'s secondary subtitle fell below the chosen grey's contrast in {language}/{theme}/{percent}%.");
                }

                var turbo = Assert.IsType<RadioButton>(window.FindName("TurboProfileRadio"));
                var description = Assert.IsType<TextBlock>(turbo.Template.FindName("ProfileDescription", turbo));
                var subtitleInk = TextInkBounds(description, host);
                var quiet = Assert.IsType<RadioButton>(window.FindName("TurboQuietRadio"));
                var high = Assert.IsType<RadioButton>(window.FindName("TurboHighRadio"));
                var quietBounds = quiet.TransformToAncestor(host).TransformBounds(new Rect(quiet.RenderSize));
                var highBounds = high.TransformToAncestor(host).TransformBounds(new Rect(high.RenderSize));
                Assert.False(subtitleInk.IntersectsWith(quietBounds), $"Turbo subtitle overlaps Quiet at {language}/{percent}%.");
                Assert.False(subtitleInk.IntersectsWith(highBounds), $"Turbo subtitle overlaps High at {language}/{percent}%.");
                Assert.True(quietBounds.Right <= highBounds.Left + .1, "Turbo strategy buttons must not overlap each other.");
            }
            finally { window.Close(); }
        });
    }

    // The title is one line beside the page's icon; the longest one must show whole, not end in "…".
    private static void AssertTitleFits(MainWindow window, Border host, string expected)
    {
        var title = Assert.IsType<TextBlock>(window.FindName("DrawerTitleText"));
        var drawer = Assert.IsType<Border>(window.FindName("DrawerPanel"));
        var close = Assert.IsType<Button>(window.FindName("DrawerCloseButton"));
        Assert.Equal(expected, title.Text);
        Assert.Equal(TextWrapping.NoWrap, title.TextWrapping);
        var titleBounds = title.TransformToAncestor(host).TransformBounds(new Rect(title.RenderSize));
        var drawerBounds = drawer.TransformToAncestor(host).TransformBounds(new Rect(drawer.RenderSize));
        var closeBounds = close.TransformToAncestor(host).TransformBounds(new Rect(close.RenderSize));
        Assert.True(titleBounds.Left >= drawerBounds.Left && titleBounds.Right <= closeBounds.Left,
            "The page title must stay between the page's icon and the close button.");
        var measured = new FormattedText(title.Text, CultureInfo.CurrentUICulture, title.FlowDirection,
            new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch),
            title.FontSize, title.Foreground, VisualTreeHelper.GetDpi(title).PixelsPerDip);
        Assert.True(measured.Width <= title.ActualWidth + .5, $"\"{title.Text}\" is cut: it needs {measured.Width:0.0} and has {title.ActualWidth:0.0}.");
    }

    private static Rect TextInkBounds(TextBlock text, Visual ancestor)
    {
        var ink = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize, text.Foreground, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return text.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0,
            Math.Min(text.ActualWidth, ink.WidthIncludingTrailingWhitespace), Math.Min(text.ActualHeight, ink.Height)));
    }

    private static MainWindowViewModel CreateViewModel(ApplicationSettings settings, IApplicationSettingsStore store) =>
        new(HomeDashboardFactory.Create(
            new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline Snapshot 4 announcement test", "Core Ultra 9 275HX", "test", 24, 24),
            ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]), settings, store, new NoStartup());

    private static Border ArrangeOffline(MainWindow window, MainWindowViewModel vm, int percent, bool drawer)
    {
        var viewport = Assert.IsType<Viewbox>(window.Content);
        window.Content = null;
        viewport.DataContext = vm;
        var host = new Border { Child = viewport, DataContext = vm };
        TextElement.SetFontFamily(host, window.FontFamily);
        TextElement.SetForeground(host, window.Foreground);
        host.Resources.MergedDictionaries.Add(window.Resources);
        var size = new Size((drawer ? 940 : 580) * percent / 100d, WindowScaleGeometry.LogicalHeight * percent / 100d);
        host.Measure(size);
        host.Arrange(new Rect(size));
        Flush(host);
        return host;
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

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent)) yield return parent;
    }

    private static Color ReadColor(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static double Contrast(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte value)
            {
                var channel = value / 255d;
                return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
            }
            return (.2126 * Linear(color.R)) + (.7152 * Linear(color.G)) + (.0722 * Linear(color.B));
        }
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Offline Snapshot 4 presentation check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public int SaveCount { get; private set; }
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) => SaveCount++;
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in announcement tests.");
    }
}
