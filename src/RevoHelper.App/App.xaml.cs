using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using RevoHelper.App.Diagnostics;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.App.Lifecycle;
using RevoHelper.App.SystemControl;
using RevoHelper.App.Monitoring;
using RevoHelper.App.ProcessCores;
using RevoHelper.App.Charging;
using RevoHelper.App.Updates;
using RevoHelper.Core.Control;
using RevoHelper.Core.Control.DynamicPower;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Discovery;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.Discovery;
using RevoHelper.Hardware.Windows.Telemetry;
using RevoHelper.Hardware.Windows.OemStatus;
using RevoHelper.Hardware.Windows.OemProfiles;
using RevoHelper.Hardware.Windows.OemControl;
using RevoHelper.Hardware.Windows.PowerPolicy;
using RevoHelper.Hardware.Windows.CpuPower;
using RevoHelper.Hardware.Windows.Display;
using RevoHelper.Hardware.Windows.GpuPower;
using Microsoft.Win32;

namespace RevoHelper.App;

public partial class App : Application
{
    private IHardwareTelemetrySource? telemetrySource;
    private CancellationTokenSource? telemetryCancellation;
    private Task? telemetryTask;
    private IOemStatusSource? oemStatusSource;
    // The key fields each status topic last reported, as logged; touched on the UI thread only.
    private readonly Dictionary<string, string> loggedKeyFields = [];
    private CancellationTokenSource? oemStatusCancellation;
    private Task? oemStatusTask;
    private SystemTrayController? systemTrayController;
    private DisplayWakeListener? displayWake;
    // A monitor overlay can be WPF's first window on a tray launch.
    private MainWindow? HomeWindow => MainWindow as MainWindow;
    internal string? SelectedTheme => mainViewModel?.SelectedUiThemeCode;
    private MainWindowViewModel? mainViewModel;
    private ApplicationInstanceGuard? instanceGuard;
    private MachineIdentity? capabilityIdentity;
    private OemControlInventory? capabilityInventory;
    private IReadOnlyList<CpuBackendCapability> capabilityCpuBackends = [];
    private OemRuntimeEvidence capabilityOemEvidence = OemRuntimeEvidence.None;
    private IGpuOutputModeController? capabilityGpuOutputController;
    private Task? capabilityProbeTask;
    private RetryableDiscoveryCoordinator? hardwareDiscovery;
    private DeferredCpuBackendProbe? directBackendProbe;
    private CpuBackendCapability? directCpuCapability;
    private MachineIdentity? lastDiscoveredIdentity;
    private bool powerProfilesDiscovered;
    private readonly CancellationTokenSource applicationLifetime = new();
    private bool isExiting;
    private SwitchableCpuPolicyController? directCpuPolicyController;
    private PlatformAwareCpuPolicyController? platformAwareCpuPolicyController;
    private ExperimentalControlsViewModel? experiments;
    private ExperimentalChargeClient? experimentalCharge;
    private SessionChargeController? sessionCharge;
    private HoldChargeController? holdCharge;
    private volatile bool chargeResumeWaitingForPower;
    private System.Windows.Threading.DispatcherTimer? executableMoveCheck;
    private WindowsProcessorFrequencyLimitController? processorFrequencyLimitController;
    // The view model's only way to write the manual frequency limit.
    private FrequencyWriteGate? frequencyWriteGate;
    private WindowsProcessorBoostController? processorBoostController;
    private AmdCurveSessionStore? amdCurveSession;
    private PerformanceMonitorController? performanceMonitor;
    private ProcessCoreController? processCores;
    private bool previewOnly;
    // Set in the charge-limit worker process only: the limit runs on a thread of its own.
    private HoldChargeWorkerThread? holdWorkerThread;
    // A new process of the official service opens its tray again; a reconnect of the channel alone does not.
    private readonly OfficialServiceInstance officialService = new();
    private System.Windows.Forms.PowerLineStatus lastPowerLineStatus;
    private readonly WindowsDisplayController displayController = new();

