using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;
using RevoHelper.Core.Telemetry;

namespace RevoHelper.App.Tests.Presentation;

/// <summary>The home page laid out offline: this machine's devices, no settings file, no startup task.</summary>
internal static class OfflineHomeWindow
{
    public static MainWindowViewModel CreateViewModel(string language, Func<SystemStatusSnapshot>? reader = null) =>
        new(HomeDashboardFactory.Create(
                new MachineIdentity("MECHREVO", "YAOSHI", "Offline", "Intel(R) Core(TM) Ultra 9 275HX", "test", 24, 24),
                ["Intel(R) Graphics", "NVIDIA GeForce RTX 5090 Laptop GPU"]),
            new ApplicationSettings(UiLanguageCode: language), new NoSettings(), new NoStartup(),
            systemStatusReader: reader ?? (() => SystemStatusSnapshot.Unavailable));

    // Detached from the never-shown window, as the other offline layout tests do.
    public static void Arrange(MainWindow window, MainWindowViewModel vm)
    {
        var viewport = Assert.IsType<Viewbox>(window.Content);
        window.Content = null;
        viewport.DataContext = vm;
        var host = new Border { Child = viewport, DataContext = vm };
        TextElement.SetFontFamily(host, window.FontFamily);
        host.Resources.MergedDictionaries.Add(window.Resources);
        var size = new Size(580, WindowScaleGeometry.LogicalHeight);
        host.Measure(size);
        host.Arrange(new Rect(size));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        host.UpdateLayout();
    }

    public static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class NoSettings : IApplicationSettingsStore
    {
        public ApplicationSettings Load() => new();
        public void Save(ApplicationSettings settings) { }
    }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }
}
