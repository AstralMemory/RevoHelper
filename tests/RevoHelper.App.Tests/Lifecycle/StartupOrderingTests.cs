namespace RevoHelper.App.Tests.Lifecycle;

public sealed class StartupOrderingTests
{
    [Fact]
    public void App_RoutesPowerTransitionsThroughTheSessionChargeController()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs")));
        // The limit itself is the firmware hold; the old controller only restores sessions left by earlier versions.
        Assert.Contains("holdCharge = new HoldChargeController(experimentalCharge);", source);
        Assert.Contains("sessionCharge = new SessionChargeController(holdCharge,", source);
        Assert.Contains("chargeController: sessionCharge", source);
        var start = source.IndexOf("private void SystemEvents_PowerModeChanged", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task InitializePerformancePolicyWhenReadyAsync", start, StringComparison.Ordinal);
        var power = source[start..end];
        Assert.Contains("UpdateChargePowerAvailabilityAsync(e.Mode != PowerModes.Suspend", power);
        Assert.Contains("sessionCharge.SetPowerAvailableAsync(available, applicationLifetime.Token)", power);
        Assert.DoesNotContain("experimentalCharge?.RequestStop", power);
        Assert.Contains("sessionCharge?.Dispose();", source);
    }

    [Fact]
    public void App_PublishesBasicDiscoveryBeforeStartingOptionalDirectCpuProbe()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs")));
        var start = source.IndexOf("private void StartDeferredHardwareDiscovery", StringComparison.Ordinal);
        var end = source.IndexOf("protected override void OnExit", start, StringComparison.Ordinal);
        var discovery = source[start..end];

