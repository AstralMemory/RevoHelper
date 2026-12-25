using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control.DynamicPower;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Presentation;

[Collection("Display language")]
public sealed class Snapshot4CopyTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void ProfileSubtitlesAreSlightlySmallerAndQuieterWithoutChangingTitles()
    {
        var document = Load();
        var subtitle = Named(document, "ProfileDescription");
        Assert.Equal("8.2", (string?)subtitle.Attribute("FontSize"));
        Assert.Equal("0.94", (string?)subtitle.Attribute("Opacity"));
        Assert.Equal("{DynamicResource ProfileDescriptionBrush}", (string?)subtitle.Attribute("Foreground"));
        var profileStyle = document.Descendants().Single(element =>
            (string?)element.Attribute(Xaml + "Key") == "ProfileRadioStyle");
        Assert.Contains(profileStyle.Elements(), element =>
            (string?)element.Attribute("Property") == "FontSize" &&
            (string?)element.Attribute("Value") == "{StaticResource TypeTitle}");
        Assert.Equal("双策略高性能档", LocalizedUiCopy.Chinese.TurboDescription);
    }

    [Fact]
    public void AnnouncementsKeepVersionNoticeAndLinksWithoutTheLongReleaseInformationCard()
    {
        var drawer = Named(Load(), "AnnouncementsDrawerContent");
        foreach (var binding in new[]
        {
            "Version", "UpdatedDate", "NoticeTitle", "Notice", "ProjectButton", "DownloadsButton", "FeedbackButton"
        })
            Assert.Contains(drawer.Descendants(), element =>
                element.Attributes().Any(attribute => attribute.Value == $"{{Binding Announcements.{binding}}}" ||
                    attribute.Value == $"{{Binding Announcements.{binding}, Mode=OneWay}}"));

        foreach (var removed in new[]
        {
            "ReleaseTitle", "Release", "CompatibilityTitle", "Compatibility", "UsageTitle", "Usage",
            "DevelopmentTitle", "Development", "FeedbackTitle", "Feedback"
        })
            Assert.DoesNotContain(drawer.Descendants(), element =>
                element.Attributes().Any(attribute => attribute.Value == $"{{Binding Announcements.{removed}}}"));

        // The version, the notice and the mirrors; the links are rows.
        Assert.Equal(3, drawer.Elements().Single().Elements().Count(element => element.Name.LocalName == "Border"));
    }

    // V1.1.1 S5: only the rules are behind the question mark; how far the watch has got is on the page.
    [Fact]
    public void DynamicPowerKeepsMechanismBenefitProgressStatusAndControlsVisible()
    {
        var drawer = Named(Load(), "MoreProfilesDrawerContent");
        Assert.DoesNotContain(drawer.Descendants(), element => element.Name.LocalName is "Expander" or "ToolTip");
        var row = Named(drawer, "DynamicPowerRow");
        Assert.Contains("最近 10 分钟至少 90% 空闲时，临时限制至 3 GHz", (string?)row.Attribute("Note"));
        foreach (var rule in new[] { "默认关闭，适用于所有性能档位", "忙碌或切换档位即恢复，不改原设置", "5–10 秒" })
            Assert.Contains(rule, (string?)row.Attribute("Help"));
        Assert.Contains("可同时降低 CPU 功耗和温度", (string?)Named(drawer, "DynamicPowerBenefitText").Attribute("Text"));
        foreach (var name in new[] { "DynamicPowerToggle", "DynamicPowerStatus", "DynamicRecoverButton" })
            Assert.DoesNotContain(Named(drawer, name).AncestorsAndSelf().TakeWhile(element => element != drawer), element => element.Attribute("Visibility") is not null);
        // The bar and its line show only while the watch runs.
        Assert.Contains("Experiments.IsDynamicObserving", (string?)Named(drawer, "DynamicPowerProgress").Attribute("Visibility"));
        Assert.Contains("Experiments.DynamicProgress", (string?)Named(drawer, "DynamicPowerProgressText").Attribute("Text"));
    }

    [Fact]
    public void OfficialConsoleRowHasTheOneCoexistenceExplanationAndTheBackendRequirement()
    {
        var page = Named(Load(), "SettingsDrawerContent");
        Assert.DoesNotContain("OfficialConsoleInstructionText", page.ToString(), StringComparison.Ordinal);
        var explanation = Assert.Single(page.Descendants().Attributes(), attribute => attribute.Value.Contains("共存", StringComparison.Ordinal));
        Assert.Same(Named(page, "OfficialConsoleExitRow"), explanation.Parent);
        Assert.Equal("Help", explanation.Name.LocalName);
        foreach (var kept in new[] { "GCUBridge", "GCUService", "OSD", "运行" }) Assert.Contains(kept, explanation.Value);
    }

    // V1.1.1 S7: the row says when it switches; the question mark says what counts as idle and that it does not switch back.
    [Fact]
    public void OfficeWhenIdle_SaysWhenItSwitchesAndWhatItLeavesAlone()
    {
        var drawer = Named(Load(), "MoreProfilesDrawerContent");
        var row = Named(drawer, "OfficeWhenIdleRow");
        Assert.Contains("空闲时切到办公模式", (string?)row.Attribute("Title"));
        Assert.Contains("鼠标键盘 5 分钟没动、CPU 也空闲", (string?)row.Attribute("Note"));
        foreach (var rule in new[] { "默认关闭", "90%", "全屏", "每次离开只切一次", "不会自动切回" })
            Assert.Contains(rule, (string?)row.Attribute("Help"));
        Assert.Equal("{Binding OfficeWhenIdle, Mode=TwoWay}", (string?)Named(row, "OfficeWhenIdleToggle").Attribute("IsChecked"));
        Assert.Contains("OfficeWhenIdle,", (string?)Named(drawer, "OfficeWhenIdleProgressText").Attribute("Visibility"));
        Assert.Contains("HasOfficeWhenIdleResult,", (string?)Named(drawer, "OfficeWhenIdleResultText").Attribute("Visibility"));
    }

    [Theory]
    [InlineData("默认关闭，适用于所有性能档位。空闲时临时限频，忙碌或切换档位即恢复，不改原设置。负载升高会恢复原限制；Windows 频率响应可能延迟 5–10 秒。")]
    [InlineData("可同时降低 CPU 功耗和温度")]
    [InlineData("只退出官方控制中心的窗口和托盘这一次；手动打开或重新登录后会恢复。后台服务和 OSD 热键保留，整机模式、风扇、灯光照常可用。RevoHelper 可以与官方控制台共存，请保留 GCUBridge、GCUService 和 OSD 热键后台运行。")]
    public void NewHelperCopyHasEnglishTranslation(string text)
    {
        Assert.True(UiTextCatalog.HasTranslation(text));
        Assert.Equal(text, UiTextCatalog.Translate(text, "zh-CN"));
        Assert.NotEqual(text, UiTextCatalog.Translate(text, "en-US"));
    }

    [Theory]
    [InlineData("zh-CN", AppTheme.Light)]
    [InlineData("zh-CN", AppTheme.Dark)]
    [InlineData("en-US", AppTheme.Light)]
    [InlineData("en-US", AppTheme.Dark)]
    public void DynamicSaving_BothLanguagesAndThemesKeepReadableCopyAndLiveProgress(string language, string theme)
    {
        RunOnSta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var controller = new FakeDynamicPower();
            using var experiments = new ExperimentalControlsViewModel(controller,
                dispatch: action => dispatcher.BeginInvoke(action));
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
                new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline Snapshot 4 tooltip test", "Core Ultra 9 275HX", "test", 24, 24),
                ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]),
                new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme),
                new MemorySettings(), new NoStartup(), experiments: experiments);
            vm.OpenMoreProfiles();
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                var viewport = Assert.IsType<Viewbox>(window.Content);
                window.Content = null;
                var host = new Border { Child = viewport, DataContext = vm };
                host.Resources.MergedDictionaries.Add(window.Resources);
                host.Measure(new Size(940, WindowScaleGeometry.LogicalHeight));
                host.Arrange(new Rect(0, 0, 940, WindowScaleGeometry.LogicalHeight));
                Flush();
                host.UpdateLayout();
                var row = Assert.IsType<RevoHelper.App.Controls.SettingRow>(window.FindName("DynamicPowerRow"));
                var help = Assert.IsType<HelpMark>(row.Template.FindName("HelpPart", row));
                Assert.Equal(Visibility.Visible, help.Visibility);
                Assert.Equal(UiTextCatalog.Translate("默认关闭，适用于所有性能档位。空闲时临时限频，忙碌或切换档位即恢复，不改原设置。负载升高会恢复原限制；Windows 频率响应可能延迟 5–10 秒。", language), help.ToolTip);
                var progress = Assert.IsType<StackPanel>(window.FindName("DynamicPowerProgress"));
                var bar = Assert.Single(progress.Children.OfType<RevoHelper.App.Controls.LevelBar>());
                var line = Assert.IsType<TextBlock>(window.FindName("DynamicPowerProgressText"));
                Assert.True(line.ActualHeight > 0, "The watch runs, so its progress must show.");
                Assert.Equal("20%", bar.Reading);
                Assert.Equal(UiTextCatalog.Translate("观察窗口：120 / 600 秒 · 空闲 90%", language), line.Text);
                Assert.Equal((Color)ColorConverter.ConvertFromString(AppTheme.ColorOf("MutedBrush", theme)), Assert.IsType<SolidColorBrush>(line.Foreground).Color);

                // The fake mutates only its in-memory status; no hardware or watchdog is started.
                Assert.True(experiments.PauseForManualControlAsync().GetAwaiter().GetResult());
                Flush();
                Assert.Equal(UiTextCatalog.Translate("观察窗口：180 / 600 秒 · 空闲 95%", language), line.Text);
                Assert.Equal("30%", bar.Reading);
            }
            finally
            {
                window.Close();
                UiLanguageService.Current.SetLanguage("zh-CN");
            }
        });
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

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
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Offline tooltip check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class FakeDynamicPower : IDynamicPowerController
    {
        public DynamicPowerStatus Status { get; private set; } = new(true, "动态节能正在观察。", 120, false, false, 90);
        public Task SetEnabledAsync(bool enabled, CancellationToken token) => Task.CompletedTask;
        public Task ObserveAsync(HardwareTelemetrySnapshot sample, CancellationToken token) => Task.CompletedTask;
        public Task RecoverAsync(CancellationToken token) => Task.CompletedTask;
        public Task PauseAsync(string reason, CancellationToken token) => Task.CompletedTask;
        public Task PrepareForExternalChangeAsync(string reason, CancellationToken token)
        {
            Status = Status with { IdleSeconds = 180, IdlePercent = 95 };
            return Task.CompletedTask;
        }
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in tooltip tests.");
    }

    private static XElement Named(XContainer root, string name) => root.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    private static XDocument Load()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "src", "RevoHelper.App", "MainWindow.xaml");
            if (File.Exists(path)) return XDocument.Load(path);
        }
        throw new FileNotFoundException("MainWindow.xaml");
    }
}
