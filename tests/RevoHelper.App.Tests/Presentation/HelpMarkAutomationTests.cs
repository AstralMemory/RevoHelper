using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RevoHelper.App.Controls;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// Snapshot 9 review: a help icon reached with Tab was a Border with no automation peer, so a screen
// reader found only the "?" inside. Each is now one item named for its row, read as "说明" / "Help",
// with the explanation of its tooltip as help text.
[Collection("Display language")]
public sealed class HelpMarkAutomationTests
{
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void EveryQuestionMark_ReadsItsRowAndItsExplanation(string language)
    {
        RunOnSta(() =>
        {
            // Presentation only: no App startup, native window, controller, settings write or hardware call.
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
                new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline help mark test", "Core Ultra 9 275HX", "test", 24, 24),
                ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]),
                new ApplicationSettings(UiLanguageCode: language), new MemorySettings(), new NoStartup());
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                var viewport = Assert.IsType<Viewbox>(window.Content);
                window.Content = null;
                var host = new Border { Child = viewport, DataContext = vm };
                host.Resources.MergedDictionaries.Add(window.Resources);
                host.Measure(new Size(940, WindowScaleGeometry.LogicalHeight));
                host.Arrange(new Rect(0, 0, 940, WindowScaleGeometry.LogicalHeight));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                // The marks that stand by themselves, and the one each explained row draws beside its title.
                var alone = Below<HelpMark>(host).ToList();
                var rows = Below<SettingRow>(host).Where(row => !string.IsNullOrEmpty(row.Help)).ToList();
                Assert.Equal(4, alone.Count);
                Assert.True(rows.Count >= 10, $"Only {rows.Count} rows explain themselves; the pages moved.");
                foreach (var row in rows)
                {
                    row.ApplyTemplate();
                    var mark = Assert.IsType<HelpMark>(row.Template.FindName("HelpPart", row));
                    Assert.Equal(Visibility.Visible, mark.Visibility);
                    Assert.Equal(row.Title, UIElementAutomationPeer.CreatePeerForElement(mark).GetName());
                    Assert.Equal(row.Help, UIElementAutomationPeer.CreatePeerForElement(mark).GetHelpText());
                    alone.Add(mark);
                }
                // A row without an explanation shows no mark, so Tab does not stop on an empty one.
                var plain = Below<SettingRow>(host).First(row => string.IsNullOrEmpty(row.Help) && !string.IsNullOrEmpty(row.Title));
                plain.ApplyTemplate();
                Assert.Equal(Visibility.Collapsed, Assert.IsType<HelpMark>(plain.Template.FindName("HelpPart", plain)).Visibility);
                foreach (var mark in alone)
                {
                    var peer = UIElementAutomationPeer.CreatePeerForElement(mark);
                    var name = peer.GetName();
                    var help = peer.GetHelpText();
                    // Named for what it explains: the text just before it.
                    if (LogicalTreeHelper.GetParent(mark) is StackPanel panel)
                        Assert.Equal(Assert.IsType<TextBlock>(panel.Children[panel.Children.IndexOf(mark) - 1]).Text, name);
                    Assert.False(string.IsNullOrWhiteSpace(name));
                    Assert.False(string.IsNullOrWhiteSpace(help), $"{name} has no help text.");
                    Assert.Equal(UiTextCatalog.Translate("说明", language), peer.GetLocalizedControlType());
                    Assert.Null(peer.GetChildren());
                    Assert.True(mark.Focusable);
                    Assert.Equal(true, ToolTipService.GetShowsToolTipOnKeyboardFocus(mark));
                    Assert.Equal(mark.ToolTip, help);
                    if (language == "en-US")
                    {
                        Assert.DoesNotMatch(Han, name);
                        Assert.DoesNotMatch(Han, help);
                    }
                }

                string Help(string name) => UIElementAutomationPeer.CreatePeerForElement(
                    Assert.IsType<HelpMark>(window.FindName(name))).GetHelpText();
                string RowHelp(string name) => Assert.IsType<SettingRow>(window.FindName(name)).Help!;
                string T(string text) => UiTextCatalog.Translate(text, language);
                Assert.Equal(vm.UiCopy.AutomaticUpdateCheckDescription, RowHelp("AutomaticUpdateCheckRow"));
                Assert.Equal(T("默认关闭，适用于所有性能档位。空闲时临时限频，忙碌或切换档位即恢复，不改原设置。负载升高会恢复原限制；Windows 频率响应可能延迟 5–10 秒。"), RowHelp("DynamicPowerRow"));
                Assert.Equal(T("只退出官方控制中心的窗口和托盘这一次；手动打开或重新登录后会恢复。后台服务和 OSD 热键保留，整机模式、风扇、灯光照常可用。RevoHelper 可以与官方控制台共存，请保留 GCUBridge、GCUService 和 OSD 热键后台运行。"),
                    RowHelp("OfficialConsoleExitRow"));
                Assert.Equal(T("按步统一调整所有核心的电压-频率曲线。负值请求下调曲线，实际效果取决于固件。只在点“应用”时发送一次，不会自动重试；重启后本程序不会重新应用。请勿与 BIOS 或其他工具设置的曲线混用。"),
                    Help("AmdCurveHelpIcon"));
                Assert.Equal(T("长期退出"), UIElementAutomationPeer.CreatePeerForElement(
                    Assert.IsType<HelpMark>(window.FindName("LongTermOfficialConsoleExitHelpIcon"))).GetName());
            }
            finally
            {
                window.Close();
                vm.Experiments.Dispose();
                UiLanguageService.Current.SetLanguage("zh-CN");
            }
        });
    }

    private static readonly Regex Han = new(@"\p{IsCJKUnifiedIdeographs}");

    private static IEnumerable<T> Below<T>(DependencyObject root)
    {
        if (root is T found) yield return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Below<T>(child))
                yield return nested;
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Offline help mark check timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in help mark tests.");
    }
}