        Assert.True(discovery.IndexOf("viewModel.UpdateDashboard", StringComparison.Ordinal) <
            discovery.IndexOf("StartDirectCpuBackendProbe", StringComparison.Ordinal),
            "Basic OEM discovery must be published before optional direct-backend work starts.");
        Assert.Contains("viewModel.CapabilityRecheckRequested +=", source, StringComparison.Ordinal);
        Assert.Contains("case OemControlSessionUpdate:\n", source.Replace("\r\n", "\n"), StringComparison.Ordinal);
        var reconnect = source.IndexOf("case OemControlSessionUpdate:", StringComparison.Ordinal);
        Assert.Contains("StartDeferredHardwareDiscovery(viewModel)", source[reconnect..source.IndexOf("break;", reconnect, StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void App_ShowsMainWindowBeforeStartingHardwareDiscovery()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var showIndex = source.IndexOf("window.Show();", StringComparison.Ordinal);
        var discoveryIndex = source.IndexOf("StartDeferredHardwareDiscovery(viewModel);", StringComparison.Ordinal);

        Assert.True(showIndex >= 0, "Main window must be shown during startup.");
        Assert.True(discoveryIndex > showIndex,
            "Slow WMI and OEM profile discovery must begin only after the first window is visible.");
    }

    [Fact]
    public void App_DetectsConflictServicesAfterShowingTheMainWindow()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var showIndex = source.IndexOf("window.Show();", StringComparison.Ordinal);
        var detectionIndex = source.IndexOf("StartConflictServiceDetection(viewModel);", StringComparison.Ordinal);

        Assert.True(detectionIndex > showIndex,
            "Service detection uses WMI and must not delay the first window render.");
        Assert.Contains("viewModel.RefreshConflictServicesAsync", source, StringComparison.Ordinal);
        Assert.Contains("new WindowsConflictServiceManager()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void App_ControlConflictNotice_CannotCancelStartup()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var start = source.IndexOf("var controlConflictDetector", StringComparison.Ordinal);
        var end = source.IndexOf("var gcuStatusSource", start, StringComparison.Ordinal);
        var conflictNotice = source[start..end];

        Assert.Contains("MessageBoxButton.OK", conflictNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("MessageBoxButton.YesNo", conflictNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("Shutdown();", conflictNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void App_ControlConflictNotice_ExplainsCoexistenceWithoutRequestingOemShutdown()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var start = source.IndexOf("var controlConflictDetector", StringComparison.Ordinal);
        var end = source.IndexOf("var gcuStatusSource", start, StringComparison.Ordinal);
        var conflictNotice = source[start..end];

        Assert.Contains("RevoHelper可以与官方控制台共存，不会停用或禁用它们", conflictNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("主动让出", conflictNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("请关闭官方前台", conflictNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void App_ForwardsTypedLightingEventsToTheViewModel()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);

        Assert.Contains("case OemLightingZoneUpdate lighting:", source, StringComparison.Ordinal);
        Assert.Contains("viewModel.ApplyLightingZoneState(lighting.Zone, lighting.State);", source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void App_WindowsStartupLaunch_LeavesTheWindowDeferredAndBackgroundWorkRunning()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);

        Assert.Contains("StartupCommand.IsStartupLaunch(e.Args)", source, StringComparison.Ordinal);
        var factory = source.IndexOf("new Lazy<MainWindow>", StringComparison.Ordinal);
        var create = source.IndexOf("new MainWindow(viewModel)", StringComparison.Ordinal);
        var manual = source.IndexOf("if (!launchedFromWindowsStartup || manualChargeLimit is not null)", StringComparison.Ordinal);
        var show = source.IndexOf("window.Show();", StringComparison.Ordinal);
        Assert.True(factory >= 0 && factory < create && create < manual && manual < show);
        Assert.DoesNotContain("window.Hide();", source, StringComparison.Ordinal);
        Assert.Contains("if (launchedFromWindowsStartup) ShutdownMode = ShutdownMode.OnExplicitShutdown;", source);
        Assert.Contains("DisplayWakeListener.Start(", source);
        Assert.Contains("SettingsRequested += () => ShowPerformanceMonitorSettings(home.Value)", source);
        var afterShow = source[show..];
        Assert.Contains("systemTrayController = new(home, viewModel);", afterShow);
        Assert.Contains("StartTelemetry(viewModel, displayUpdates);", afterShow);
        Assert.Contains("StartOemStatus(viewModel);", afterShow);
        Assert.Contains("ResumeChargeLimitAsync(viewModel,", afterShow);

        var tray = File.ReadAllText(Path.Combine(Path.GetDirectoryName(sourcePath)!, "SystemTrayController.cs"));
        var open = tray.IndexOf("private void ShowWindow()", StringComparison.Ordinal);
        var close = tray.IndexOf("private void CloseApplication()", StringComparison.Ordinal);
        Assert.DoesNotContain("home.Value", tray[..open]);
        Assert.Contains("home.Value", tray[open..close]);
        var exit = tray[close..];
        Assert.True(exit.IndexOf("if (home.IsValueCreated)", StringComparison.Ordinal) >= 0);
        Assert.True(exit.IndexOf("home.Value", StringComparison.Ordinal) > exit.IndexOf("if (home.IsValueCreated)", StringComparison.Ordinal));
        Assert.Contains("Application.Current.Shutdown();", exit);
    }

    [Fact]
    public void ExperimentalAppReadsStartupWithoutMigratingStablePortableEntry()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var syncIndex = source.IndexOf("StartupRegistrationSynchronizer.Synchronize(startupRegistration)", StringComparison.Ordinal);
        var viewModelIndex = source.IndexOf("var viewModel = new MainWindowViewModel", StringComparison.Ordinal);

        Assert.True(syncIndex >= 0 && syncIndex < viewModelIndex,
            "An updated version must take over an enabled startup entry before the settings page reads it.");
    }

    [Fact]
    public void App_AutoConnectsRememberedLiquidCoolingAfterStartingOemStatusAndOnResume()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var statusIndex = source.IndexOf("StartOemStatus(viewModel);", StringComparison.Ordinal);
        var autoConnectIndex = source.IndexOf("viewModel.TryAutoConnectLiquidCoolingAsync", statusIndex,
            StringComparison.Ordinal);

        Assert.True(statusIndex >= 0 && autoConnectIndex > statusIndex,
            "Automatic water-cooling connection must wait until the shared GCU observer is running.");
        Assert.Contains("mainViewModel.TryAutoConnectLiquidCoolingAsync", source, StringComparison.Ordinal);
    }

    [Fact]
    public void App_AppliesAutomaticRefreshRateForTheCurrentPowerSourceAtStartup()
    {
        var sourcePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "App.xaml.cs"));
        var source = File.ReadAllText(sourcePath);
        var showIndex = source.IndexOf("window.Show();", StringComparison.Ordinal);
        var startupRefreshIndex = source.IndexOf(
            "ApplyAutomaticRefreshRateForCurrentPowerSourceAsync(viewModel)",
            StringComparison.Ordinal);

        Assert.True(startupRefreshIndex > showIndex,
            "The saved automatic refresh-rate policy must be reconciled after the window is initialized, " +
            "rather than waiting for a later AC/DC notification.");
    }

}
