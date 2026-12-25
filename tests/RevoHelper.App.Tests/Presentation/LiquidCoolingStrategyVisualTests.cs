using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

[Collection("Display language")]
public sealed class LiquidCoolingStrategyVisualTests
{
    [Theory]
    [InlineData("zh-CN", AppTheme.Light)]
    [InlineData("zh-CN", AppTheme.Dark)]
    [InlineData("en-US", AppTheme.Light)]
    [InlineData("en-US", AppTheme.Dark)]
    public void OfflineWaterStrengthsStandInOneRowAndMarkTheStateReadBack(string language, string theme)
    {
        RunOnSta(() =>
        {
            var vm = new MainWindowViewModel(HomeDashboardFactory.Create(
                new MachineIdentity("MECHREVO", "YAOSHI Series", "Offline water strategy", "Core Ultra 9 275HX", "preview", 24, 24),
                ["Intel Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]),
                new ApplicationSettings(UiLanguageCode: language, UiThemeCode: theme), new MemorySettings(), new NoStartup());
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.IsLiquidCoolingConnected))!.SetValue(vm, true);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.ActiveDrawer))!.SetValue(vm, HomeDrawer.LiquidCooling);
            var window = new MainWindow(vm) { AllowApplicationClose = true };
            try
            {
                typeof(MainWindow).GetMethod("OpenDrawer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                var viewport = Assert.IsType<Viewbox>(window.Content);
                window.Content = null;
                var host = new Border { Child = viewport, DataContext = vm };
                host.Resources.MergedDictionaries.Add(window.Resources);
                void Layout()
                {
                    host.Measure(new Size(940, WindowScaleGeometry.LogicalHeight));
                    host.Arrange(new Rect(0, 0, 940, WindowScaleGeometry.LogicalHeight));
                    host.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
                Layout();
                var strategy = Assert.IsType<UniformGrid>(window.FindName("LiquidCoolingStrategySection"));
                var choices = strategy.Children.OfType<RadioButton>().ToArray();
                Assert.True(strategy.IsEnabled);
                Assert.Equal(new[] { "自动", "更安静", "安静", "均衡", "最大" }.Select(label => UiTextCatalog.Translate(label, language)), choices.Select(choice => choice.Content));
                Assert.Equal("Balanced", Assert.Single(choices, choice => choice.IsChecked == true).Tag);
                foreach (var choice in choices)
                {
                    // One row of five equal choices, each wide enough for its word.
                    Assert.Equal(choices[0].ActualWidth, choice.ActualWidth, 1);
                    Assert.Equal(32, choice.ActualHeight);
                    var label = Assert.Single(Descendants(choice).OfType<TextBlock>());
                    var place = label.TransformToAncestor(choice).TransformBounds(new Rect(label.RenderSize));
                    Assert.True(place.Left >= 2 && place.Right <= choice.ActualWidth - 2, $"{label.Text} does not fit its button.");
                }
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RevoHelper.sln"))) directory = directory.Parent;
                Assert.NotNull(directory);
                var output = Path.Combine(directory.FullName, "artifacts", "liquid-cooling-release-ui-preview");
                Directory.CreateDirectory(output);
                var bitmap = new RenderTargetBitmap(940, (int)WindowScaleGeometry.LogicalHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(output, $"water-{language}-{theme}.png"))) encoder.Save(file);

                // In-memory status only; no controller and no device methods are invoked.
                vm.SelectedLiquidCoolingFanMode = LiquidCoolingFanMode.Auto;
                Layout();
                Assert.Equal("Auto", Assert.Single(choices, choice => choice.IsChecked == true).Tag);
                // A disconnected cooler cannot be set, but the row stays where it is.
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.IsLiquidCoolingConnected))!.SetValue(vm, false);
                typeof(MainWindowViewModel).GetMethod("RefreshLiquidCoolingActions", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null);
                Layout();
                Assert.False(strategy.IsEnabled);
                Assert.Equal(Visibility.Visible, strategy.Visibility);
            }
            finally { window.Close(); vm.Experiments.Dispose(); UiLanguageService.Current.SetLanguage("zh-CN"); }
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Offline water rendering timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class MemorySettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) => throw new InvalidOperationException("No settings writes in offline previews.");
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("No startup changes in offline previews.");
    }
}
