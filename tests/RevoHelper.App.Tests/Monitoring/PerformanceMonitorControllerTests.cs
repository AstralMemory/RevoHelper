using System.Runtime.ExceptionServices;
using RevoHelper.App.Monitoring;
using RevoHelper.App.Settings;
using RevoHelper.Core.Monitoring;

namespace RevoHelper.App.Tests.Monitoring;

public sealed class PerformanceMonitorControllerTests
{
    [Fact]
    public void ExplicitAdd_CreatesOnlyChosenRecord_AndPinsMatchingIdentityWithoutWindowEnumeration() => RunOnSta(() =>
    {
        using var context = new Context(new(741, DateTimeOffset.UtcNow.AddMinutes(-1), "user-added", "user-added.exe"));
        Assert.True(context.Panel.IsAutomatic);
        Assert.Empty(context.Panel.Programs);
        Assert.Equal(0, context.Resolver.Calls);
        Assert.Equal(0, context.Source.StartCalls);

        context.Panel.AddProgram(@"C:\Games\user-added.exe");

        Assert.False(context.Panel.IsAutomatic);
        var entry = Assert.Single(context.Panel.Programs);
        Assert.Equal(@"C:\Games\user-added.exe", entry.ExecutablePath);
        Assert.Equal(entry.Id, Assert.Single(context.Records.Load()).Id);
        Assert.NotNull(entry.LastSelectedAtUtc);
        Assert.Equal(741, context.Source.LastPinned!.ProcessId);
        Assert.Equal(context.Resolver.Result!.StartedAtUtc, context.Source.LastPinned.StartedAtUtc);
        Assert.Equal(new[] { @"C:\Games\user-added.exe" }, context.Resolver.RequestedPaths);
        Assert.Equal(0, context.Source.StartCalls); // Merely editing settings does not start FPS/ETW or a meter HWND.
    });

    [Fact]
    public void MissingManualProgram_PinsUnavailablePlaceholder_AndReturningToAutoClearsPinWithoutResolverScan() => RunOnSta(() =>
    {
        using var context = new Context(null);
        context.Panel.AddProgram(@"C:\Games\not-running.exe");

        Assert.False(context.Panel.IsAutomatic);
        Assert.Equal(-1, context.Source.LastPinned!.ProcessId);
        Assert.Equal("not-running.exe", context.Source.LastPinned.DisplayName);
        var lookupCalls = context.Resolver.Calls;

        context.Panel.IsAutomatic = true;

        Assert.Null(context.Source.LastPinned);
        Assert.Equal(lookupCalls, context.Resolver.Calls);
        Assert.Single(context.Records.Load());
        Assert.Equal(0, context.Source.StartCalls);
    });

    [Fact]
    public void RemoveSelectedProgram_RemovesOnlyRecord_AndDisposeStopsOnlyFakeSource() => RunOnSta(() =>
    {
        using var context = new Context(null);
        Directory.CreateDirectory(context.DirectoryPath);
        var executable = Path.Combine(context.DirectoryPath, "user-added.exe");
        File.WriteAllText(executable, "test marker; never executed");
        context.Panel.AddProgram(executable);

        context.Panel.RemoveSelectedProgram();

        Assert.Empty(context.Panel.Programs);
        Assert.Empty(context.Records.Load());
        Assert.Equal("test marker; never executed", File.ReadAllText(executable));
        Assert.Equal(-1, context.Source.LastPinned!.ProcessId);
        context.CloseController();
        Assert.Equal(1, context.Source.DisposeCalls);
        Assert.Equal(1, context.Source.StopCalls);
        Assert.Equal(0, context.Source.StartCalls);
    });