    // Most button handlers are "async void": without this, one unexpected exception in any of
    // them closes the whole program with no trace. Record it and keep the window alive. A burst
    // of failures is not survivable, so after several in a short time the crash is let through.
    private void InstallCrashGuards()
    {
        var recent = new Queue<DateTime>();
        DispatcherUnhandledException += (_, args) =>
        {
            RuntimeDiagnosticLog.Write("unhandled-ui", Describe(args.Exception));
            var now = DateTime.UtcNow;
            recent.Enqueue(now);
            while (recent.Count > 0 && now - recent.Peek() > TimeSpan.FromSeconds(30)) recent.Dequeue();
            args.Handled = recent.Count <= 5;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            RuntimeDiagnosticLog.Write("unobserved-task", Describe(args.Exception));
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            RuntimeDiagnosticLog.Write("unhandled", args.ExceptionObject is Exception exception ? Describe(exception) : "unknown");

        static string Describe(Exception exception)
        {
            var inner = exception is AggregateException { InnerException: { } first } ? first : exception;
            var where = inner.StackTrace?.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            return $"{inner.GetType().Name}: {inner.Message} {where}";
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (HoldChargeHost.IsHelper(e.Args))
        {
            previewOnly = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // The limit runs on a thread of its own: this one keeps answering Windows (OnSessionEnding).
            holdWorkerThread = HoldChargeHost.StartThread(e.Args, code => Dispatcher.BeginInvoke(() => Shutdown(code)));
            // The worker's own share of Task Manager's figure (memory-charge-worker.log), off both of those threads;
            // the owner is the main process whose memory-main.log lines go with these.
            var owner = e.Args.Length > 2 && int.TryParse(e.Args[2], out var ownerId) ? $"owner={ownerId}" : "";
            _ = Task.Run(() => MemoryDiagnostics.LogAsync("charge-worker", () => owner, CancellationToken.None));
            return;
        }
        if (ExperimentalChargeHelperHost.IsHelper(e.Args))
        {
            previewOnly = true; // No settings, single-instance UI or vendor initialization.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(ExperimentalChargeHelperHost.Run(e.Args));
            return;
        }
        if (e.Args is ["--snapshot-preview", var outputDirectory])
        {
            previewOnly = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SnapshotPreview.Render(outputDirectory);
            Shutdown();
            return;
        }
        InstallCrashGuards();
        var manualChargeLimit = ManualExperimentalChargeLaunch.ReadLimit(e.Args);
        var launchedFromWindowsStartup = StartupCommand.IsStartupLaunch(e.Args);
        var settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RevoHelper", "settings.json");
        var settingsStore = new JsonApplicationSettingsStore(settingsPath);
        var settings = settingsStore.Load();
        var english = LocalizedUiCopy.NormalizeLanguageCode(settings.UiLanguageCode) == "en-US";

        instanceGuard = new ApplicationInstanceGuard();
        if (!instanceGuard.TryAcquire())
        {
            MessageBox.Show(
                english ? "RevoHelper is already running. Exit the old instance from the system tray before starting this version.\n\nRevoHelper will not stop GCU, XTU, or other vendor services." : "检测到另一个 RevoHelper 正在运行。请先从系统托盘退出旧实例，再启动新版测试程序。\n\nRevoHelper 不会结束 GCU、XTU 或其他厂商服务。",
                english ? "RevoHelper is already running" : "RevoHelper 已在运行",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var officialFrontendExit = new OfficialFrontendExit(new WindowsOfficialFrontendProcesses(),
            log: message => RuntimeDiagnosticLog.Write("official-exit", message));
        // With the option on, the official window and tray close before the conflict check, so the
        // user is not warned about a console RevoHelper is about to exit.
        OfficialFrontendStartupWatch? startupFrontendWatch = null;
        if (settings.ExitOfficialConsole)
        {
            if (launchedFromWindowsStartup) startupFrontendWatch = officialFrontendExit.StartStartupWatch();
            else officialFrontendExit.CloseNow();
        }
        // What later looks are compared with: the official service's process as RevoHelper starts.
        officialService.LookAgain();
        var controlConflictDetector = new ControlConflictDetector();
        var controlConflicts = controlConflictDetector.Detect();
        if (controlConflicts.Count > 0 && !launchedFromWindowsStartup && manualChargeLimit is null)
        {
            var conflictList = string.Join("\n", controlConflicts.Select(conflict => $"• {conflict.DisplayName}"));
            MessageBox.Show(
                english ? $"These apps may also change performance, power, fan, or lighting settings:\n\n{conflictList}\n\nRevoHelper can coexist with the official control center. It will not stop or disable it."
                    : $"检测到以下也可能写入性能、功耗、风扇或灯光设置的控制程序：\n\n{conflictList}\n\n" +
                    "RevoHelper可以与官方控制台共存，不会停用或禁用它们",
                english ? "Other control apps" : "OEM 前台会话提醒",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        var dashboard = HomeDashboardFactory.Create(
            new MachineIdentity(
                "MECHREVO",
                "正在识别设备",
                string.Empty,
                "正在识别处理器",
                string.Empty),
            []);
        // The file is found again for every operation: it may be moved while RevoHelper runs.
        var startupRegistration = new WindowsStartupRegistration(RunningExecutable.Locate);

        try
        {
            settings = settings with
            {
                StartWithWindows = StartupRegistrationSynchronizer.Synchronize(startupRegistration)
            };
            RuntimeDiagnosticLog.Write("startup-registration", $"synchronized enabled={settings.StartWithWindows}");
        }
        catch (Exception exception)
        {
            // Keep the saved UI state if Windows startup registration cannot be queried or migrated.
            RuntimeDiagnosticLog.Write("startup-registration", $"{exception.GetType().Name}: {exception.Message}");
        }

        RuntimeDiagnosticLog.Write("startup", $"version={typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
        // Task Manager's figure, split up on the machine itself (memory-main.log beside runtime.log).
        _ = MemoryDiagnostics.LogAsync("main", () => HomeWindow switch
        {
            null => "window=none",
            { IsVisible: false } => "window=hidden",
            { WindowState: WindowState.Minimized } => "window=minimized",
            _ => "window=shown"
        }, applicationLifetime.Token);
        var gcuStatusSource = new GcuMqttStatusSource();
        oemStatusSource = gcuStatusSource;
        var gpuOutputController = new GcuGpuOutputModeController(
            gcuStatusSource,
            new WindowsGpuOutputModeCapabilitySource(),
            Win32DisplayModeApi.ReadInternalPanelOnDiscreteGpu);
        var platformModeController = new GcuPlatformModeController(gcuStatusSource, RuntimeDiagnosticLog.Write);
        directCpuPolicyController = new SwitchableCpuPolicyController();
        platformAwareCpuPolicyController = new PlatformAwareCpuPolicyController(
            platformModeController,
            new GcuCpuPowerLimitController(gcuStatusSource),
            directCpuPolicyController);
        var settingsDirectory = Path.GetDirectoryName(settingsPath)!;
        processorBoostController = new WindowsProcessorBoostController(
            new PowrProfPowerProfileApi(),
            new JsonProcessorBoostCompatibilityLeaseStore(Path.Combine(settingsDirectory, "boost-compatibility-lease.json")));
        var dynamicPowerController = new DynamicPowerController(
            new WindowsDynamicFrequencyBackend(new PowrProfPowerProfileApi()),
            new JsonDynamicPowerLeaseStore(Path.Combine(settingsDirectory, "dynamic-power-lease.json")));
        processorFrequencyLimitController = new WindowsProcessorFrequencyLimitController(
            new PowrProfPowerProfileApi(),
            new JsonProcessorFrequencyLimitLeaseStore(
                Path.Combine(settingsDirectory, "manual-frequency-lease.json")));

        // Recover both frequency writers before any profile initialization can read or
        // reapply stale state. The durable journals remain intact if recovery times out.
        // Each layer has its own time budget: a slow Boost restore must not cancel the dynamic
        // check before it has even read its record. The wait below is bounded, but the work can
        // outlive it, so the view model's frequency reads and writes go through a gate that
        // waits for this task, and dynamicStartupCheck says whether the dynamic record was read.
        var dynamicStartupCheck = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startupFrequencyRecovery = Task.Run(async () =>
        {
            try
            {
                await RecoverWithinAsync("boost", token => processorBoostController.RecoverAsync(token).AsTask())
                    .ConfigureAwait(false);
                var dynamicChecked = await RecoverWithinAsync("dynamic", dynamicPowerController.RecoverAsync)
                    .ConfigureAwait(false) && !dynamicPowerController.Status.HasRecoveryPending;
                dynamicStartupCheck.TrySetResult(dynamicChecked);
                if (!dynamicChecked)
                {
                    // An unread or unrestored dynamic cap would become the manual layer's original.
                    return;
                }

                using var manualTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var recovered = await processorFrequencyLimitController
                    .RecoverAsync(manualTimeout.Token).ConfigureAwait(false);
                if (!recovered.Succeeded) RuntimeDiagnosticLog.Write("frequency-startup-recovery", recovered.Reason);
            }
            finally
            {
                dynamicStartupCheck.TrySetResult(false);
            }
        });
        _ = startupFrequencyRecovery.ContinueWith(task =>
        {
            if (task.Exception is { } exception)
                RuntimeDiagnosticLog.Write("frequency-startup-recovery", exception.GetBaseException().Message);
        }, TaskScheduler.Default);
        try { startupFrequencyRecovery.Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { }
        frequencyWriteGate = new FrequencyWriteGate(processorFrequencyLimitController, startupFrequencyRecovery);
        // Settings only, and done before the view model reads them: Windows is not touched.
        settings = LegacyFrequencyLimitMigration.Run(settingsStore,
            failure => RuntimeDiagnosticLog.Write("frequency-migration", failure));
        try
        {
            settings = settings with
            {
                StartWithWindows = startupRegistration.IsEnabled()
            };
        }
        catch (Exception exception)
        {
            // Keep the saved UI state if task readback is temporarily unavailable.
            RuntimeDiagnosticLog.Write("startup-registration", $"{exception.GetType().Name}: {exception.Message}");
        }

        experimentalCharge = new ExperimentalChargeClient();
        experimentalCharge.InspectPendingRecovery();
        holdCharge = new HoldChargeController(experimentalCharge);
        sessionCharge = new SessionChargeController(holdCharge,
            () => System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
        experiments = new ExperimentalControlsViewModel(
            dynamicPowerController,
            new BootWaterTaskManager(new WindowsBootWaterTaskPlatform(), WindowsBootWaterTaskPlatform.InstalledPath),
            action => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, action); },
            chargeController: sessionCharge,
            dynamicStartupCheck: dynamicStartupCheck.Task);
        // Core types as Windows reports them; null keeps one frequency cap for every core.
        var processorCoreClasses = WindowsProcessorCoreClassReader.TryRead();
        RuntimeDiagnosticLog.Write("cpu-core-classes", processorCoreClasses is null
            ? "unavailable"
            : $"P class {processorCoreClasses.PerformanceClass}: {processorCoreClasses.PerformanceCores} cores; " +
              $"lower classes: {processorCoreClasses.EfficiencyCores} cores");
        // AMD Curve Optimizer Beta: main process only. The controller is created on the first click on a listed
        // model; nothing reads or writes the processor before that.
        var amdCurveSessionId = Guid.NewGuid();
        amdCurveSession = new AmdCurveSessionStore(Path.Combine(settingsDirectory, AmdCurveSessionStore.FileName), amdCurveSessionId);
        var amdCurveJournal = amdCurveSession;
        var viewModel = new MainWindowViewModel(
            dashboard,
            settings,
            settingsStore,
            startupRegistration,
            platformAwareCpuPolicyController,
            processorBoostController,
            platformModeController,
            gpuOutputController,
            frequencyWriteGate,
            conflictServiceManager: new WindowsConflictServiceManager(),
            quickControlsController: new GcuQuickControlsController(gcuStatusSource, diagnostic: RuntimeDiagnosticLog.Write),
            displayController: displayController,
            officialConsoleRunningProbe: controlConflictDetector.IsOfficialConsoleRunning,
            customPerformanceController: new GcuCustomPerformanceController(gcuStatusSource,
                readMode: platformModeController.ReadPlatformModeAsync,
                readEnforcedGpuPowerLimit: NvidiaGpuPowerLimitReader.ReadAsync,
                powerBudget: new GpuPowerBudgetController(gcuStatusSource,
                    platformModeController.ReadPlatformModeAsync, NvidiaGpuPowerLimitReader.ReadAsync,
                    new JsonGpuPowerBudgetStore(Path.Combine(settingsDirectory, "gpu-power-budgets.json")))),
            lightingProfileStore: new JsonLightingProfileStore(JsonLightingProfileStore.DefaultPath),
            fanController: new GcuFanController(gcuStatusSource, readMode: platformModeController.ReadPlatformModeAsync),
            experiments: experiments,
            fanBoostController: new GcuFanBoostController(gcuStatusSource),
            shutdownScheduler: new WindowsShutdownScheduler(),
            diagnostic: RuntimeDiagnosticLog.Write,
            latestReleaseSource: new GitHubLatestReleaseSource(),
            diagnosticReport: new WindowsDiagnosticReportSource(
                platformModeController.ReadPlatformModeAsync,
                new GpuPowerDiagnosticCollector(
                    typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
                    platformModeController.ReadPlatformModeAsync,
                    gcuStatusSource.ReadCustomPerformanceStatusAsync),
                RuntimeDiagnosticLog.DirectoryPath,
                ChargeSessionFiles.Root),
            processorCoreClasses: processorCoreClasses,
            officialFrontendExit: officialFrontendExit,
            amdTestPowerStatus: WindowsGpuDiagnosticSystemReader.ReadPowerStatus,
            amdCurveFactory: identity => new AmdCurveController(
                identity,
                new SignedAmdCurveModules(),
                new WindowsPciBusLock(),
                WindowsProcessorTopologyReader.Read,
                amdCurveJournal,
                amdCurveSessionId),
            amdCurveSession: amdCurveSession);
        mainViewModel = viewModel;
        // The overlay can open and close before the first tray click. Its lifetime must not
        // decide whether the controllers, the charge session and the tray stay alive.
        if (launchedFromWindowsStartup) ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var displayUpdates = new LatestValueDispatcher<RevoHelper.Core.Telemetry.HardwareTelemetrySnapshot>(
            action => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action),
            viewModel.ApplyTelemetry);
        displayUpdates.SetPresentationEnabled(false);
        var home = new Lazy<MainWindow>(() =>
        {
            var window = new MainWindow(viewModel);
            MainWindow = window;
            void UpdateVisibility() => displayUpdates.SetPresentationEnabled(
                window.IsVisible && window.WindowState != WindowState.Minimized);
            window.IsVisibleChanged += (_, _) => UpdateVisibility();
            window.StateChanged += (_, _) => UpdateVisibility();
            return window;
        }, LazyThreadSafetyMode.PublicationOnly);
        // Display wake notifications must work even when the home window has never been created.
        displayWake = DisplayWakeListener.Start(() => Dispatcher.BeginInvoke(() =>
        {
            if (!isExiting) _ = viewModel.OnDesktopReturnAsync("display on");
        }));
        // After sign-in the official service starts its tray later than RevoHelper. A manual start
        // only closes what ran before the conflict check, to keep RevoHelper light.
        if (startupFrontendWatch is not null) viewModel.StartOfficialConsoleWatch(startupFrontendWatch);
        // Started by hand before the official service is up: that service opens its tray once it starts.
        else if (officialService.Missing) viewModel.WatchOfficialTrayAgain("a start before the official service");

        performanceMonitor = new PerformanceMonitorController(Path.Combine(settingsDirectory, "performance-monitor.json"), viewModel.Monitor,
            diagnostic: RuntimeDiagnosticLog.Write);
        performanceMonitor.SettingsRequested += () => ShowPerformanceMonitorSettings(home.Value);
        processCores = new ProcessCoreController(Path.Combine(settingsDirectory, ProcessCoreController.FileName), viewModel.ProcessCores,
            log: RuntimeDiagnosticLog.Write);
        UpdateRendering(viewModel.Monitor);
        viewModel.Monitor.PropertyChanged += MonitorPropertyChanged;
        capabilityIdentity = dashboard.Identity;
        capabilityInventory = UnprobedOemInventory();
        capabilityCpuBackends = new WindowsCpuBackendProbe().Probe(dashboard.Identity.Cpu);
        RefreshRuntimeCapabilities(viewModel);
        if (!launchedFromWindowsStartup || manualChargeLimit is not null)
        {
            var window = home.Value;
            window.Show();
        }
        if (manualChargeLimit is int manualLimit)
            _ = ApplyExplicitChargeLaunchAsync(viewModel, manualLimit);
        viewModel.CapabilityRecheckRequested += () =>
        {
            StartDeferredHardwareDiscovery(viewModel);
            StartRuntimeCapabilityProbe(gcuStatusSource, gpuOutputController, viewModel);
        };
        performanceMonitor.Initialize();
        processCores.Initialize();
        _ = ApplyAutomaticRefreshRateForCurrentPowerSourceAsync(viewModel);
        StartConflictServiceDetection(viewModel);
        StartFollowingMovedExecutable(startupRegistration);
        StartDeferredHardwareDiscovery(viewModel);
        systemTrayController = new(home, viewModel);
        lastPowerLineStatus = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
        SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
        SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;

        StartTelemetry(viewModel, displayUpdates);
        StartOemStatus(viewModel);
        _ = viewModel.TryAutoConnectLiquidCoolingAsync(CancellationToken.None);
        _ = viewModel.MonitorLiquidCoolingAsync(applicationLifetime.Token);
        StartRuntimeCapabilityProbe(gcuStatusSource, gpuOutputController, viewModel);
        _ = InitializePlatformModeWhenReadyAsync(viewModel);
        _ = InitializePerformancePolicyWhenReadyAsync(viewModel);
        _ = SynchronizeScheduleWhenReadyAsync(viewModel);
        _ = viewModel.RunAutomaticUpdateChecksAsync(applicationLifetime.Token);
        viewModel.Experiments.Charge.RememberLimit = limit =>
            Dispatcher.BeginInvoke(() => viewModel.RememberChargeLimit(limit));
        _ = ResumeChargeLimitAsync(viewModel, TimeSpan.FromSeconds(3));
    }

    // The charge limit is a setting the user leaves on. A shutdown or a crash leaves the last
    // session unrestored, so every start first restores it and then, if the user never switched
    // the limit off, enables the same limit again. Nothing here runs without that saved intent.
    private async Task ResumeChargeLimitAsync(MainWindowViewModel viewModel, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, applicationLifetime.Token);
            if (isExiting) return;
            var charge = viewModel.Experiments.Charge;
            var limit = viewModel.RememberedChargeLimit;
            var hadPending = charge.RecoveryPending;
            var online = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                == System.Windows.Forms.PowerLineStatus.Online;
            chargeResumeWaitingForPower = limit is 60 or 80 or 100 && !online;
            // On battery only the restoration runs; the limit itself waits for mains power.
            await charge.ResumeAsync(online ? limit : 0, applicationLifetime.Token);
            if (hadPending || limit != 0)
                RuntimeDiagnosticLog.Write("charge-resume",
                    $"limit={limit} hadPending={hadPending} online={online} enabled={charge.IsEnabled} recoveryPending={charge.RecoveryPending}");
        }
        catch (OperationCanceledException) when (applicationLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            RuntimeDiagnosticLog.Write("charge-resume", $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    // Windows is shutting down or signing out. A limit that is holding stays applied for up to
    // three days, so a plugged-in laptop does not charge to full while it is off. Windows may end
    // every program soon after they have all answered this, so the answer waits until the worker
    // has written the long countdown, for at most four seconds: Windows shows a program that takes
    // five as blocking the shutdown.
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        // The charge-limit worker is asked too, and ended as soon as it has answered: its answer
        // waits the same way, for the limit to finish.
        if (holdWorkerThread is { } worker)
        {
            if (e.Cancel) return;
            // Logged on arrival and with the answer: Windows may end this process right after it.
            RuntimeDiagnosticLog.Write("charge-hold-worker", $"asked about {e.ReasonSessionEnding}");
            var waited = System.Diagnostics.Stopwatch.StartNew();
            var answer = worker.AnswerSessionEnd(TimeSpan.FromSeconds(4));
            RuntimeDiagnosticLog.Write("charge-hold-worker", (answer.Told switch
            {
                true => "hold asked",
                false => "hold not asked: a stop came first",
                null => "hold signal failed",
            }) + (answer.Finished ? ", limit finished" : ", limit still running") + $" after {waited.ElapsedMilliseconds} ms");
            return;
        }
        if (previewOnly || e.Cancel || holdCharge is null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Null when no limit runs or a stop was asked for. When Windows asked the worker first,
        // that is reported as held earlier: no line from here is no failure either.
        if (holdCharge.HoldForShutdown(TimeSpan.FromSeconds(4)) is not { } result) return;
        var reason = e.ReasonSessionEnding;
        var elapsed = clock.ElapsedMilliseconds;
        RuntimeDiagnosticLog.Write("charge-hold", result switch
        {
            ShutdownHoldResult.Held => $"held for {reason} after {elapsed} ms",
            ShutdownHoldResult.HeldEarlier => $"already held for {reason}: the worker was asked first",
            ShutdownHoldResult.BelowLimit => $"not held for {reason}: below the limit ({elapsed} ms)",
            _ => $"hold not confirmed for {reason}: {result} after {elapsed} ms",
        });
        // If the shutdown is cancelled and the app keeps running, take the limit back in hand.
        if (mainViewModel is { } viewModel)
            _ = ResumeChargeLimitAsync(viewModel, TimeSpan.FromSeconds(90));
    }

    private void StartConflictServiceDetection(MainWindowViewModel viewModel)
    {
        _ = viewModel.RefreshConflictServicesAsync(CancellationToken.None);
    }

    // The running program file can be moved, for example from the download folder to the
    // desktop. The logon task would still name the old place and nothing would start at the next
    // logon. A task that names a place this copy has been at, now empty, follows it; anything
    // else is left alone. Best effort: half a minute after start, then every five minutes. Only a
    // move costs more than finding the file: then the task is read once.
    private void StartFollowingMovedExecutable(WindowsStartupRegistration registration)
    {
        var follower = new ExecutableMoveFollower(Environment.ProcessPath, RunningExecutable.TryLocate,
            (places, now) => registration.FollowMove(places, now));
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) =>
        {
            timer.Interval = TimeSpan.FromMinutes(5);
            if (!isExiting && follower.Check() is { } line)
                RuntimeDiagnosticLog.Write("startup-registration", line);
        };
        executableMoveCheck = timer;
        timer.Start();
    }

    // One start-up recovery layer with its own three-second budget. False if it failed or ran
    // out of time; the layer's own record stays for a later attempt.
    private static async Task<bool> RecoverWithinAsync(string layer, Func<CancellationToken, Task> recover)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await recover(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            RuntimeDiagnosticLog.Write("frequency-startup-recovery", $"{layer}: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }

    private static Task ApplyAutomaticRefreshRateForCurrentPowerSourceAsync(
        MainWindowViewModel viewModel)
    {
        var status = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
        if (status == System.Windows.Forms.PowerLineStatus.Unknown) return Task.CompletedTask;
        return viewModel.ApplyAutomaticRefreshRateForPowerSourceAsync(
            status == System.Windows.Forms.PowerLineStatus.Online, CancellationToken.None);
    }

    private void StartDeferredHardwareDiscovery(MainWindowViewModel viewModel)
    {
        if (isExiting) return;
        hardwareDiscovery ??= new RetryableDiscoveryCoordinator(
            token => DiscoverHardwareAsync(viewModel, token),
            busy => DispatchDiscoveryUpdateAsync(() => viewModel.SetCapabilityDetectionBusy(busy)),
            exception => RuntimeDiagnosticLog.Write("hardware-discovery", $"{exception.GetType().Name}: {exception.Message}"));
        _ = hardwareDiscovery.RequestAsync();
    }

    private async Task<bool> DiscoverHardwareAsync(MainWindowViewModel viewModel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IWmiQuery query = new RetryingWmiQuery(
            new SystemManagementWmiQuery(),
            maxAttempts: 3,
            delay: TimeSpan.FromMilliseconds(200));
        var identity = ReadIdentity(query);
        var displayAdapters = ReadDisplayAdapters(query);
        cancellationToken.ThrowIfCancellationRequested();
        OemControlInventory inventory;
        try
        {
            inventory = new OemControlInventoryReader(new WindowsOemEnvironmentProbe(query)).Read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            inventory = new([], false, $"OEM control-chain probe failed: {exception.GetType().Name}");
        }
        IReadOnlyList<CpuPowerLimitProfile> powerProfiles = [];
        var profileEvidence = OemRuntimeEvidence.None;
        var profileDirectory = OemCpuPowerLimitProfileReader.ResolveProfileDirectory(inventory);
        try
        {
            powerProfiles = new OemCpuPowerLimitProfileReader(profileDirectory).Read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RuntimeDiagnosticLog.Write("power-profile-discovery", exception.GetType().Name);
        }
        try
        {
            // Basic mode discovery does not depend on CPU PL fields being available.
            profileEvidence = new OemPlatformModeProfileReader(profileDirectory).ReadEvidence();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RuntimeDiagnosticLog.Write("mode-profile-discovery", exception.GetType().Name);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await DispatchDiscoveryUpdateAsync(() =>
        {
            // Only prior real observations participate; the initial dashboard placeholder
            // must never turn an unknown manufacturer into a confirmed MECHREVO identity.
            identity = DiscoveryIdentityMerger.Merge(lastDiscoveredIdentity, identity);
            lastDiscoveredIdentity = identity;
            var dashboard = HomeDashboardFactory.CreateFromAdapters(identity, displayAdapters);
            var cpuBackends = new WindowsCpuBackendProbe().Probe(identity.Cpu);
            viewModel.UpdateDashboard(dashboard);
            var firstProfilesRead = !powerProfilesDiscovered && powerProfiles.Count > 0;
            viewModel.ApplyCpuPowerLimitProfiles(powerProfiles, preserveDrafts: powerProfilesDiscovered);
            if (powerProfiles.Count > 0) powerProfilesDiscovered = true;
            capabilityIdentity = identity;
            capabilityInventory = inventory;
            capabilityCpuBackends = MergeDirectCpuCapability(cpuBackends, directCpuCapability);
            capabilityOemEvidence = MergeEvidence(capabilityOemEvidence,
                MergeEvidence(profileEvidence, OemCpuPowerLimitProfileCapabilityMapper.Map(powerProfiles)));
            RefreshRuntimeCapabilities(viewModel);
            if (firstProfilesRead) _ = InitializePerformancePolicyWhenReadyAsync(viewModel);
            // This separate one-shot worker can neither hold up OEM controls nor repeat
            // privileged write verification on reconnect or a manual read-only recheck.
            StartDirectCpuBackendProbe(identity.Cpu, viewModel);
        }).ConfigureAwait(false);

        var knownIdentity = !string.IsNullOrWhiteSpace(identity.Manufacturer) &&
            !identity.Manufacturer.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase);
        return knownIdentity && identity.Cpu.Vendor is not CpuVendor.Unknown &&
            (!identity.Manufacturer.Trim().Equals("MECHREVO", StringComparison.OrdinalIgnoreCase) ||
             inventory.HasCompletePlatformModeChain);
    }

    private Task DispatchDiscoveryUpdateAsync(Action update)
    {
        if (isExiting || Dispatcher.HasShutdownStarted) return Task.CompletedTask;
        return Dispatcher.InvokeAsync(() =>
        {
            if (!isExiting && !Dispatcher.HasShutdownStarted) update();
        }, System.Windows.Threading.DispatcherPriority.Background, applicationLifetime.Token).Task;
    }

    private void StartDirectCpuBackendProbe(CpuIdentity cpu, MainWindowViewModel viewModel)
    {
        if (isExiting) return;
        directBackendProbe ??= new DeferredCpuBackendProbe(
            (identity, token) => new DirectCpuPolicyBackendProbe().ProbeAsync(identity, AppContext.BaseDirectory, token),
            action => Dispatcher.InvokeAsync(action, System.Windows.Threading.DispatcherPriority.Background,
                applicationLifetime.Token).Task,
            result =>
            {
                if (result.Controller is not null) directCpuPolicyController!.SetController(result.Controller);
                // Ownership has transferred. A presentation error must not dispose the
                // installed controller while leaving the proxy pointing at it.
                try
                {
                    directCpuCapability = result.Capability;
                    capabilityCpuBackends = MergeDirectCpuCapability(capabilityCpuBackends, result.Capability);
                    RefreshRuntimeCapabilities(viewModel);
                    _ = InitializePerformancePolicyWhenReadyAsync(viewModel);
                }
                catch (Exception exception)
                {
                    RuntimeDiagnosticLog.Write("cpu-backend-presentation", $"{exception.GetType().Name}: {exception.Message}");
                }
            },
            exception => RuntimeDiagnosticLog.Write("cpu-backend-discovery", $"{exception.GetType().Name}: {exception.Message}"));
        _ = directBackendProbe.StartAsync(cpu);
    }

    // Set the process preference before the first window. Changing only the window's rendering
    // target leaves WPF's shared graphics resources allocated. Let the overlay use acceleration
    // when enabled, including when launched directly into the tray.
    private static void UpdateRendering(PerformanceMonitorPanelViewModel monitor)
    {
        var mode = monitor.IsEnabled ? RenderMode.Default : RenderMode.SoftwareOnly;
        if (RenderOptions.ProcessRenderMode != mode) RenderOptions.ProcessRenderMode = mode;
    }

    private static void MonitorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PerformanceMonitorPanelViewModel monitor && e.PropertyName == nameof(monitor.IsEnabled))
            UpdateRendering(monitor);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (previewOnly) { base.OnExit(e); return; }
        isExiting = true;
        executableMoveCheck?.Stop();
        sessionCharge?.RequestStop("程序退出，独立监护继续恢复原值。");
        applicationLifetime.Cancel();
        hardwareDiscovery?.Dispose();
        directBackendProbe?.Dispose();
        if (mainViewModel is not null) mainViewModel.Monitor.PropertyChanged -= MonitorPropertyChanged;
        performanceMonitor?.CloseWindows();
        processCores?.Stop();
        mainViewModel?.BeginShutdown();
        // A tray exit has already waited, for as long as it took, for the performance change
        // under way (see SystemTrayController). Other exits (Windows shutting down or signing
        // out) cannot wait here: the change's holder needs this UI thread to finish. If one is
        // still running, the restores below would race it and are skipped. Frequency and Boost
        // keep their records for the next start. What a direct PL write replaced is kept only in
        // memory and is lost, so that override stays until a restart: an OEM mode change does
        // not reprogram the register on every device.
        var performanceQuiet = mainViewModel?.TryClaimForExitRecovery() ?? true;
        // Only a flag: the curve itself is left as it is (a restart returns it to the BIOS).
        amdCurveSession?.MarkCleanExit();
        frequencyWriteGate?.BeginShutdown();
        if (!performanceQuiet)
            RuntimeDiagnosticLog.Write("exit-recovery",
                "A performance change was still running at exit: frequency and Boost restores skipped with their records kept for the next start; the direct PL override was not undone.");
        displayWake?.Dispose();
        systemTrayController?.Dispose();
        SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
        SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
        using (var displayTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            BoundedShutdown.Run(() => displayController.StopAndRestoreAsync(displayTimeout.Token).AsTask(),
                TimeSpan.FromSeconds(3));
        // Do not let the manual layer mistake an unrestored dynamic cap for an
        // external change and discard the original session baseline.
        if (performanceQuiet)
        {
            using var frequencyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var recovered = false;
            var completed = BoundedShutdown.Run(async () => recovered = await LayeredFrequencyRecovery.RunAsync(
                token => experiments?.ShutdownAsync(token) ?? Task.FromResult(true),
                async token => processorFrequencyLimitController is null ||
                    (await processorFrequencyLimitController.RecoverAsync(token).ConfigureAwait(false)).Succeeded,
                frequencyTimeout.Token).ConfigureAwait(false), TimeSpan.FromSeconds(6));
            if (!completed) frequencyTimeout.Cancel();
            if (!completed || !recovered)
                RuntimeDiagnosticLog.Write("frequency-recovery", "Exit recovery incomplete; dependent recovery journals retained for next launch.");
        }
        experiments?.Dispose();
        sessionCharge?.Dispose();
        holdCharge?.Dispose();
        experimentalCharge?.Dispose();
        if (performanceQuiet && platformAwareCpuPolicyController is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            ControlResult? plRestore = null;
            var plCompleted = BoundedShutdown.Run(async () => plRestore = await platformAwareCpuPolicyController
                .RestoreDirectOverrideAsync(timeout.Token).ConfigureAwait(false), TimeSpan.FromSeconds(3));
            if (!plCompleted || plRestore is { Succeeded: false })
                RuntimeDiagnosticLog.Write("pl-exit-restore", plRestore?.Reason ?? "Exit PL restore did not finish in time.");
        }
        if (performanceQuiet && processorBoostController is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            BoundedShutdown.Run(() => processorBoostController.RecoverAsync(timeout.Token).AsTask(), TimeSpan.FromSeconds(3));
        }
        // Programs keep the cores they were given for as long as they run, so they get their own back here.
        if (processCores is not null && !BoundedShutdown.Run(() => processCores.DisposeAsync().AsTask(), TimeSpan.FromSeconds(3)))
            RuntimeDiagnosticLog.Write("cores", "Closed: giving the cores back did not finish in time.");
        if (performanceMonitor is not null)
            BoundedShutdown.Run(() => performanceMonitor.DisposeAsync().AsTask(), TimeSpan.FromSeconds(3));
        // Even a synchronous native read/dispose must not hold the UI shutdown forever.
        // On timeout the process exits; a frequency lease remains available on next launch.
        BoundedShutdown.Run(async () =>
        {
            if (telemetryCancellation is not null) await telemetryCancellation.CancelAsync().ConfigureAwait(false);
            if (oemStatusCancellation is not null) await oemStatusCancellation.CancelAsync().ConfigureAwait(false);
            try { if (telemetryTask is not null) await telemetryTask.ConfigureAwait(false); } catch (Exception) { }
            if (telemetrySource is not null)
                try { await telemetrySource.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
            try { if (oemStatusTask is not null) await oemStatusTask.ConfigureAwait(false); } catch (Exception) { }
            if (oemStatusSource is not null)
                try { await oemStatusSource.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
            telemetryCancellation?.Dispose();
            oemStatusCancellation?.Dispose();
            directCpuPolicyController?.Dispose();
        }, TimeSpan.FromSeconds(1));
        instanceGuard?.Dispose();
        base.OnExit(e);
    }

    private void StartTelemetry(MainWindowViewModel viewModel,
        LatestValueDispatcher<RevoHelper.Core.Telemetry.HardwareTelemetrySnapshot> displayUpdates)
    {
        telemetrySource = new LibreHardwareTelemetrySource(diagnostic: RuntimeDiagnosticLog.Write);
        telemetryCancellation = new CancellationTokenSource();
        var pump = new TelemetryPump(telemetrySource, TimeSpan.FromSeconds(1));
        telemetryTask = pump.RunAsync(
            snapshot =>
            {
                viewModel.ObserveAmdCurveTestTelemetry(snapshot);
                performanceMonitor?.Publish(snapshot);
                displayUpdates.Publish(snapshot);
                _ = experiments?.ObserveAsync(snapshot);
                if (viewModel.IsOfficeDue(snapshot))
                    Dispatcher.BeginInvoke(() => { if (!isExiting) _ = viewModel.SwitchToOfficeWhenIdleAsync(); });
                return ValueTask.CompletedTask;
            },
            exception =>
            {
                Dispatcher.BeginInvoke(() => viewModel.ReportTelemetryUnavailable(exception.Message));
                _ = experiments?.PauseAutomaticallyAsync("遥测不可用，动态节能已暂停。");
                return ValueTask.CompletedTask;
            },
            telemetryCancellation.Token);
    }

    private static async Task ApplyExplicitChargeLaunchAsync(MainWindowViewModel viewModel, int limit)
    {
        // The command-line switch is an explicit, risk-accepting manual launch,
        // not a saved preference. Ordinary double-click/startup never enters here.
        await viewModel.OpenBatteryAsync(CancellationToken.None);
        viewModel.Experiments.Charge.SelectedLimitPercent = limit;
        await viewModel.Experiments.Charge.EnableAsync();
    }

    public void ShowPerformanceMonitorSettings(Window owner)
    {
        if (owner is not MainWindow window) return;
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.ShowPerformanceMonitorSettings();
        window.Activate();
    }

    private void StartOemStatus(MainWindowViewModel viewModel)
    {
        oemStatusSource ??= new GcuMqttStatusSource();
        oemStatusCancellation = new CancellationTokenSource();
        bool hadControlSession = false;
        oemStatusTask = oemStatusSource.RunAsync(
            update =>
            {
                if (update is OemCpuStatusUpdate cpuSample)
                    performanceMonitor?.PublishOemCpuTemperature(cpuSample.Status.TemperatureC);
                if (update is OemConnectionStateUpdate connection)
                    RuntimeDiagnosticLog.Write("gcu-connection", $"{connection.State}: {connection.Message}");
                // A mode chosen in the official console or its tray reaches RevoHelper only through this watch.
                if (update is OemModeCommandHintUpdate hint)
                    RuntimeDiagnosticLog.Write("mode-command-hint", $"action={hint.Action} result={hint.Result}");
                Dispatcher.BeginInvoke(() =>
                {
                    switch (update)
                    {
                        case OemCpuStatusUpdate cpu:
                            viewModel.ApplyOemCpuStatus(cpu.Status,
                                HomeWindow is { IsVisible: true, WindowState: not WindowState.Minimized });
                            break;
                        case OemFanTableUpdate fan:
                            viewModel.ApplyFanTable(fan.Table);
                            capabilityOemEvidence = capabilityOemEvidence with { HasFanCurves = true };
                            RefreshRuntimeCapabilities(viewModel);
                            break;
                        case OemPlatformModeUpdate platform:
                            _ = viewModel.ObservePlatformModeAsync(platform.Selection, CancellationToken.None);
                            break;
                        case OemRuntimeCapabilitiesUpdate capabilities:
                            var merged = MergeEvidence(capabilityOemEvidence, capabilities.Evidence);
                            if (!ReferenceEquals(merged, capabilityOemEvidence))
                            {
                                capabilityOemEvidence = merged;
                                RefreshRuntimeCapabilities(viewModel);
                            }
                            break;
                        case OemLightingZoneUpdate lighting:
                            viewModel.ApplyLightingZoneState(lighting.Zone, lighting.State);
                            break;
                        case OemKeyControlsUpdate keys:
                            // Once per change: what each topic said, so a test shows whether a switch made
                            // elsewhere reached RevoHelper. Field states only, never the packet.
                            if (!loggedKeyFields.TryGetValue(keys.Topic, out var logged) || logged != keys.Fields)
                            {
                                loggedKeyFields[keys.Topic] = keys.Fields;
                                RuntimeDiagnosticLog.Write("key-status", $"{keys.Topic} {keys.Fields}");
                            }
                            viewModel.ApplyKeyControlsUpdate(keys.Toggles, keys.Shortcuts);
                            break;
                        case OemControlSessionUpdate:
                            var serviceChanged = officialService.LookAgain();
                            // Only a new service process renews the tray's close budget: a session that keeps
                            // reconnecting must not keep renewing it.
                            if (hadControlSession)
                                _ = viewModel.OnDesktopReturnAsync("GCU reconnected", renewTrayBudget: serviceChanged);
                            else if (serviceChanged) viewModel.WatchOfficialTrayAgain("official service started");
                            hadControlSession = true;
                            StartDeferredHardwareDiscovery(viewModel);
                            if (oemStatusSource is GcuMqttStatusSource source && capabilityGpuOutputController is { } gpu)
                                StartRuntimeCapabilityProbe(source, gpu, viewModel);
                            _ = viewModel.SynchronizeControlSessionAsync(CancellationToken.None);
                            break;
                        case OemConnectionStateUpdate connectionState:
                            viewModel.ReportOemConnectionState(connectionState.Message);
                            break;
                    }
                });
                return ValueTask.CompletedTask;
            },
            exception =>
            {
                RuntimeDiagnosticLog.Write("gcu-error", $"{exception.GetType().Name}: {exception.Message}");
                Dispatcher.BeginInvoke(() => viewModel.ReportOemStatusUnavailable(exception.Message));
                return ValueTask.CompletedTask;
            },
            oemStatusCancellation.Token);
    }

    private void StartRuntimeCapabilityProbe(GcuMqttStatusSource source,
        IGpuOutputModeController gpu, MainWindowViewModel viewModel)
    {
        if (isExiting) return;
        capabilityGpuOutputController = gpu;
        if (capabilityProbeTask is { IsCompleted: false }) return;
        capabilityProbeTask = ProbeRuntimeCapabilitiesWhenReadyAsync(source, gpu, viewModel);
    }

    private async Task ProbeRuntimeCapabilitiesWhenReadyAsync(
        GcuMqttStatusSource gcuStatusSource,
        IGpuOutputModeController gpuOutputController,
        MainWindowViewModel viewModel)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), applicationLifetime.Token);
                var status = await gcuStatusSource.ReadStatusAsync(applicationLifetime.Token);
                var evidence = GcuRuntimeCapabilityMapper.Map(status);
                GpuOutputModeState? gpuState = null;
                try
                {
                    gpuState = await gpuOutputController.ReadStateAsync(applicationLifetime.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // GPU output mode is an independent optional capability.
                }

                evidence = evidence with
                {
                    HasGpuOutputModes = gpuState is not null && HasAnyGpuOutputMode(gpuState.Capabilities)
                };
                await DispatchDiscoveryUpdateAsync(() =>
                {
                    capabilityOemEvidence = MergeEvidence(capabilityOemEvidence, evidence);
                    if (gpuState is not null) viewModel.ApplyGpuOutputState(gpuState);
                    RefreshRuntimeCapabilities(viewModel);
                    _ = viewModel.SynchronizeControlSessionAsync(applicationLifetime.Token);
                });
                if (evidence.SupportedPlatformModes.Count > 0) return;
            }
            catch (OperationCanceledException) when (applicationLifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The GCU observer owns reconnection. Each new session restarts a bounded probe.
            }
        }
    }

    private void RefreshRuntimeCapabilities(MainWindowViewModel viewModel)
    {
        var identity = capabilityIdentity ?? viewModel.Dashboard.Identity;
        var inventory = capabilityInventory ?? UnprobedOemInventory();
        viewModel.ApplyRuntimeCapabilities(RuntimeCapabilityFactory.Create(
            identity,
            inventory,
            capabilityOemEvidence,
            capabilityCpuBackends));
    }

    private static OemRuntimeEvidence MergeEvidence(
        OemRuntimeEvidence current,
        OemRuntimeEvidence update) => RuntimeEvidenceMerger.Merge(current, update);

    private static bool HasAnyGpuOutputMode(GpuOutputModeCapabilities capabilities) =>
        capabilities.SupportsHybrid || capabilities.SupportsDiscrete || capabilities.SupportsIntegrated;

    private static OemControlInventory UnprobedOemInventory() =>
        new([], false, "OEM control chain has not been probed yet.");

    private static IReadOnlyList<CpuBackendCapability> MergeDirectCpuCapability(
        IReadOnlyList<CpuBackendCapability> capabilities,
        CpuBackendCapability? directCapability)
    {
        if (directCapability is null)
        {
            return capabilities;
        }

        var merged = capabilities
            .Where(item => item.Backend != directCapability.Backend)
            .ToList();
        merged.Add(directCapability);
        return merged;
    }

    private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock && mainViewModel is { } vm)
            Dispatcher.BeginInvoke(() => _ = vm.OnDesktopReturnAsync("unlock"));
    }

    private void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (mainViewModel is null) return;
        var powerLineStatus = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
        var sourceChanged = powerLineStatus != lastPowerLineStatus;
        // Before the charge limit reacts: a click made before this change must see it.
        if (sourceChanged) mainViewModel.NotePowerSourceChanged();
        _ = UpdateChargePowerAvailabilityAsync(e.Mode != PowerModes.Suspend
            && powerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
        if (sourceChanged || e.Mode is PowerModes.Suspend or PowerModes.Resume) mainViewModel.NoteAmdTestConditionChange();
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume || powerLineStatus != lastPowerLineStatus)
            _ = experiments?.PauseAutomaticallyAsync("供电或睡眠状态发生变化，动态节能已暂停。");
        lastPowerLineStatus = powerLineStatus;
        if (e.Mode is PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(() =>
                _ = mainViewModel.SynchronizeControlSessionAsync(CancellationToken.None));
            Dispatcher.BeginInvoke(() =>
                _ = mainViewModel.OnDesktopReturnAsync("resume"));
        }
        if (e.Mode is PowerModes.StatusChange && sourceChanged
            && powerLineStatus == System.Windows.Forms.PowerLineStatus.Online)
        {
            // Mains power is back: the cooler is usually powered from the same socket.
            Dispatcher.BeginInvoke(() =>
                _ = mainViewModel.TryAutoConnectLiquidCoolingAsync(CancellationToken.None, "AC restored"));
            if (chargeResumeWaitingForPower)
                _ = ResumeChargeLimitAsync(mainViewModel, TimeSpan.FromSeconds(3));
        }
        if (e.Mode is PowerModes.Resume || (e.Mode is PowerModes.StatusChange && sourceChanged))
        {
            Dispatcher.BeginInvoke(() =>
                _ = ApplyAutomaticRefreshRateForCurrentPowerSourceAsync(mainViewModel));
        }
    }

    private async Task UpdateChargePowerAvailabilityAsync(bool available)
    {
        if (isExiting || sessionCharge is null) return;
        try { await sessionCharge.SetPowerAvailableAsync(available, applicationLifetime.Token); }
        catch (OperationCanceledException) when (applicationLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            sessionCharge.RequestStop("供电状态处理未完成，停止限充并保留恢复记录。");
            RuntimeDiagnosticLog.Write("charge-power-session", $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private async Task InitializePerformancePolicyWhenReadyAsync(MainWindowViewModel viewModel)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                await viewModel.InitializePerformancePolicyAsync(CancellationToken.None);
                if (!viewModel.PerformanceReadbackText.Contains("暂未读取", StringComparison.Ordinal))
                {
                    return;
                }
            }
            catch (Exception)
            {
                // The GCU observer owns reconnection; this warm-up only populates initial UI values.
            }
        }
    }

    private async Task InitializePlatformModeWhenReadyAsync(MainWindowViewModel viewModel)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                if (await viewModel.InitializePlatformModeAsync(CancellationToken.None)) return;
            }
            catch (Exception)
            {
                // The shared GCU observer owns reconnection; retry startup mode read briefly.
            }
        }
    }

    private static async Task SynchronizeScheduleWhenReadyAsync(MainWindowViewModel viewModel)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(750));
                if (await viewModel.SynchronizeControlSessionAsync(CancellationToken.None)) return;
            }
            catch (Exception)
            {
                // The status source owns reconnects; retry only during the short startup window.
            }
        }
    }

    private static MachineIdentity ReadIdentity(IWmiQuery query)
    {
        try
        {
            return new WindowsMachineIdentityReader(query, reportQueryFailure: (name, exception) =>
                RuntimeDiagnosticLog.Write("identity-discovery", $"{name}: {exception.GetType().Name}")).Read();
        }
        catch (Exception)
        {
            return new("UNKNOWN", "设备识别暂不可用", string.Empty, "处理器识别暂不可用", string.Empty);
        }
    }

    private static IReadOnlyList<DisplayAdapter> ReadDisplayAdapters(IWmiQuery query)
    {
        try
        {
            return new WindowsDisplayAdapterReader(query).ReadAdapters();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