    [Fact]
    public void Restart_RestoresManualSelectionEvenWhenProgramIsNotRunning() => RunOnSta(() =>
    {
        using var first = new Context(null);
        first.Panel.AddProgram(@"C:\Games\first.exe");
        first.Panel.AddProgram(@"C:\Games\chosen.exe");
        var selectedId = first.Panel.SelectedProgram!.Id;
        Assert.Equal(-1, first.Source.LastPinned!.ProcessId);
        first.CloseController();
        // Simulate the saved enabled state without opening a real monitor HWND.
        var settings = new PerformanceMonitorSettingsStore(Path.Combine(first.DirectoryPath, "monitor.json"));
        settings.Save(settings.Load() with { Enabled = true });

        using var restarted = new Context(null, first.DirectoryPath);

        Assert.True(restarted.Panel.IsEnabled);
        Assert.True(restarted.Panel.IsManual);
        Assert.Equal(selectedId, restarted.Panel.SelectedProgram!.Id);
        Assert.Equal(@"C:\Games\chosen.exe", restarted.Panel.SelectedProgram.ExecutablePath);
        restarted.Panel.BackgroundOpacity = 0.75;
        Assert.False(settings.Load().IsAutomatic);
        Assert.Equal(selectedId, settings.Load().SelectedProgramId);
        Assert.Equal(0, restarted.Source.StartCalls);
        Assert.Equal(0, restarted.Resolver.Calls);
    });

    [Fact]
    public void Restart_RestoresAutomaticModeAndSelectionAfterSwitchingBackFromManual() => RunOnSta(() =>
    {
        using var first = new Context(null);
        first.Panel.AddProgram(@"C:\Games\first.exe");
        first.Panel.AddProgram(@"C:\Games\chosen.exe");
        var selectedId = first.Panel.SelectedProgram!.Id;
        first.Panel.IsAutomatic = true;
        first.CloseController();

        using var restarted = new Context(null, first.DirectoryPath);

        Assert.True(restarted.Panel.IsAutomatic);
        Assert.Equal(selectedId, restarted.Panel.SelectedProgram!.Id);
        Assert.Equal(0, restarted.Source.StartCalls);
    });

    [Fact]
    public void RemovingManualSelection_PersistsRemainingSelectionWithoutChangingMode() => RunOnSta(() =>
    {
        using var first = new Context(null);
        first.Panel.AddProgram(@"C:\Games\first.exe");
        first.Panel.AddProgram(@"C:\Games\remove.exe");
        first.Panel.RemoveSelectedProgram();
        first.CloseController();

        using var restarted = new Context(null, first.DirectoryPath);

        Assert.True(restarted.Panel.IsManual);
        Assert.Equal(@"C:\Games\first.exe", restarted.Panel.SelectedProgram!.ExecutablePath);
        restarted.Panel.RemoveSelectedProgram();
        Assert.True(restarted.Panel.IsManual);
        Assert.Null(restarted.Panel.SelectedProgram);
        Assert.Null(new PerformanceMonitorSettingsStore(Path.Combine(first.DirectoryPath, "monitor.json")).Load().SelectedProgramId);
        Assert.Equal(-1, restarted.Source.LastPinned!.ProcessId);
    });

    [Fact]
    public void LayoutAndReadingChoices_AreSaved_AndMemoryIsNotReadWhileTheMonitorIsOff() => RunOnSta(() =>
    {
        using var context = new Context(null);

        context.Panel.IsVerticalLayout = true;
        context.Panel.ShowsGpuPower = false;

        var saved = new PerformanceMonitorSettingsStore(Path.Combine(context.DirectoryPath, "monitor.json")).Load();
        Assert.Equal(MonitorLayout.Vertical, saved.Layout);
        Assert.False(saved.Shows(MonitorItem.GpuPower));
        Assert.True(saved.Shows(MonitorItem.MemoryUsed));
        Assert.Equal(0, context.MemoryReads);
        Assert.Equal(0, context.Source.StartCalls);
    });

    [Fact]
    public void PickingAWindowPinsThatInstanceAndPersistsOnlyItsImage() => RunOnSta(() =>
    {
        var older = new ProcessTarget(8201, DateTimeOffset.UtcNow.AddDays(-1), "ra3_demo.game", "private window title");
        var newer = older with { ProcessId = 8202, StartedAtUtc = DateTimeOffset.UtcNow, DisplayName = "other private title" };
        var windows = new WindowList([older, newer]);
        using var context = new Context(newer, windows: windows);
        context.Panel.IsManual = true;
        Assert.Equal(0, windows.Reads);
        Assert.Equal(2, context.Panel.ReadWindowsAsync().GetAwaiter().GetResult().Count);
        Assert.Empty(context.Records.Load());
        context.Resolver.WindowPath = @"D:\Games\ra3_demo.game";
        Assert.True(context.Panel.AddWindow(older));
        Assert.Equal(older.ProcessId, context.Source.LastPinned!.ProcessId);
        Assert.Equal(older.StartedAtUtc, context.Source.LastPinned.StartedAtUtc);
        Assert.Equal("ra3_demo.game", context.Source.LastPinned.DisplayName);
        Assert.Equal("ra3_demo.game", Assert.Single(context.Records.Load()).DisplayName);
        Assert.DoesNotContain("private", File.ReadAllText(Path.Combine(context.DirectoryPath, "monitor-programs.json")));
        Assert.Equal(0, context.Resolver.Calls);
        Assert.Equal(0, context.Source.StartCalls);
        context.Panel.OnlyInFullScreen = true;
        context.Panel.IsEnabled = true;
        Assert.Equal(older.ProcessId, context.Source.LastPinned.ProcessId);
        Assert.Equal(1, windows.Reads);
        context.Panel.IsEnabled = false;
        context.Panel.IsAutomatic = true;
        Assert.Null(context.Source.LastPinned);
    });

    [Fact]
    public void ExitedWindowDoesNotReplaceAnExistingSelectionOrExposeItsTitle() => RunOnSta(() =>
    {
        using var context = new Context(new(731, DateTimeOffset.UtcNow, "kept", "kept.exe"));
        context.Panel.AddProgram(@"C:\Games\kept.exe");
        var warning = "";
        context.Panel.ProblemReported += s => warning = s;
        Assert.False(context.Panel.AddWindow(new(2300, DateTimeOffset.UnixEpoch, "gone", "private title")));
        Assert.Contains("刷新列表", warning);
        Assert.DoesNotContain("private", warning);
        Assert.Equal(731, context.Source.LastPinned!.ProcessId);
        Assert.Equal("kept.exe", Assert.Single(context.Records.Load()).DisplayName);
    });

    [Fact]
    public void CaptureReportDoesNotStartMonitoringOrGetTheWindowList() => RunOnSta(() =>
    {
        using var context = new Context(null);
        context.Panel.IsManual = true;
        context.Source.Capture = new(FrameRateStatus.Starting, 1, 42, 23, 0, "exit");
        var report = context.Panel.ReadCaptureReport(DateTimeOffset.UtcNow);
        Assert.NotNull(report);
        Assert.False(report.Automatic);
        Assert.Equal("等待自动重试", report.Status);
        Assert.Equal(42, report.Capture.LastExitCode);
        Assert.Equal(0, context.Source.StartCalls);
        context.CloseController();
        Assert.Null(context.Panel.ReadCaptureReport(DateTimeOffset.UtcNow));
    });

    private static void RunOnSta(Action assertion)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { assertion(); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Fake monitor-controller test did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // V1.1.1 S6. The probe here answers "no program fills the screen", then "nothing in front", in turn: neither may bring
    // up the window, so this test opens none.
    [Fact]
    public void OnlyInFullScreen_KeepsTheWindowHidden_ButMeasuresFramesAlready() => RunOnSta(() =>
    {
        using var context = new Context(null);
        context.Panel.OnlyInFullScreen = true;
        Assert.Equal(0, context.FullScreenChecks);   // Nothing to decide while the monitor is off.

        context.Panel.IsEnabled = true;
        var end = DateTime.UtcNow.AddMilliseconds(1300);
        while (DateTime.UtcNow < end)
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

        Assert.Equal(1, context.Source.StartCalls);
        Assert.True(context.FullScreenChecks >= 3, $"Asked {context.FullScreenChecks} times.");
        Assert.Equal(0, context.MemoryReads);   // A hidden window needs no numbers.
        Assert.False(context.Monitor!.IsVisible);
        Assert.Equal(IntPtr.Zero, context.Monitor.Handle);
        Assert.True(new PerformanceMonitorSettingsStore(Path.Combine(context.DirectoryPath, "monitor.json")).Load().OnlyInFullScreen);

        context.Panel.IsEnabled = false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        Assert.Null(context.Monitor);
        Assert.Equal(1, context.Source.StopCalls);
    });

    [Fact]
    public void SettingsThatCannotBeSaved_AreReportedAbove_UntilAChangeIsSavedAgain() => RunOnSta(() =>
    {
        using var context = new Context(null);
        var problems = new List<string>();
        context.Panel.ProblemReported += problems.Add;
        // A folder where the file should be: saving fails.
        var blocked = Path.Combine(context.DirectoryPath, "monitor.json");
        Directory.CreateDirectory(blocked);

        context.Panel.BackgroundOpacity = 0.75;
        Assert.StartsWith("设置暂未保存：", problems[^1]);

        Directory.Delete(blocked);
        context.Panel.BackgroundOpacity = 0.8;
        Assert.Equal("", problems[^1]);
    });

    private sealed class Context : IDisposable
    {
        private readonly PerformanceMonitorController controller;
        private bool closed;
        public string DirectoryPath { get; }
        public PerformanceMonitorPanelViewModel Panel { get; } = new();
        public PerformanceMonitorWindow? Monitor => (PerformanceMonitorWindow?)typeof(PerformanceMonitorController)
            .GetField("monitor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(controller);
        public FakeSource Source { get; } = new();
        public FakeResolver Resolver { get; }
        public MonitorProgramStore Records { get; }
        public int MemoryReads { get; private set; }
        public int FullScreenChecks { get; private set; }

        public Context(ProcessTarget? result, string? directoryPath = null, IProcessTargetProvider? windows = null)
        {
            DirectoryPath = directoryPath ?? Path.Combine(Path.GetTempPath(), "RevoHelper.MonitorController.Tests." + Guid.NewGuid().ToString("N"));
            Resolver = new(result);
            Records = new(Path.Combine(DirectoryPath, "monitor-programs.json"));
            controller = new(Path.Combine(DirectoryPath, "monitor.json"), Panel, Source, Resolver, windows ?? new NoWindowEnumerationTargets(),
                () => { MemoryReads++; return null; },
                _ => { FullScreenChecks++; return FullScreenChecks % 2 == 0 ? null : false; });
        }

        public void CloseController()
        {
            if (closed) return;
            controller.CloseWindows();
            controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
            closed = true;
        }

        public void Dispose()
        {
            CloseController();
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }

    private sealed class FakeSource : IFrameRateSource
    {
        public FrameCaptureDiagnostics? Capture { get; set; }
        public FrameCaptureDiagnostics? GetDiagnostics() => Capture;
        public ProcessTarget? LastPinned { get; private set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public Task StartAsync(CancellationToken cancellationToken = default) { StartCalls++; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken = default) { StopCalls++; return Task.CompletedTask; }
        public void SetPinnedTarget(ProcessTarget? target) => LastPinned = target;
        public FrameRateSnapshot GetSnapshot() => new(LastPinned, null, DateTimeOffset.UtcNow, FrameRateStatus.Stopped);
        public async ValueTask DisposeAsync() { DisposeCalls++; await StopAsync(); }
    }

    private sealed class FakeResolver(ProcessTarget? result) : IManualFrameTargetResolver
    {
        public ProcessTarget? Result { get; } = result;
        public string? WindowPath { get; set; }
        public string? GetWindowExecutablePath(ProcessTarget target) => WindowPath;
        public int Calls => RequestedPaths.Count;
        public List<string> RequestedPaths { get; } = [];
        public ProcessTarget? FindRunning(string executablePath) { RequestedPaths.Add(executablePath); return Result; }
    }

    private sealed class WindowList(ProcessTarget[] items) : IProcessTargetProvider
    {
        public int Reads { get; private set; }
        public IReadOnlyList<ProcessTarget> GetWindowTargets() { Reads++; return items; }
        public ProcessTarget? GetForegroundTarget() => null;
        public bool IsAlive(ProcessTarget target) => items.Any(x => x.ProcessId == target.ProcessId && x.StartedAtUtc == target.StartedAtUtc);
    }

    private sealed class NoWindowEnumerationTargets : IProcessTargetProvider
    {
        public ProcessTarget? GetForegroundTarget() => throw new InvalidOperationException("Controller must let the FPS source follow foreground directly.");
        public bool IsAlive(ProcessTarget target) => target.ProcessId > 0;
        public IReadOnlyList<ProcessTarget> GetWindowTargets() => throw new InvalidOperationException("Manual sources must never enumerate unrelated windows.");
    }
}
