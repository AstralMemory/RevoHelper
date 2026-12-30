using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using RevoHelper.App.Controls;
using RevoHelper.App.Diagnostics;
using RevoHelper.App.Monitoring;
using RevoHelper.App.Lifecycle;
using RevoHelper.App.ProcessCores;
using RevoHelper.App.Settings;
using RevoHelper.App.SystemControl;
using RevoHelper.App.Updates;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Telemetry;
using RevoHelper.Core.Fans;
using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.OemStatus;

namespace RevoHelper.App.Presentation;

public sealed partial class MainWindowViewModel : INotifyPropertyChanged
{
    private string selectedProfileId = "balanced";
    private TurboStrategy selectedTurboStrategy = TurboStrategy.Quiet;
    private HomeDrawer activeDrawer;
    private ApplicationSettings applicationSettings;
    private readonly IApplicationSettingsStore settingsStore;
    private readonly IStartupRegistration startupRegistration;
    private readonly ICpuPolicyController? cpuPolicyController;
    private readonly IProcessorBoostController? boostController;
    private readonly IPlatformModeController? platformModeController;
    private readonly IGpuOutputModeController? gpuOutputModeController;
    private readonly IProcessorFrequencyLimitController? frequencyLimitController;
    private readonly ProcessorCoreClasses? processorCoreClasses;
    private readonly IConflictServiceManager? conflictServiceManager;
    private readonly IQuickControlsController? quickControlsController;
    private readonly ILightingProfileStore lightingProfileStore;
    private readonly IDisplayController? displayController;
    private readonly SemaphoreSlim displayOperationGate = new(1, 1);
    private long displayRequestRevision;
    private readonly ICustomPerformanceController? customPerformanceController;
    private readonly IOemFanController? fanController;
    private readonly IFanBoostController? fanBoostController;
    private readonly IShutdownScheduler? shutdownScheduler;
    private readonly ILatestReleaseSource? latestReleaseSource;
    private readonly IDiagnosticReportSource? diagnosticReport;
    private readonly Func<bool> officialConsoleRunningProbe;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly PerformanceScheduleController? scheduleController;
    private readonly Func<TimeSpan, CancellationToken, Task> verificationDelay;
    private readonly Action<string, string>? diagnostic;
    private readonly Dictionary<string, FanCurveTable> fanReadbacksByProfile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FanCurveTable> fanDraftsByProfile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CpuPowerLimitProfile> powerReadbacksByProfile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CpuPowerLimitDraft> powerDraftsByProfile = new(StringComparer.OrdinalIgnoreCase);
    // Profiles whose PL1 or PL2 is still the 45/65 placeholder: no OEM file and nothing saved. Each becomes the profile's
    // own once the user sets it or it is read for the profile; one set alone does not make the other its own. Until
    // both are, PL is neither written nor saved as the profile's.
    private readonly HashSet<string> placeholderPl1 = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> placeholderPl2 = new(StringComparer.OrdinalIgnoreCase);
    private const string PowerPl1MissingMessage = "PL1 还没有这个档位自己的数值，这次没有写入功耗；把 PL1 也设好后再应用。";
    private const string PowerPl2MissingMessage = "PL2 还没有这个档位自己的数值，这次没有写入功耗；把 PL2 也设好后再应用。";
    private const string SettingsNotSavedPrefix = "设置保存失败，重启后不会保留";
    private const string PerformanceSaveFailedMessage = "设置已应用，但保存失败，重启后不会保留；可以再试一次。";
    private const string ChangedElsewhereBeforeApplyMessage = "档位已在别处切换，这次修改未应用。";
    private readonly Dictionary<string, ProcessorBoostMode> boostDraftsByProfile = new(StringComparer.OrdinalIgnoreCase)
    {
        ["office:1"] = ProcessorBoostMode.EfficientEnabled,
        ["balanced:1"] = ProcessorBoostMode.Aggressive,
        ["turbo:Quiet"] = ProcessorBoostMode.Aggressive,
        ["turbo:HighEfficiency"] = ProcessorBoostMode.Aggressive,
        ["custom:1"] = ProcessorBoostMode.Aggressive,
        ["custom:2"] = ProcessorBoostMode.Aggressive,
        ["custom:3"] = ProcessorBoostMode.Aggressive,
        ["custom:4"] = ProcessorBoostMode.Aggressive,
        ["custom:5"] = ProcessorBoostMode.Aggressive
    };
    // Each profile's own frequency cap. A profile missing here shows its first-use draft.
    private readonly Dictionary<string, FrequencyDraft> frequencyDrafts = new(StringComparer.OrdinalIgnoreCase);
    private string statusMessage = "正在初始化设备状态…";
    private string telemetryStatusMessage = "正在初始化设备状态…";
    private bool hasOperationFeedback;
    private readonly Dictionary<(DeviceKind Kind, string Model), DateTimeOffset> deviceSampleTimes = [];
    private sealed record OemTemperature(double Celsius, DateTimeOffset At, long Timestamp);
    private OemTemperature? oemCpuTemperature;
    private static readonly TimeSpan TelemetryMaximumAge = TimeSpan.FromSeconds(4);
    private FanCurveTable? fanReadback;
    private FanCurveTable? fanDraft;
    private bool showingCpuFan = true;
    private bool isFanCurveValid;
    private bool isFanBusy;
    private bool isFanIndependentOutputEnabled = true;
    private bool isFanTransitionSensitivityEnabled = true;
    private int fanTransitionSensitivity = 18;
    private int selectedCustomProfileIndex = 1;
    private ProcessorBoostMode selectedProcessorBoostMode = ProcessorBoostMode.Aggressive;
    private string? livePerformanceReadbackText;
    private bool isApplyingPerformancePolicy;
    private bool isApplyingPlatformMode;
    private long platformRequestRevision;
    private long platformCommandRevision = -1;
    private CancellationTokenSource newerPlatformRequest = new();
    private PlatformModeSelection? confirmedPlatformSelection;
    private readonly SemaphoreSlim performanceTransitionGate = new(1, 1);
    // Set once exit has taken the gate above; it is never released again.
    private bool exitHoldsPerformanceGate;
    private volatile bool isShuttingDown;
    private PlatformModeSelection? pendingFrequencyObservation;
    private long pendingFrequencyObservationRevision;
    // The pending observation's outcome, awaited by a resync merged into it.
    private TaskCompletionSource<bool>? pendingFrequencyObservationResult;
    private PlatformModeSelection? modeOnlyPlatformSelection;
    // A mode-only switch whose frequency sync the start-up recovery deferred: the next report
    // of that mode, or the start-up resync, still does it once.
    private PlatformModeSelection? modeOnlyFrequencySyncOwed;
    private long platformObservationRevision;
    private LocalizedUiCopy localizedUiCopy;
    private GpuOutputMode selectedGpuOutputMode = GpuOutputMode.Hybrid;
    private GpuOutputModeState? gpuOutputState;
    // Set by the first switch made here: until the restart the mode from before it stays in effect (null when unknown).
    private bool gpuOutputSwitched;
    private GpuOutputMode? gpuOutputModeInEffect;
    private bool isApplyingGpuOutputMode;
    private bool isProcessorFrequencyLimitEnabled;
    // Null is "不限".
    private int? selectedMaximumProcessorFrequencyMhz;
    private int selectedMaximumEfficiencyCoreFrequencyMhz = MaximumFrequencyCapMhz;
    private bool isSeparateCoreFrequencyLimitEnabled;
    private string processorFrequencyLimitStatusText = "等待读取当前 Windows 频率上限";
    // The line shows a value read before the profile on screen changed: it says it is updating until a read.
    private bool frequencyReadbackOwed;
    private bool frequencyReadbackShown;
    private RuntimeCapabilitySnapshot? runtimeCapabilities;
    private bool isManagingConflictServices;
    private string conflictServiceOperationStatusText = "选择服务后可临时停止或恢复运行。";
    private bool? isOfficialConsoleRunning;
    private bool isWinKeyEnabled;
    private bool isFnKeyEnabled;
    private bool isOsdEnabled;
    private bool isWifiEnabled;
    private bool isBluetoothEnabled;
    private bool isTouchpadEnabled;
    private bool isWebcamEnabled;
    private bool isCopilotKeyEnabled;
    // Key and device switch writes running now and how many have started, and what each switch's latest write
    // wants until a few seconds after its answer (ShowsObserved).
    private int keyboardControlWrites;
    private int keyboardControlWriteGeneration;
    private readonly Dictionary<Enum, KeyControlTarget> keyControlTargets = [];
    private readonly Dictionary<Enum, SemaphoreSlim> keyControlWriteGates = [];
    private DateTimeOffset? keyControlRecheckAt;
    private static readonly TimeSpan KeyControlSettleTime = TimeSpan.FromSeconds(3);
    // HidDifferentState: a different state came while the write was out and was kept off the switch.
    private sealed record KeyControlTarget(bool Value, int Write, DateTimeOffset? SettlesAt, bool HidDifferentState = false);
    // For a read still out: when each switch last had a newer word, a status naming it or a write to it.
    private long keyFieldSequence;
    private readonly Dictionary<Enum, long> keyFieldChangedAt = [];
    private bool isKeyboardLightingEnabled;
    private bool isSelectedLightingZoneEnabled = true;
    private string lightingColorHex = "#8000FF";
    private int lightingBrightness = 3;
    private int lightingSpeed = 2;
    private int lightingSleepSeconds = 120;
    private bool isReadingLighting;
    private bool isLiquidCoolingConnected;
    private LiquidCoolingFanMode selectedLiquidCoolingFanMode = LiquidCoolingFanMode.Balanced;
    private LiquidCoolingPumpMode selectedLiquidCoolingPumpMode = LiquidCoolingPumpMode.Balanced;
    private int? liquidCoolingFanDutyPercent;
    private int? liquidCoolingPumpDutyPercent;
    private string? selectedLiquidCoolingDeviceId;
    private string? liquidCoolingFirmwareVersion;
    private bool? liquidCoolingCanControl = false;
    private bool isLiquidCoolingPriming;
    private bool? liquidCoolingMeterNormal;
    private bool isLiquidCoolingBusy;
    private bool isRefreshingLiquidCoolingStatus;
    private BatteryProtectionMode selectedBatteryProtectionMode = BatteryProtectionMode.Balanced;
    private int? batteryPercent;
    private bool isUsbChargingWhileOffEnabled;
    private bool supportsAcAutoBoot;
    private bool isAcAutoBootEnabled;
    private bool isHighPerformancePowerModeEnabled;
    private bool isDeepSleepEnabled;
    private int selectedDeepSleepMinutes = 30;
    private int batteryChargeLimitPercent = 80;
    private bool supportsBatteryChargeLimit;
    private DisplayColorMode selectedDisplayColorMode = DisplayColorMode.Default;
    private bool isDisplayColorManagementEnabled;
    private bool supportsDisplayColorManagement;
    private bool isMiniLedLocalDimmingEnabled;
    private bool supportsMiniLedLocalDimming;
    private string displayName = "当前显示器";
    private string displayResolutionText = "等待读取";
    private int currentDisplayRefreshRateHz;
    private int selectedDisplayRefreshRateHz;
    private bool isDisplayBusy;
    private bool customOverclockingEnabled;
    private bool customCpuTemperatureWallEnabled;
    private int customCpuTemperatureWallC = 95;
    private int customCpuBurstPowerLimitWatts = 145;
    private bool customCpuAdvancedMenuEnabled;
    private int customGpuTgpWatts = 150;
    private bool customGpuDynamicBoostEnabled;
    private int customGpuDynamicBoostWatts = 5;
    private int customGpuCoreOffsetMhz;
    private int customGpuMemoryOffsetMhz;
    private bool isApplyingCustomPerformance;
    private bool isFanBoostSupported;
    private bool isFanBoostEnabled;
    private bool isFanBoostBusy;
    private string fanBoostStatusText = "等待读取强冷状态。";
    private int selectedShutdownMinutes = 30;
    private bool isShutdownScheduled;
    private bool isShutdownBusy;
    private DateTimeOffset? shutdownDueAt;
    private string shutdownStatusText = "";

    public MainWindowViewModel(HomeDashboard dashboard)
        : this(dashboard, new(), NullSettingsStore.Instance, NullStartupRegistration.Instance)
    {
    }

    public MainWindowViewModel(
        HomeDashboard dashboard,
        ApplicationSettings settings,
        IApplicationSettingsStore settingsStore,
        IStartupRegistration startupRegistration,
        ICpuPolicyController? cpuPolicyController = null,
        IProcessorBoostController? boostController = null,
        IPlatformModeController? platformModeController = null,
        IGpuOutputModeController? gpuOutputModeController = null,
        IProcessorFrequencyLimitController? frequencyLimitController = null,
        Func<TimeSpan, CancellationToken, Task>? verificationDelay = null,
        IConflictServiceManager? conflictServiceManager = null,
        IQuickControlsController? quickControlsController = null,
        IDisplayController? displayController = null,
        Func<bool>? officialConsoleRunningProbe = null,
        ICustomPerformanceController? customPerformanceController = null,
        ILightingProfileStore? lightingProfileStore = null,
        IOemFanController? fanController = null,
        Func<DateTimeOffset>? utcNow = null,
        ExperimentalControlsViewModel? experiments = null,
        IFanBoostController? fanBoostController = null,
        IShutdownScheduler? shutdownScheduler = null,
        Action<string, string>? diagnostic = null,
        ILatestReleaseSource? latestReleaseSource = null,
        IDiagnosticReportSource? diagnosticReport = null,
        ProcessorCoreClasses? processorCoreClasses = null,
        OfficialFrontendExit? officialFrontendExit = null,
        Func<(bool? Online, int? Battery)>? amdTestPowerStatus = null,
        Func<long>? amdTimestamp = null,
        Func<SystemStatusSnapshot>? systemStatusReader = null,
        Func<long>? clickClock = null,
        Func<MachineIdentity, IAmdCurveControl>? amdCurveFactory = null,
        IAmdCurveSessionLog? amdCurveSession = null,
        Func<TimeSpan>? sinceLastInput = null,
        Func<bool>? isScreenFilled = null)
    {
        this.sinceLastInput = sinceLastInput ?? UserInput.SinceLast;
        var screen = FullScreenWatch.OnWindows();
        this.isScreenFilled = isScreenFilled ?? (() => screen.IsFullScreen(IntPtr.Zero) == true);
        this.clickClock = clickClock ?? (() => Environment.TickCount64);
        this.amdCurveFactory = amdCurveFactory;
        this.amdCurveSession = amdCurveSession;
        this.amdTestPowerStatus = amdTestPowerStatus;
        this.amdTimestamp = amdTimestamp ?? System.Diagnostics.Stopwatch.GetTimestamp;
        this.systemStatusReader = systemStatusReader ?? RevoHelper.Hardware.Windows.Telemetry.WindowsSystemStatusReader.Read;
        amdTelemetryEnabled = dashboard.Identity.Cpu.Vendor is CpuVendor.Amd;
        this.officialFrontendExit = officialFrontendExit;
        this.latestReleaseSource = latestReleaseSource;
        this.diagnosticReport = diagnosticReport;
        this.processorCoreClasses = processorCoreClasses;
        Experiments = experiments ?? new();
        Monitor.ProblemReported += text => ShowStatus(HomeDrawer.PerformanceMonitor, text,
            text.Length > 0 ? PageStatusKind.Attention : PageStatusKind.Ready);
        ProcessCores.StatusChanged += () => { if (ActiveDrawer == HomeDrawer.Performance) NotifyPageHeader(); };
        Dashboard = dashboard;
        deviceSampleTimes.Clear();
        Devices = new ObservableCollection<DeviceStatus>(dashboard.Devices);
        FanPoints = [];
        ConflictServices = [];
        LiquidCoolingDevices = [];
        LiquidCoolingDevices.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSeveralLiquidCoolingDevices));
        DisplayRefreshRates = [];
        LightingEffectOptions = [];
        var uiLanguageCode = LocalizedUiCopy.NormalizeLanguageCode(settings.UiLanguageCode);
        applicationSettings = settings with
        {
            WindowScalePercent = WindowScaleGeometry.NormalizePercent(settings.WindowScalePercent),
            UiLanguageCode = uiLanguageCode
        };
        localizedUiCopy = LocalizedUiCopy.For(uiLanguageCode);
        UiLanguageService.Current.SetLanguage(uiLanguageCode);
        Monitor.RefreshLanguage();
        this.settingsStore = settingsStore;
        this.startupRegistration = startupRegistration;
        this.cpuPolicyController = cpuPolicyController;
        this.boostController = boostController;
        this.platformModeController = platformModeController;
        this.gpuOutputModeController = gpuOutputModeController;
        this.frequencyLimitController = frequencyLimitController;
        this.conflictServiceManager = conflictServiceManager;
        this.quickControlsController = quickControlsController;
        // Runtime composition supplies the persistent store explicitly. Standalone view models
        // (including previews/tests) must not read or modify the signed-in user's lighting file.
        this.lightingProfileStore = lightingProfileStore ?? new MemoryLightingProfileStore();
        this.displayController = displayController;
        this.customPerformanceController = customPerformanceController;
        this.fanController = fanController;
        this.fanBoostController = fanBoostController;
        this.shutdownScheduler = shutdownScheduler;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        liquidCoolingReconnect = new(this.utcNow);
        this.officialConsoleRunningProbe = officialConsoleRunningProbe ?? (() => false);
        this.verificationDelay = verificationDelay ?? Task.Delay;
        this.diagnostic = diagnostic;
        RestoreSavedLightingProfile();
        if (cpuPolicyController is not null && boostController is not null && platformModeController is not null)
        {
            scheduleController = new(
                platformModeController,
                cpuPolicyController,
                boostController,
                frequencyLimitController ?? new NullProcessorFrequencyLimitController(),
                diagnostic: diagnostic);
        }
        LoadSavedPerformanceProfiles(settings);
        SwitchFrequencyDraftForCurrentProfile();
        RefreshAmdCurveCard();
        Experiments.Charge.PropertyChanged += (_, _) => OnPropertyChanged(nameof(HomeBatteryState));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void TraceControl(string area, string message)
    {
        try { diagnostic?.Invoke(area, message); }
        catch (Exception) { /* Diagnostics cannot alter control outcomes. */ }
    }
    public event Action? CapabilityRecheckRequested;
    private bool isCapabilityDetectionBusy;

    public bool IsCapabilityDetectionBusy => isCapabilityDetectionBusy;
    public bool CanRecheckCapabilities => !isCapabilityDetectionBusy && !isShuttingDown;
    public string CapabilityRecheckLabel => isCapabilityDetectionBusy ? "正在检测…" : "重新检测";

    public void SetCapabilityDetectionBusy(bool busy)
    {
        if (isCapabilityDetectionBusy == busy) return;
        isCapabilityDetectionBusy = busy;
        OnPropertyChanged(nameof(IsCapabilityDetectionBusy));
        OnPropertyChanged(nameof(CanRecheckCapabilities));
        OnPropertyChanged(nameof(CapabilityRecheckLabel));
        NotifyCapabilityReasons();
    }

    public void RequestCapabilityRecheck()
    {
        if (!CanRecheckCapabilities || CapabilityRecheckRequested is null) return;
        SetCapabilityDetectionBusy(true);
        StatusMessage = "正在重新检测设备与官方控制组件…";
        CapabilityRecheckRequested.Invoke();
    }

    public HomeDashboard Dashboard { get; private set; }

    public IReadOnlyList<PerformanceProfile> Profiles => Dashboard.Profiles;

    public ObservableCollection<DeviceStatus> Devices { get; }

    public ObservableCollection<FanCurvePointViewModel> FanPoints { get; }

    public ObservableCollection<ConflictServiceItemViewModel> ConflictServices { get; }

    public ObservableCollection<int> DisplayRefreshRates { get; }

    public ObservableCollection<LightingEffectOption> LightingEffectOptions { get; }

    public IReadOnlyList<LightingProfile> LightingBuiltInProfiles => LightingProfileCatalog.BuiltIns;

    public IReadOnlyList<LightingDirectionOption> LightingDirectionOptions { get; } = LightingDirectionOption.All;

    public IReadOnlyList<LightingSleepOption> LightingSleepOptions { get; } =
    [
        new(0, "关闭"),
        new(10, "10 秒"),
        new(15, "15 秒"),
        new(20, "20 秒"),
        new(30, "30 秒"),
        new(45, "45 秒"),
        new(60, "1 分钟"),
        new(120, "2 分钟"),
        new(300, "5 分钟"),
        new(600, "10 分钟"),
        new(1200, "20 分钟"),
        new(1800, "30 分钟"),
        new(3600, "1 小时"),
        new(7200, "2 小时"),
        new(10800, "3 小时")
    ];

    public bool CanStopSelectedConflictServices =>
        conflictServiceManager is not null &&
        !isManagingConflictServices &&
        ConflictServices.Any(service => service.IsSelected && service.IsInstalled && service.IsRunning);

    public bool CanRestoreSelectedConflictServices =>
        conflictServiceManager is not null &&
        !isManagingConflictServices &&
        ConflictServices.Any(service => service.IsSelected && service.IsInstalled && !service.IsRunning);

    public string ConflictServiceOperationStatusText
    {
        get => conflictServiceOperationStatusText;
        private set
        {
            if (conflictServiceOperationStatusText == value) return;
            conflictServiceOperationStatusText = value;
            OnPropertyChanged();
        }
    }

    public bool? IsOfficialConsoleRunning
    {
        get => isOfficialConsoleRunning;
        private set
        {
            if (isOfficialConsoleRunning == value) return;
            isOfficialConsoleRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(OfficialConsoleStatusText));
            OnPropertyChanged(nameof(OfficialConsoleInstructionText));
        }
    }

    public string OfficialConsoleStatusText => IsOfficialConsoleRunning switch
    {
        true => "正在运行", false => "未运行", null => "状态未知"
    };
    public string OfficialConsoleInstructionText =>
        "RevoHelper可以与官方控制台共存，不会停用或禁用它们";

    public void UpdateConflictServices(IReadOnlyList<ConflictServiceStatus> statuses)
    {
        var selected = ConflictServices
            .Where(service => service.IsSelected)
            .Select(service => service.ServiceName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var service in ConflictServices)
        {
            service.PropertyChanged -= ConflictService_PropertyChanged;
        }
        ConflictServices.Clear();
        foreach (var status in statuses)
        {
            var service = new ConflictServiceItemViewModel(status)
            {
                IsSelected = selected.Contains(status.ServiceName)
            };
            service.PropertyChanged += ConflictService_PropertyChanged;
            ConflictServices.Add(service);
        }
        RefreshConflictServiceActionProperties();
    }

    private void RefreshOfficialConsoleStatus()
    {
        // The official tray counts too: it is what stays running after the window is closed.
        if (officialFrontendExit is { } exit)
        {
            var snapshot = exit.Inspect();
            bool? running = snapshot.Targets.Count > 0 ? true : snapshot.HasUnknown ? null : false;
            SetOfficialFrontendRunning(running);
            IsOfficialConsoleRunning = snapshot.LegacyRunning ? true : running;
            return;
        }
        try { IsOfficialConsoleRunning = officialConsoleRunningProbe(); }
        catch { IsOfficialConsoleRunning = null; }
    }

    public async Task RefreshConflictServicesAsync(CancellationToken cancellationToken)
    {
        RefreshOfficialConsoleStatus();
        if (conflictServiceManager is null) return;
        try
        {
            UpdateConflictServices(await conflictServiceManager.DetectAsync(cancellationToken));
            TraceControl("intel-services", "snapshot " + string.Join(",", ConflictServices.Select(service => $"{service.ServiceName}={service.NativeState}")));
        }
        catch (Exception exception)
        {
            ConflictServiceOperationStatusText = $"服务检测失败：{exception.Message}";
            TraceControl("intel-services", ConflictServiceOperationStatusText);
        }
    }

    public Task StopSelectedConflictServicesAsync(CancellationToken cancellationToken) =>
        ManageSelectedConflictServicesAsync(restore: false, cancellationToken);

    public Task RestoreSelectedConflictServicesAsync(CancellationToken cancellationToken) =>
        ManageSelectedConflictServicesAsync(restore: true, cancellationToken);

    private async Task ManageSelectedConflictServicesAsync(bool restore, CancellationToken cancellationToken)
    {
        if (conflictServiceManager is null || isManagingConflictServices) return;
        var serviceNames = ConflictServices
            .Where(service => service.IsSelected && service.IsInstalled && service.IsRunning == !restore)
            .Select(service => service.ServiceName)
            .ToArray();
        if (serviceNames.Length == 0) return;

        isManagingConflictServices = true;
        RefreshConflictServiceActionProperties();
        try
        {
            string? failure = null;
            var command = restore ? "start" : "stop";
            TraceControl("intel-services", $"manual {command} requested={string.Join(",", serviceNames)}");
            try
            {
                if (restore)
                    await conflictServiceManager.RestoreAsync(serviceNames, cancellationToken);
                else
                    await conflictServiceManager.StopAsync(serviceNames, cancellationToken);
            }
            catch (Exception exception)
            {
                failure = $"服务{(restore ? "恢复" : "停止")}失败：{exception.Message}";
            }
            // A partially completed or cancelled operation can still have changed
            // earlier services. Refresh without reusing the cancelled command token.
            try
            {
                using var refreshTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var statuses = await conflictServiceManager.DetectAsync(refreshTimeout.Token).WaitAsync(refreshTimeout.Token);
                UpdateConflictServices(statuses);
                TraceControl("intel-services", "after " + command + " " + string.Join(",",
                    statuses.Select(service => $"{service.ServiceName}={service.NativeState}")));
                var expected = restore ? "Running" : "Stopped";
                var unconfirmed = serviceNames.Where(name => !statuses.Any(service =>
                    service.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    service.IsInstalled && service.NativeState.Equals(expected, StringComparison.OrdinalIgnoreCase))).ToArray();
                if (failure is null && unconfirmed.Length > 0)
                    failure = "服务状态尚未确认：" + string.Join("、", unconfirmed) + "。";
            }
            catch (Exception exception)
            {
                failure = (failure is null ? "" : failure + "；") + $"服务检测失败：{exception.Message}";
            }
            ConflictServiceOperationStatusText = failure ?? (restore
                ? "所选服务已恢复运行，并已重新检测状态。"
                : "所选服务已停止，并已重新检测状态。");
            TraceControl("intel-services", $"manual {command} result={ConflictServiceOperationStatusText}");
        }
        finally
        {
            isManagingConflictServices = false;
            RefreshConflictServiceActionProperties();
        }
    }

    private void ConflictService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConflictServiceItemViewModel.IsSelected))
        {
            RefreshConflictServiceActionProperties();
        }
    }

    private void RefreshConflictServiceActionProperties()
    {
        OnPropertyChanged(nameof(CanStopSelectedConflictServices));
        OnPropertyChanged(nameof(CanRestoreSelectedConflictServices));
    }

    public bool IsShowingCpuFan => showingCpuFan;

    public bool IsShowingGpuFan => !showingCpuFan;

    public bool IsFanCurveValid
    {
        get => isFanCurveValid;
        private set
        {
            if (isFanCurveValid == value) return;
            isFanCurveValid = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFanApplyEnabled));
        }
    }

    public bool CanEditFanSettings =>
        IsCustomProfileSelected && SupportsPlatformMode(PlatformMode.Custom) && SupportsFeature(HardwareFeature.OemFanCurves) &&
        fanController is not null && fanDraft is not null && !isFanBusy && !isApplyingPlatformMode;

    public bool IsFanApplyEnabled => CanEditFanSettings && IsFanCurveValid;

    public string FanEditingAvailabilityText => IsCustomProfileSelected
        ? "拖动圆点或直接改数值，松手后自动应用。温度越高，转速应越高；虚线是现在的温度。"
        : "官方预设的曲线通常不能调整，这里仅供参考；切换到自定义模式后可以修改。";

    public double FanCurveSurfaceOpacity => IsCustomProfileSelected ? 1d : 0.76d;

    public bool IsFanIndependentOutputEnabled
    {
        get => isFanIndependentOutputEnabled;
        set
        {
            if (isFanIndependentOutputEnabled == value) return;
            isFanIndependentOutputEnabled = value;
            if (fanDraft is not null)
            {
                fanDraft = fanDraft with { IndependentCpuGpuControl = value };
                fanDraftsByProfile[CurrentFanCurveKey] = fanDraft;
            }
            OnPropertyChanged();
        }
    }

    public bool IsFanTransitionSensitivityEnabled
    {
        get => isFanTransitionSensitivityEnabled;
        set
        {
            if (isFanTransitionSensitivityEnabled == value) return;
            isFanTransitionSensitivityEnabled = value;
            OnPropertyChanged();
        }
    }

    public int FanTransitionSensitivity
    {
        get => fanTransitionSensitivity;
        set
        {
            var clamped = Math.Clamp(value,
                FanResponseSettings.MinimumTransitionDelayMilliseconds,
                FanResponseSettings.MaximumTransitionDelayMilliseconds);
            if (fanTransitionSensitivity == clamped) return;
            fanTransitionSensitivity = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FanTransitionSensitivityText));
        }
    }

    public string FanTransitionSensitivityText => $"{FanTransitionSensitivity} ms/0.5%";

    public string MachineName => Dashboard.Identity.ProductName;

    public bool CanUseOfficeMode => CanAttemptPlatformMode(PlatformMode.Office);
    // A partial status/profile list is not a complete inventory of supported modes.
    // Keep typed base commands available for explicit manual attempts.
    public bool ShowOfficeMode => true;
    public bool ShowBalancedMode => true;
    public bool ShowTurboMode => true;
    public bool ShowTurboStrategies => runtimeCapabilities?.SupportedPlatformModes.Contains(PlatformMode.TurboHigh) == true;
    public string TurboModeDescription => ShowTurboStrategies ? UiCopy.TurboDescription
        : SelectedUiLanguageCode == "en-US" ? "OEM performance preset" : "固件性能预设";
    public bool ShowCustomMode => true;
    public bool HasTwoPresetModes => false;
    public int PresetRowSpan => 1;
    public string OfficeModeTitle => UiCopy.OfficeTitle;
    public string BalancedModeTitle => UiCopy.BalancedTitle;
    public string OfficeModeDescription => UiCopy.OfficeDescription;
    public string BalancedModeDescription => UiCopy.BalancedDescription;

    private void RefreshModePresentation()
    {
        foreach (var property in new[] { nameof(ShowOfficeMode), nameof(ShowBalancedMode),
            nameof(ShowTurboMode), nameof(ShowTurboStrategies), nameof(TurboModeDescription), nameof(ShowCustomMode), nameof(HasTwoPresetModes), nameof(PresetRowSpan),
            nameof(OfficeModeTitle), nameof(BalancedModeTitle), nameof(OfficeModeDescription),
            nameof(BalancedModeDescription), nameof(CurrentFanProfileLabel), nameof(DrawerSubtitle) }) OnPropertyChanged(property);
        NotifyCapabilityReasons();
    }
    public bool CanUseBalancedMode => CanAttemptPlatformMode(PlatformMode.Balanced);
    public bool CanUseTurboQuietMode => CanAttemptPlatformMode(PlatformMode.TurboQuiet);
    public bool CanUseTurboHighMode => CanAttemptPlatformMode(PlatformMode.TurboHigh);
    public bool CanUseCustomMode => CanAttemptPlatformMode(PlatformMode.Custom);
    public bool CanOpenFanAdjustment => SupportsFeature(HardwareFeature.OemFanCurves);
    public string OfficeModeTooltip => CanUseOfficeMode ? OfficeModeDescription : ModeAvailabilityReason();
    public string BalancedModeTooltip => CanUseBalancedMode ? BalancedModeDescription : ModeAvailabilityReason();
    public string TurboModeTooltip => CanUseTurboQuietMode ? TurboModeDescription : ModeAvailabilityReason();
    public string CustomModeTooltip => CanUseCustomMode ? UiCopy.CustomDescription : ModeAvailabilityReason();
    public string PlatformModeAvailabilityReason => CapabilityReason(HardwareFeature.OemPlatformModes);

    private string ModeAvailabilityReason() => IsCapabilityDetectionBusy
        ? "正在检测设备与档位，请稍候；无需重复点击。"
        : SupportsFeature(HardwareFeature.OemPlatformModes)
            ? "尚未收到此档位的可用证据；可以重新检测，暂不代表机型不支持。"
            : PlatformModeAvailabilityReason;

    private void NotifyCapabilityReasons()
    {
        OnPropertyChanged(nameof(OfficeModeTooltip));
        OnPropertyChanged(nameof(BalancedModeTooltip));
        OnPropertyChanged(nameof(TurboModeTooltip));
        OnPropertyChanged(nameof(CustomModeTooltip));
        OnPropertyChanged(nameof(PlatformModeAvailabilityReason));
        OnPropertyChanged(nameof(FanAvailabilityReason));
        OnPropertyChanged(nameof(GpuOutputAvailabilityReason));
        OnPropertyChanged(nameof(LightingAvailabilityReason));
        OnPropertyChanged(nameof(LiquidCoolingAvailabilityReason));
    }
    public bool CanOpenGpuOutput => gpuOutputModeController is not null;
    public bool CanOpenLighting => SupportsFeature(HardwareFeature.Lighting);
    public bool CanOpenLiquidCooling => SupportsFeature(HardwareFeature.LiquidCooling);
    public bool CanOpenPerformanceAdjustment =>
        SupportsFeature(HardwareFeature.WindowsProcessorPolicy) ||
        SupportsFeature(HardwareFeature.OemCpuPowerLimits) ||
        HasVerifiedDirectPowerBackend;
    public bool CanEditOemPowerLimits =>
        SelectedProfileId == "custom" &&
        SupportsFeature(HardwareFeature.OemCpuPowerLimits);
    public bool CanEditDirectPowerLimits =>
        SelectedProfileId != "custom" &&
        HasVerifiedDirectPowerBackend;
    public bool CanEditPowerLimits => CanEditOemPowerLimits || CanEditDirectPowerLimits;
    public string OemPowerLimitAvailabilityReason => CanEditOemPowerLimits
        ? "当前自定义模式可以调整功耗。"
        : CanEditDirectPowerLimits
            ? "当前模式可以调整 CPU 功耗，调整后会检查是否生效。"
        : SelectedProfileId == "custom"
            ? CapabilityReason(HardwareFeature.OemCpuPowerLimits)
            : "当前模式的功耗由官方预设管理，显示的数值仅供参考，不能调整。";
    public string FanAvailabilityReason => CapabilityReason(HardwareFeature.OemFanCurves);
    public string GpuOutputAvailabilityReason => CapabilityReason(HardwareFeature.GpuOutputModes);
    public string LightingAvailabilityReason => CapabilityReason(HardwareFeature.Lighting);
    public string LiquidCoolingAvailabilityReason => CapabilityReason(HardwareFeature.LiquidCooling);
    public string PerformanceAvailabilityReason => CanOpenPerformanceAdjustment
        ? "Windows 处理器策略或 OEM 功耗控制后端已确认可用。"
        : "尚未确认可用的处理器控制后端。";

    public void ApplyRuntimeCapabilities(RuntimeCapabilitySnapshot snapshot)
    {
        runtimeCapabilities = snapshot;
        // Observed capabilities still govern dependent parameter editing. They do
        // not veto explicit base-mode requests or hide commands not yet observed.
        RefreshModePresentation();
        OnPropertyChanged(nameof(CanUseOfficeMode));
        OnPropertyChanged(nameof(CanUseBalancedMode));
        OnPropertyChanged(nameof(CanUseTurboQuietMode));
        OnPropertyChanged(nameof(CanUseTurboHighMode));
        OnPropertyChanged(nameof(CanUseCustomMode));
        OnPropertyChanged(nameof(CanOpenFanAdjustment));
        OnPropertyChanged(nameof(CanOpenGpuOutput));
        OnPropertyChanged(nameof(CanOpenLighting));
        OnPropertyChanged(nameof(CanOpenLiquidCooling));
        OnPropertyChanged(nameof(CanOpenPerformanceAdjustment));
        OnPropertyChanged(nameof(CanEditOemPowerLimits));
        OnPropertyChanged(nameof(CanEditDirectPowerLimits));
        OnPropertyChanged(nameof(CanEditPowerLimits));
        OnPropertyChanged(nameof(OemPowerLimitAvailabilityReason));
        OnPropertyChanged(nameof(FanAvailabilityReason));
        OnPropertyChanged(nameof(GpuOutputAvailabilityReason));
        OnPropertyChanged(nameof(LightingAvailabilityReason));
        OnPropertyChanged(nameof(LiquidCoolingAvailabilityReason));
        OnPropertyChanged(nameof(PerformanceAvailabilityReason));
        OnPropertyChanged(nameof(CanEditFanSettings));
        OnPropertyChanged(nameof(IsFanApplyEnabled));
        NotifyCapabilityReasons();
    }

    private bool SupportsFeature(HardwareFeature feature) =>
        runtimeCapabilities?.Supports(feature) ?? true;

    private bool HasVerifiedDirectPowerBackend =>
        runtimeCapabilities?.Supports(HardwareFeature.IntelRapl) == true ||
        runtimeCapabilities?.Supports(HardwareFeature.AmdSmu) == true;

    private bool CanEditPowerLimitsFor(PlatformModeSelection selection) =>
        selection.Mode == PlatformMode.Custom
            ? SupportsFeature(HardwareFeature.OemCpuPowerLimits)
            : HasVerifiedDirectPowerBackend;

    private bool SupportsPlatformMode(PlatformMode mode) =>
        runtimeCapabilities?.SupportedPlatformModes.Contains(mode) ?? true;

    private bool CanAttemptPlatformMode(PlatformMode mode) =>
        platformModeController is not null && !isShuttingDown && mode switch
        {
            PlatformMode.Office or PlatformMode.Balanced or PlatformMode.TurboQuiet or PlatformMode.Custom => true,
            PlatformMode.TurboHigh => ShowTurboStrategies,
            _ => false
        };

    private string CapabilityReason(HardwareFeature feature)
    {
        if (runtimeCapabilities is null ||
            !runtimeCapabilities.Features.TryGetValue(feature, out var capability))
        {
            return "正在探测当前设备是否支持此功能。";
        }

        if (capability.Availability == CapabilityAvailability.Available) return "已通过当前设备的运行时探测。";
        if (IsCapabilityDetectionBusy) return "正在检测设备与档位，请稍候；无需重复点击。";
        return capability.Diagnostic switch
        {
            CapabilityDiagnostic.IdentityUnconfirmed => "设备身份尚未识别成功；请重新检测，不代表机型不支持。",
            CapabilityDiagnostic.OtherManufacturer => "当前设备未识别为机械革命，暂不开放 OEM 控制。",
            CapabilityDiagnostic.ControlChainIncomplete => "官方控制组件未确认完整；请确认官方控制台及其服务可用后重新检测。",
            CapabilityDiagnostic.AwaitingEvidence when feature == HardwareFeature.OemPlatformModes =>
                "尚未收到可用档位信息；基础档位仍可手动尝试。",
            CapabilityDiagnostic.AwaitingEvidence => "尚未收到此功能的运行时证据。",
            _ => string.IsNullOrWhiteSpace(capability.Reason) ? "当前设备未确认支持此功能。" : capability.Reason
        };
    }

    public void UpdateDashboard(HomeDashboard dashboard)
    {
        Dashboard = dashboard;
        amdTelemetryEnabled = IsAmdCurveTestVisible;
        Devices.Clear();
        foreach (var device in dashboard.Devices)
        {
            Devices.Add(device);
        }
        OnPropertyChanged(nameof(Dashboard));
        OnPropertyChanged(nameof(Profiles));
        OnPropertyChanged(nameof(MachineName));
        OnPropertyChanged(nameof(IsAmdCurveTestVisible));
        OnPropertyChanged(nameof(AmdCurveSpecificationText));
        RefreshAmdCurveCard();
        RefreshAmdCurveReadinessIfSettingsOpen();
        OnPropertyChanged(nameof(CanRecordAmdCurveTest));
    }

    public bool IsReadOnlyPreview => true;

    public bool IsPlatformSwitchPending => isApplyingPlatformMode &&
        Volatile.Read(ref platformCommandRevision) == Volatile.Read(ref platformRequestRevision);

    public string ReleaseVersionText => "V1.1.2";

    public string ReleaseBadgeText => ReleaseVersionText.Replace("Snapshot ", "S", StringComparison.Ordinal);

    public string AppVersionText => $"RevoHelper {ReleaseVersionText} · {UiCopy.OpenSourceAndFree}";

    public LocalizedUiCopy UiCopy => localizedUiCopy;

    public AnnouncementCopy Announcements => AnnouncementCopy.For(SelectedUiLanguageCode, ReleaseVersionText);

    public IReadOnlyList<UiLanguageOption> UiLanguageOptions { get; } =
    [
        new("zh-CN", "简体中文"),
        new("en-US", "English")
    ];

    public string SelectedUiLanguageCode
    {
        get => applicationSettings.UiLanguageCode;
        set
        {
            var normalized = LocalizedUiCopy.NormalizeLanguageCode(value);
            if (string.Equals(normalized, applicationSettings.UiLanguageCode, StringComparison.Ordinal)) return;
            if (!TrySaveSettings(applicationSettings with { UiLanguageCode = normalized })) return;

            localizedUiCopy = LocalizedUiCopy.For(normalized);
            UiLanguageService.Current.SetLanguage(normalized);
            Monitor.RefreshLanguage();
            ProcessCores.RefreshLanguage();
            OnPropertyChanged();
            OnPropertyChanged(nameof(UiCopy));
            OnPropertyChanged(nameof(Announcements));
            RefreshUpdatePresentation();
            RefreshModePresentation();
            OnPropertyChanged(nameof(DrawerTitle));
            NotifyPageHeader();
            NotifyHomeTiles();
            OnPropertyChanged(nameof(AppVersionText));
            OnPropertyChanged(nameof(ProcessorFrequencyLimitEditorText));
        }
    }

    public IReadOnlyList<UiLanguageOption> UiThemeOptions { get; } =
    [
        new("light", "浅色"),
        new("dark", "深色")
    ];

    public string SelectedUiThemeCode
    {
        get => AppTheme.Normalize(applicationSettings.UiThemeCode);
        set
        {
            var normalized = AppTheme.Normalize(value);
            if (normalized == SelectedUiThemeCode) return;
            if (!TrySaveSettings(applicationSettings with { UiThemeCode = normalized })) return;
            OnPropertyChanged();
            NotifyModeColors();
        }
    }

    public bool IsWinKeyEnabled
    {
        get => isWinKeyEnabled;
        private set { if (isWinKeyEnabled == value) return; isWinKeyEnabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(HomeKeyboardState)); }
    }

    public bool IsFnKeyEnabled
    {
        get => isFnKeyEnabled;
        private set { if (isFnKeyEnabled == value) return; isFnKeyEnabled = value; OnPropertyChanged(); }
    }

    public bool IsOsdEnabled
    {
        get => isOsdEnabled;
        private set { if (isOsdEnabled == value) return; isOsdEnabled = value; OnPropertyChanged(); }
    }

    public bool IsWifiEnabled
    {
        get => isWifiEnabled;
        private set { if (isWifiEnabled == value) return; isWifiEnabled = value; OnPropertyChanged(); }
    }

    public bool IsBluetoothEnabled
    {
        get => isBluetoothEnabled;
        private set { if (isBluetoothEnabled == value) return; isBluetoothEnabled = value; OnPropertyChanged(); }
    }

    public bool IsTouchpadEnabled
    {
        get => isTouchpadEnabled;
        private set { if (isTouchpadEnabled == value) return; isTouchpadEnabled = value; OnPropertyChanged(); }
    }

    public bool IsWebcamEnabled
    {
        get => isWebcamEnabled;
        private set { if (isWebcamEnabled == value) return; isWebcamEnabled = value; OnPropertyChanged(); }
    }

    public bool IsCopilotKeyEnabled
    {
        get => isCopilotKeyEnabled;
        private set { if (isCopilotKeyEnabled == value) return; isCopilotKeyEnabled = value; OnPropertyChanged(); }
    }

    public bool SupportsWifiToggle { get; private set; }
    public bool SupportsBluetoothToggle { get; private set; }
    public bool SupportsTouchpadToggle { get; private set; }
    public bool SupportsWebcamToggle { get; private set; }
    public bool SupportsCopilotKeyToggle { get; private set; }
    public bool SupportsAnySystemToggle => SupportsWifiToggle || SupportsBluetoothToggle || SupportsTouchpadToggle || SupportsWebcamToggle;


    public bool IsLiquidCoolingConnected
    {
        get => isLiquidCoolingConnected;
        private set
        {
            if (isLiquidCoolingConnected == value) return;
            isLiquidCoolingConnected = value;
            OnPropertyChanged();
            if (ActiveDrawer == HomeDrawer.LiquidCooling) NotifyPageHeader();
        }
    }

    public LiquidCoolingFanMode SelectedLiquidCoolingFanMode
    {
        get => selectedLiquidCoolingFanMode;
        set
        {
            if (selectedLiquidCoolingFanMode == value) return;
            selectedLiquidCoolingFanMode = value;
            OnPropertyChanged();
            NotifyLiquidCoolingStrategy();
        }
    }

    public LiquidCoolingPumpMode SelectedLiquidCoolingPumpMode
    {
        get => selectedLiquidCoolingPumpMode;
        set { if (selectedLiquidCoolingPumpMode == value) return; selectedLiquidCoolingPumpMode = value; OnPropertyChanged(); }
    }

    public string LiquidCoolingFanStatusText => liquidCoolingReadUnavailable || liquidCoolingGcuConnected is null
        ? "状态未知"
        : !IsLiquidCoolingConnected
        ? "未连接"
        : liquidCoolingFanDutyPercent is { } percent ? $"{percent}%" : "状态未知";

    public string LiquidCoolingPumpStatusText => liquidCoolingReadUnavailable || liquidCoolingGcuConnected is null
        ? "状态未知"
        : !IsLiquidCoolingConnected
        ? "未连接"
        : liquidCoolingPumpDutyPercent switch
        {
            // PumpDuty is the value the official service keeps, not a measured pump speed, and it can be left
            // over from before sleep: the card reports the setting, never that the pump is actually turning.
            > 0 => "已开启",
            0 => "已关闭",
            _ => "状态未知"
        };

    private bool liquidCoolingReadUnavailable = true;
    public string LiquidCoolingConnectionStatusText => liquidCoolingReadUnavailable ? "状态未知" :
        (liquidCoolingGcuConnected, windowsLiquidCoolingConnected) switch
        {
            (true, true) => "已连接",
            (true, null) => "官方报告已连接，蓝牙未确认",
            (null, _) => "连接状态未确认",
            _ => "未连接"
        };

    public ObservableCollection<string> LiquidCoolingDevices { get; }

    public string? SelectedLiquidCoolingDeviceId
    {
        get => selectedLiquidCoolingDeviceId;
        set
        {
            if (string.Equals(selectedLiquidCoolingDeviceId, value, StringComparison.Ordinal)) return;
            if (!applyingLiquidCoolingState)
            {
                CancelLiquidCoolingRecovery();
                liquidCoolingSelectionDraft = true;
            }
            selectedLiquidCoolingDeviceId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LiquidCoolingDeviceDisplayName));
            OnPropertyChanged(nameof(LiquidCoolingDeviceDetailsText));
            RefreshLiquidCoolingActions();
        }
    }

    public string LiquidCoolingDeviceDisplayName => LiquidCoolerName.For(SelectedLiquidCoolingDeviceId) ?? "还没有水冷设备";

    /// <summary>With one cooler there is nothing to choose; the picker shows only when a scan found more.</summary>
    public bool HasSeveralLiquidCoolingDevices => LiquidCoolingDevices.Count > 1;

    public string LiquidCoolingDeviceDetailsText => string.IsNullOrWhiteSpace(SelectedLiquidCoolingDeviceId)
        ? "接通水冷箱电源并靠近电脑，然后点扫描"
        : string.IsNullOrWhiteSpace(liquidCoolingFirmwareVersion)
            ? LiquidCoolingConnectionStatusText
            : $"{LiquidCoolingConnectionStatusText} · 固件 {liquidCoolingFirmwareVersion} · 仪表{(liquidCoolingMeterNormal == false ? "异常" : "正常")}";

    public bool IsLiquidCoolingBusy
    {
        get => isLiquidCoolingBusy;
        private set
        {
            if (isLiquidCoolingBusy == value) return;
            isLiquidCoolingBusy = value;
            OnPropertyChanged();
            RefreshLiquidCoolingActions();
        }
    }

    public bool IsLiquidCoolingPriming
    {
        get => isLiquidCoolingPriming;
        private set
        {
            if (isLiquidCoolingPriming == value) return;
            isLiquidCoolingPriming = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLiquidCoolingPrimingNoticeVisible));
            OnPropertyChanged(nameof(LiquidCoolingPrimingButtonText));
            OnPropertyChanged(nameof(HomeLiquidCoolingState));
            RefreshLiquidCoolingActions();
        }
    }

    public bool IsLiquidCoolingPrimingNoticeVisible => IsLiquidCoolingPriming;
    public string LiquidCoolingPrimingButtonText => IsLiquidCoolingPriming ? "进行中" : "开始";

    public bool CanScanLiquidCooling => !IsLiquidCoolingBusy && !IsLiquidCoolingPriming;
    public bool CanConnectLiquidCooling => !IsLiquidCoolingBusy && !liquidCoolingReadUnavailable &&
        !IsLiquidCoolingPriming && !IsLiquidCoolingConnected &&
        liquidCoolingCanControl != false && !string.IsNullOrWhiteSpace(SelectedLiquidCoolingDeviceId);
    public bool CanDisconnectLiquidCooling => !IsLiquidCoolingBusy && !IsLiquidCoolingPriming && IsLiquidCoolingConnected && liquidCoolingCanControl != false;
    public bool CanPrimeLiquidCooling => !IsLiquidCoolingBusy && !IsLiquidCoolingPriming && IsLiquidCoolingConnected && liquidCoolingCanControl == true;
    public bool CanResetLiquidCooling => !IsLiquidCoolingBusy && !liquidCoolingReadUnavailable && !IsLiquidCoolingPriming && liquidCoolingCanControl == true;
    public bool CanControlLiquidCoolingStrategy => !IsLiquidCoolingBusy && !IsLiquidCoolingPriming && IsLiquidCoolingConnected;

    public bool IsLiquidCoolingAutoConnectEnabled
    {
        get => applicationSettings.AutoConnectLiquidCooling;
        set
        {
            if (value == applicationSettings.AutoConnectLiquidCooling) return;
            if (!TrySaveSettings(applicationSettings with { AutoConnectLiquidCooling = value })) return;
            if (!value) CancelLiquidCoolingRecovery();
            else if (!liquidCoolingManuallyDisconnected) liquidCoolingStartupAutoConnectSuppressed = false;

            OnPropertyChanged();
            ShowStatus(HomeDrawer.LiquidCooling, value
                ? "已启用水冷自动连接；登录与睡眠唤醒后会尝试连接上次设备。"
                : "已关闭水冷自动连接；仍可在本页手动连接。", PageStatusKind.Done);
        }
    }

    public bool IsLiquidCoolingQuieterStrategy => SelectedLiquidCoolingFanMode == LiquidCoolingFanMode.Quieter;
    public bool IsLiquidCoolingQuietStrategy => SelectedLiquidCoolingFanMode == LiquidCoolingFanMode.Quiet;
    public bool IsLiquidCoolingBalancedStrategy => SelectedLiquidCoolingFanMode == LiquidCoolingFanMode.Balanced;
    public bool IsLiquidCoolingMaximumStrategy => SelectedLiquidCoolingFanMode == LiquidCoolingFanMode.Maximum;
    public bool IsLiquidCoolingSmartStrategy => SelectedLiquidCoolingFanMode == LiquidCoolingFanMode.Auto;

    public BatteryProtectionMode SelectedBatteryProtectionMode
    {
        get => selectedBatteryProtectionMode;
        set
        {
            if (selectedBatteryProtectionMode == value) return;
            selectedBatteryProtectionMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBatteryLongLifeMode));
            OnPropertyChanged(nameof(IsBatteryBalancedMode));
            OnPropertyChanged(nameof(IsBatteryWorkstationMode));
        }
    }

    public bool IsBatteryLongLifeMode => SelectedBatteryProtectionMode == BatteryProtectionMode.Performance;
    public bool IsBatteryBalancedMode => SelectedBatteryProtectionMode == BatteryProtectionMode.Balanced;
    public bool IsBatteryWorkstationMode => SelectedBatteryProtectionMode == BatteryProtectionMode.Healthy;

    public int? BatteryPercent
    {
        get => batteryPercent;
        private set { if (batteryPercent == value) return; batteryPercent = value; OnPropertyChanged(); }
    }

    public bool IsUsbChargingWhileOffEnabled
    {
        get => isUsbChargingWhileOffEnabled;
        private set { if (isUsbChargingWhileOffEnabled == value) return; isUsbChargingWhileOffEnabled = value; OnPropertyChanged(); }
    }

    public bool SupportsAcAutoBoot
    {
        get => supportsAcAutoBoot;
        private set { if (supportsAcAutoBoot == value) return; supportsAcAutoBoot = value; OnPropertyChanged(); }
    }

    public bool IsAcAutoBootEnabled
    {
        get => isAcAutoBootEnabled;
        private set { if (isAcAutoBootEnabled == value) return; isAcAutoBootEnabled = value; OnPropertyChanged(); }
    }

    public bool IsHighPerformancePowerModeEnabled
    {
        get => isHighPerformancePowerModeEnabled;
        private set { if (isHighPerformancePowerModeEnabled == value) return; isHighPerformancePowerModeEnabled = value; OnPropertyChanged(); }
    }

    public bool IsDeepSleepEnabled
    {
        get => isDeepSleepEnabled;
        private set { if (isDeepSleepEnabled == value) return; isDeepSleepEnabled = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<int> DeepSleepMinuteOptions { get; } = [15, 30, 60, 120];

    public int SelectedDeepSleepMinutes
    {
        get => selectedDeepSleepMinutes;
        set { if (selectedDeepSleepMinutes == value) return; selectedDeepSleepMinutes = value; OnPropertyChanged(); }
    }

    public int BatteryChargeLimitPercent
    {
        get => batteryChargeLimitPercent;
        set { if (batteryChargeLimitPercent == value) return; batteryChargeLimitPercent = value; OnPropertyChanged(); }
    }

    public bool SupportsBatteryChargeLimit
    {
        get => supportsBatteryChargeLimit;
        private set { if (supportsBatteryChargeLimit == value) return; supportsBatteryChargeLimit = value; OnPropertyChanged(); }
    }

    public bool SupportsUsbChargingWhileOff { get; private set; }
    public bool SupportsHighPerformancePowerMode { get; private set; }
    public bool SupportsDeepSleep { get; private set; }
    public bool SupportsAnyPowerSetting => SupportsUsbChargingWhileOff || SupportsAcAutoBoot || SupportsHighPerformancePowerMode || SupportsDeepSleep;

    public DisplayColorMode SelectedDisplayColorMode
    {
        get => selectedDisplayColorMode;
        set
        {
            if (selectedDisplayColorMode == value) return;
            selectedDisplayColorMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDisplayColorDefault));
            OnPropertyChanged(nameof(IsDisplayColorSrgb));
            OnPropertyChanged(nameof(IsDisplayColorP3));
            OnPropertyChanged(nameof(IsDisplayColorAdobeRgb));
        }
    }

    public bool IsDisplayColorDefault => SelectedDisplayColorMode is DisplayColorMode.Default;
    public bool IsDisplayColorSrgb => SelectedDisplayColorMode is DisplayColorMode.Srgb;
    public bool IsDisplayColorP3 => SelectedDisplayColorMode is DisplayColorMode.P3;
    public bool IsDisplayColorAdobeRgb => SelectedDisplayColorMode is DisplayColorMode.AdobeRgb;

    public bool IsDisplayColorManagementEnabled
    {
        get => isDisplayColorManagementEnabled;
        private set { if (isDisplayColorManagementEnabled == value) return; isDisplayColorManagementEnabled = value; OnPropertyChanged(); }
    }

    public bool SupportsDisplayColorManagement
    {
        get => supportsDisplayColorManagement;
        private set
        {
            if (supportsDisplayColorManagement == value) return;
            supportsDisplayColorManagement = value;
            OnPropertyChanged();
        }
    }

    public bool IsMiniLedLocalDimmingEnabled
    {
        get => isMiniLedLocalDimmingEnabled;
        private set { if (isMiniLedLocalDimmingEnabled == value) return; isMiniLedLocalDimmingEnabled = value; OnPropertyChanged(); }
    }

    public bool SupportsMiniLedLocalDimming
    {
        get => supportsMiniLedLocalDimming;
        private set
        {
            if (supportsMiniLedLocalDimming == value) return;
            supportsMiniLedLocalDimming = value;
            OnPropertyChanged();
        }
    }

    public bool SupportsDisplayRefreshRate => DisplayRefreshRates.Count > 0;

    public string DisplayName
    {
        get => displayName;
        private set { if (displayName == value) return; displayName = value; OnPropertyChanged(); }
    }

    public string DisplayResolutionText
    {
        get => displayResolutionText;
        private set { if (displayResolutionText == value) return; displayResolutionText = value; OnPropertyChanged(); NotifyPageHeaderIfOpen(HomeDrawer.DisplayColor); }
    }

    public int CurrentDisplayRefreshRateHz
    {
        get => currentDisplayRefreshRateHz;
        private set
        {
            if (currentDisplayRefreshRateHz == value) return;
            currentDisplayRefreshRateHz = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentDisplayRefreshRateText));
            OnPropertyChanged(nameof(HomeDisplayState));
            NotifyPageHeaderIfOpen(HomeDrawer.DisplayColor);
        }
    }

    public string CurrentDisplayRefreshRateText => CurrentDisplayRefreshRateHz > 0
        ? $"{CurrentDisplayRefreshRateHz} Hz"
        : "状态未知";

    public int SelectedDisplayRefreshRateHz
    {
        get => selectedDisplayRefreshRateHz;
        set
        {
            if (selectedDisplayRefreshRateHz == value) return;
            selectedDisplayRefreshRateHz = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyDisplayRefreshRate));
        }
    }

    public bool IsDisplayBusy
    {
        get => isDisplayBusy;
        private set
        {
            if (isDisplayBusy == value) return;
            isDisplayBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyDisplayRefreshRate));
            OnPropertyChanged(nameof(CanChangeDisplayRefreshRate));
        }
    }

    public bool CanApplyDisplayRefreshRate => !IsDisplayBusy && displayController is not null &&
        DisplayRefreshRates.Contains(SelectedDisplayRefreshRateHz);

    public bool CanChangeDisplayRefreshRate => !IsDisplayBusy && displayController is not null;

    public bool IsAutomaticRefreshRateEnabled => applicationSettings.AutomaticRefreshRate;

    public int PreferredAcRefreshRateHz => applicationSettings.PreferredAcRefreshRateHz;

    public bool StartWithWindows
    {
        get => applicationSettings.StartWithWindows;
        set
        {
            if (value == applicationSettings.StartWithWindows)
            {
                return;
            }

            StartupRegistrationState? previous = null;
            var registrationCompleted = false;
            var stage = "读取启动项原配置";
            try
            {
                previous = startupRegistration.CaptureState();
                stage = "写入启动项";
                startupRegistration.SetEnabled(value);
                registrationCompleted = true;
                stage = "确认启动项";
                if (startupRegistration.IsEnabled() != value)
                    throw new InvalidOperationException("启动项写入后未确认目标状态");
                stage = "保存本地设置";
                var updated = applicationSettings with { StartWithWindows = value };
                settingsStore.Save(updated);
                applicationSettings = updated;
                OnPropertyChanged();
                StatusMessage = value ? "已启用随 Windows 启动" : "已关闭随 Windows 启动";
                TraceControl("startup", $"set enabled={value} confirmed and saved");
            }
            catch (Exception exception)
            {
                TraceControl("startup", $"{stage} failed requested={value} error={exception}");
                var recovery = "";
                // SetEnabled owns rollback of a partially failed registration. Once it
                // succeeds, later confirmation/persistence failures restore the full
                // original task and legacy values, not a new inverse registration.
                if (registrationCompleted && previous is not null)
                {
                    try
                    {
                        startupRegistration.RestoreState(previous);
                        recovery = " · 已恢复原启动项配置";
                    }
                    catch (Exception restoreException)
                    {
                        recovery = " · 原启动项配置恢复失败";
                        TraceControl("startup", $"restore failed error={restoreException}");
                    }
                }
                string actualState;
                try
                {
                    var actual = startupRegistration.IsEnabled();
                    applicationSettings = applicationSettings with { StartWithWindows = actual };
                    OnPropertyChanged();
                    actualState = actual ? "当前已启用" : "当前未启用";
                    TraceControl("startup", $"after failure actual-enabled={actual}");
                }
                catch (Exception readException)
                {
                    actualState = "当前启动项状态无法确认";
                    TraceControl("startup", $"after failure read failed error={readException}");
                }
                StatusMessage = $"{stage}失败 · {exception.GetBaseException().Message}{recovery} · {actualState}";
            }
        }
    }

    public bool AlwaysOnTop
    {
        get => applicationSettings.AlwaysOnTop;
        set
        {
            if (value == applicationSettings.AlwaysOnTop)
            {
                return;
            }

            if (TrySaveSettings(applicationSettings with { AlwaysOnTop = value }))
            {
                OnPropertyChanged();
            }
        }
    }

    public bool RememberWindowPosition
    {
        get => applicationSettings.RememberWindowPosition;
        set
        {
            if (value == applicationSettings.RememberWindowPosition)
            {
                return;
            }

            if (TrySaveSettings(applicationSettings with { RememberWindowPosition = value }))
            {
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<int> WindowScaleOptions => WindowScaleGeometry.Options;

    public int WindowScalePercent
    {
        get => applicationSettings.WindowScalePercent;
        set
        {
            if (!WindowScaleOptions.Contains(value) || value == WindowScalePercent) return;
            if (TrySaveSettings(applicationSettings with { WindowScalePercent = value }))
                OnPropertyChanged();
        }
    }

    public double? SavedWindowLeft => applicationSettings.WindowLeft;

    public double? SavedWindowTop => applicationSettings.WindowTop;

    public HomeDrawer ActiveDrawer
    {
        get => activeDrawer;
        private set
        {
            if (activeDrawer == value)
            {
                return;
            }

            activeDrawer = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDrawerOpen));
            OnPropertyChanged(nameof(DrawerTitle));
            NotifyPageHeader();
        }
    }

    public bool IsDrawerOpen => ActiveDrawer is not HomeDrawer.None;

    public ExperimentalControlsViewModel Experiments { get; }

    public PerformanceMonitorPanelViewModel Monitor { get; } = new();

    /// <summary>The part of the performance page that keeps programs on chosen cores.</summary>
    public ProcessCorePanelViewModel ProcessCores { get; } = new();

    public void OpenPerformanceMonitor() => ActiveDrawer = HomeDrawer.PerformanceMonitor;

    private async Task<bool> PauseDynamicForManualControlAsync(CancellationToken cancellationToken = default)
    {
        var prepared = await Experiments.PauseForManualControlAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (prepared) return true;
        StatusMessage = ManualControlBlockedMessage;
        return false;
    }

    private string ManualControlBlockedMessage => Experiments.Charge.RecoveryPending
        ? $"性能调整未执行：限充恢复未完成。{Experiments.Charge.StatusText}"
        : Experiments.Charge.IsBusy
            ? "性能调整未执行：限充正在切换或恢复，请等待完成后再调整。"
            : "动态频率恢复未完成，请在更多方案中重试恢复后再调整。";

    public void OpenMoreProfiles() => ActiveDrawer = HomeDrawer.MoreProfiles;

    public void OpenAnnouncements() => ActiveDrawer = HomeDrawer.Announcements;

    public IReadOnlyList<int> ShutdownMinuteOptions { get; } = [5, 15, 30, 60, 120];

    public int SelectedShutdownMinutes
    {
        get => selectedShutdownMinutes;
        set
        {
            if (!ShutdownMinuteOptions.Contains(value) || selectedShutdownMinutes == value) return;
            selectedShutdownMinutes = value;
            OnPropertyChanged();
        }
    }

    public bool IsShutdownScheduled
    {
        get => isShutdownScheduled;
        private set
        {
            if (isShutdownScheduled == value) return;
            isShutdownScheduled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeOtherState));
            OnPropertyChanged(nameof(CanScheduleShutdown));
            OnPropertyChanged(nameof(CanCancelShutdown));
        }
    }

    public bool CanScheduleShutdown => shutdownScheduler is not null && !IsShutdownScheduled && !isShutdownBusy;
    public bool CanCancelShutdown => shutdownScheduler is not null && !isShutdownBusy;
    public DateTimeOffset? ShutdownDueAt => shutdownDueAt;
    public string ShutdownDueTimeText => shutdownDueAt?.ToLocalTime().ToString("HH:mm") ?? "--:--";
    public string ShutdownStatusText
    {
        get => shutdownStatusText;
        private set { if (shutdownStatusText == value) return; shutdownStatusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasShutdownStatus)); }
    }

    /// <summary>What the last request did; nothing before the first one.</summary>
    public bool HasShutdownStatus => shutdownStatusText.Length > 0;

    public string ShutdownCountdownText
    {
        get
        {
            if (!IsShutdownScheduled || shutdownDueAt is null) return "未设置";
            var seconds = Math.Max(0, (int)Math.Ceiling((shutdownDueAt.Value - utcNow()).TotalSeconds));
            if (seconds == 0) return "即将关机";
            var duration = TimeSpan.FromSeconds(seconds);
            return duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{duration.Minutes:00}:{duration.Seconds:00}";
        }
    }

    public bool IsFanBoostSupported
    {
        get => isFanBoostSupported;
        private set { if (isFanBoostSupported == value) return; isFanBoostSupported = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanToggleFanBoost)); }
    }

    public bool IsFanBoostEnabled
    {
        get => isFanBoostEnabled;
        private set { if (isFanBoostEnabled == value) return; isFanBoostEnabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(HomeOtherState)); }
    }

    public bool CanToggleFanBoost => fanBoostController is not null && IsFanBoostSupported && !isFanBoostBusy;
    public string FanBoostStatusText
    {
        get => fanBoostStatusText;
        private set { if (fanBoostStatusText == value) return; fanBoostStatusText = value; OnPropertyChanged(); }
    }

    /// <summary>The switch itself says on or off; the line below it is for a machine without it and for failures.</summary>
    public bool HasFanBoostNotice => fanBoostNeedsNotice;

    private bool fanBoostNeedsNotice;

    private void ShowFanBoostStatus(string text, bool notice)
    {
        FanBoostStatusText = text;
        if (fanBoostNeedsNotice == notice) return;
        fanBoostNeedsNotice = notice;
        OnPropertyChanged(nameof(HasFanBoostNotice));
    }

    public async Task OpenOtherAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.Other;
        if (fanBoostController is null)
        {
            ShowFanBoostStatus("当前控制链未提供强冷接口。", notice: true);
            return;
        }

        await RefreshFanBoostAsync(cancellationToken);
    }

    public async Task SetFanBoostAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (fanBoostController is null || isFanBoostBusy) return;
        isFanBoostBusy = true;
        OnPropertyChanged(nameof(CanToggleFanBoost));
        try
        {
            var result = await fanBoostController.SetAsync(enabled, cancellationToken);
            ShowFanBoostStatus(result.Reason, notice: !result.Succeeded);
            await RefreshFanBoostAsync(cancellationToken, keepNotice: !result.Succeeded);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowFanBoostStatus($"强冷切换失败：{exception.Message}", notice: true);
            await RefreshFanBoostAsync(cancellationToken, keepNotice: true);
        }
        finally
        {
            isFanBoostBusy = false;
            OnPropertyChanged(nameof(CanToggleFanBoost));
        }
    }

    public async Task ScheduleShutdownAsync(CancellationToken cancellationToken)
    {
        if (shutdownScheduler is null || isShutdownBusy) return;
        isShutdownBusy = true;
        RefreshShutdownCommands();
        try
        {
            var result = await shutdownScheduler.ScheduleAsync(SelectedShutdownMinutes, cancellationToken);
            ShutdownStatusText = result.Message;
            if (result.Succeeded)
            {
                shutdownDueAt = result.DueAt;
                IsShutdownScheduled = result.IsScheduled;
                OnPropertyChanged(nameof(ShutdownDueAt));
                OnPropertyChanged(nameof(ShutdownDueTimeText));
                OnPropertyChanged(nameof(ShutdownCountdownText));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShutdownStatusText = $"设置定时关机失败：{exception.Message}";
        }
        finally { isShutdownBusy = false; RefreshShutdownCommands(); }
    }

    public async Task CancelShutdownAsync(CancellationToken cancellationToken)
    {
        if (shutdownScheduler is null || isShutdownBusy) return;
        isShutdownBusy = true;
        RefreshShutdownCommands();
        try
        {
            var result = await shutdownScheduler.CancelAsync(cancellationToken);
            ShutdownStatusText = result.Message;
            if (result.Succeeded)
            {
                shutdownDueAt = null;
                IsShutdownScheduled = false;
                OnPropertyChanged(nameof(ShutdownDueAt));
                OnPropertyChanged(nameof(ShutdownDueTimeText));
                OnPropertyChanged(nameof(ShutdownCountdownText));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShutdownStatusText = $"取消定时关机失败：{exception.Message}";
        }
        finally { isShutdownBusy = false; RefreshShutdownCommands(); }
    }

    public void RefreshShutdownCountdown() => OnPropertyChanged(nameof(ShutdownCountdownText));

    // A failed switch keeps its reason on screen; the state read after it still moves the switch.
    private async Task RefreshFanBoostAsync(CancellationToken cancellationToken, bool keepNotice = false)
    {
        if (fanBoostController is null) return;
        try
        {
            var state = await fanBoostController.ReadAsync(cancellationToken);
            IsFanBoostSupported = state.Supported;
            IsFanBoostEnabled = state.Enabled;
            if (!keepNotice)
                ShowFanBoostStatus(state.Supported
                    ? state.Enabled ? "强冷运行中，风扇保持最大转速。" : "强冷已关闭，风扇由当前 OEM 档位管理。"
                    : "当前机型未返回强冷支持状态。", notice: !state.Supported);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            IsFanBoostSupported = false;
            ShowFanBoostStatus($"强冷状态读取失败：{exception.Message}", notice: true);
        }
    }

    private void RefreshShutdownCommands()
    {
        OnPropertyChanged(nameof(CanScheduleShutdown));
        OnPropertyChanged(nameof(CanCancelShutdown));
    }

    public string DrawerTitle => ActiveDrawer switch
    {
        HomeDrawer.PerformanceMonitor => UiCopy.MonitorTitle,
        HomeDrawer.Performance => UiCopy.PerformanceAdjustmentTitle,
        HomeDrawer.Fan => UiCopy.FanAdjustmentTitle,
        HomeDrawer.GpuOutput => UiCopy.GpuOutputTitle,
        HomeDrawer.Lighting => UiCopy.LightingTitle,
        HomeDrawer.LiquidCooling => UiCopy.LiquidCoolingTitle,
        HomeDrawer.Keyboard => UiCopy.KeyboardTitle,
        HomeDrawer.Battery => UiCopy.BatteryTitle,
        HomeDrawer.DisplayColor => UiCopy.DisplayTitle,
        HomeDrawer.Other => UiCopy.OtherTitle,
        HomeDrawer.MoreProfiles => UiCopy.MoreProfilesTitle,
        HomeDrawer.Announcements => Announcements.Title,
        _ => UiCopy.SettingsTitle
    };

    public GpuOutputMode SelectedGpuOutputMode
    {
        get => selectedGpuOutputMode;
        set
        {
            if (selectedGpuOutputMode == value) return;
            selectedGpuOutputMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGpuOutputApplyEnabled));
        }
    }

    public bool SupportsHybridGpuMode => gpuOutputState?.Capabilities.SupportsHybrid == true;
    public bool SupportsDiscreteGpuMode => gpuOutputState?.Capabilities.SupportsDiscrete == true;
    public bool SupportsIntegratedGpuMode => gpuOutputState?.Capabilities.SupportsIntegrated == true;
    // What each choice on the page says beside its name: in use now, chosen but waiting for the restart, or nothing.
    // Before the restart Windows only tells whether the panel is on the discrete GPU, so only that one is certain.
    public string HybridGpuModeTag => GpuModeTag(GpuOutputMode.Hybrid);
    public string DiscreteGpuModeTag => GpuModeTag(GpuOutputMode.Discrete);
    public string IntegratedGpuModeTag => GpuModeTag(GpuOutputMode.Integrated);

    private string GpuModeTag(GpuOutputMode mode) => gpuOutputState switch
    {
        { IsPendingRestart: true } state when state.Mode == mode => "重启后生效",
        { IsPendingRestart: true, PanelOnDiscreteGpu: true } when mode == GpuOutputMode.Discrete => "正在使用",
        { IsPendingRestart: false } state when state.Mode == mode => "正在使用",
        _ => ""
    };
    public bool IsGpuOutputApplyEnabled => gpuOutputModeController is not null && gpuOutputState is not null &&
        gpuOutputState.Capabilities.Supports(SelectedGpuOutputMode) &&
        gpuOutputState.Mode != SelectedGpuOutputMode && !isApplyingGpuOutputMode;

    public TurboStrategy SelectedTurboStrategy
    {
        get => selectedTurboStrategy;
        private set
        {
            if (selectedTurboStrategy == value)
            {
                return;
            }

            selectedTurboStrategy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Tradeoff));
            OnPropertyChanged(nameof(CurrentFanProfileLabel));
            OnPropertyChanged(nameof(DrawerSubtitle));
            RefreshPerformanceProperties();
        }
    }

    public PerformanceTradeoff Tradeoff =>
        PerformanceTradeoffCatalog.Get(SelectedProfileId, SelectedTurboStrategy);

    public bool IsTradeoffVisible => SelectedProfileId != "custom";

    private bool isBasicTurboActive;

    /// <summary>The hardware reports Turbo with neither strategy on; show neither as selected.</summary>
    public bool IsBasicTurboActive => isBasicTurboActive;

    public string CurrentFanProfileLabel => SelectedProfileId switch
    {
        "office" => $"当前：{OfficeModeTitle}",
        "balanced" => $"当前：{BalancedModeTitle}",
        "turbo" when !ShowTurboStrategies || IsBasicTurboActive => "当前：狂暴模式",
        "turbo" => SelectedTurboStrategy is TurboStrategy.HighEfficiency
            ? "当前：狂暴模式 · 高能"
            : "当前：狂暴模式 · 静音",
        "custom" => "当前：自定义模式",
        _ => "当前：未知模式"
    };

    /// <summary>The current mode's color and its soft background, the same as on its card on the home page.</summary>
    public string FanAccentColor => AppTheme.ColorOf(ModeColorKey("Line") ?? "MutedBrush", SelectedUiThemeCode);

    public string FanAccentSurfaceColor => AppTheme.ColorOf(ModeColorKey("Card") ?? "ControlSurfaceBrush", SelectedUiThemeCode);

    private string? ModeColorKey(string part) => SelectedProfileId switch
    {
        "office" => $"Office{part}Brush",
        "balanced" => $"Balanced{part}Brush",
        "turbo" => $"Turbo{part}Brush",
        "custom" => $"Custom{part}Brush",
        _ => null
    };

    private void NotifyModeColors()
    {
        OnPropertyChanged(nameof(FanAccentColor));
        OnPropertyChanged(nameof(FanAccentSurfaceColor));
        OnPropertyChanged(nameof(PerformanceAccentColor));
        OnPropertyChanged(nameof(PerformanceAccentSurfaceColor));
    }

    public string PerformanceAccentColor => FanAccentColor;

    public string PerformanceAccentSurfaceColor => FanAccentSurfaceColor;

    public int SelectedCustomProfileIndex => selectedCustomProfileIndex;
    public PlatformModeSelection ActivePlatformSelection => CurrentPlatformSelection();
    public PlatformModeSelection? ConfirmedPlatformSelection => confirmedPlatformSelection;

    public int SelectedPl1Watts
    {
        get => GetCurrentPowerDraft().Pl1Watts;
        set
        {
            var draft = GetCurrentPowerDraft();
            var clamped = Math.Clamp(value, 5, draft.Pl2Watts);
            if (draft.Pl1Watts == clamped) return;
            draft.Pl1Watts = clamped;
            placeholderPl1.Remove(CurrentPowerLimitKey);
            NotePerformanceEdit();
            RefreshPerformanceProperties();
        }
    }

    public int SelectedPl2Watts
    {
        get => GetCurrentPowerDraft().Pl2Watts;
        set
        {
            var draft = GetCurrentPowerDraft();
            var clamped = Math.Clamp(value, draft.Pl1Watts, 250);
            if (draft.Pl2Watts == clamped) return;
            draft.Pl2Watts = clamped;
            placeholderPl2.Remove(CurrentPowerLimitKey);
            NotePerformanceEdit();
            RefreshPerformanceProperties();
        }
    }

    // Changes made through the PL and frequency editors and sliders, and the profile the last one went to. Values
    // the app shows by itself (a live read, another profile) never count: the window tells an edit from a refresh.
    private long performanceEdits;
    private string? lastPerformanceEditKey;

    public long PerformanceEditCount => performanceEdits;

    /// <summary>Whether a value of the profile now on screen was changed since <paramref name="editCount"/>.</summary>
    public bool HasPerformanceEditSince(long editCount) =>
        performanceEdits != editCount && lastPerformanceEditKey == CurrentPowerLimitKey;

    private void NotePerformanceEdit()
    {
        performanceEdits++;
        lastPerformanceEditKey = CurrentPowerLimitKey;
    }

    public bool IsPerformanceDraftValid =>
        SelectedPl1Watts is >= 5 and <= 250 &&
        SelectedPl2Watts is >= 5 and <= 250 &&
        SelectedPl1Watts <= SelectedPl2Watts;

    public IReadOnlyList<ProcessorBoostModeOption> ProcessorBoostModes { get; } =
    [
        new(ProcessorBoostMode.Disabled, "Disabled"),
        new(ProcessorBoostMode.Enabled, "Enabled"),
        new(ProcessorBoostMode.Aggressive, "Aggressive"),
        new(ProcessorBoostMode.EfficientEnabled, "Efficient Enabled"),
        new(ProcessorBoostMode.EfficientAggressive, "Efficient Aggressive"),
        new(ProcessorBoostMode.AggressiveAtGuaranteed, "Aggressive At Guaranteed"),
        new(ProcessorBoostMode.EfficientAggressiveAtGuaranteed, "Efficient Aggressive At Guaranteed")
    ];

    public ProcessorBoostMode SelectedProcessorBoostMode
    {
        get => boostDraftsByProfile.TryGetValue(CurrentPowerLimitKey, out var mode)
            ? mode
            : selectedProcessorBoostMode;
        set
        {
            if (SelectedProcessorBoostMode == value) return;
            selectedProcessorBoostMode = value;
            boostDraftsByProfile[CurrentPowerLimitKey] = value;
            OnPropertyChanged();
        }
    }

    public bool IsPerformanceApplyEnabled =>
        cpuPolicyController is not null &&
        boostController is not null &&
        (!CanEditPowerLimits || IsPerformanceDraftValid) &&
        !isApplyingPerformancePolicy && !isApplyingPlatformMode;

    public string PerformanceReadbackText
    {
        get
        {
            if (livePerformanceReadbackText is not null)
            {
                return livePerformanceReadbackText;
            }

            var readback = GetCurrentPowerDraft().Readback;
            if (readback is null)
            {
                return "OEM 功耗档案暂未读取 · 当前仅保留本地草稿";
            }

            var pl1 = readback.Pl1Enabled ? "启用" : "未启用";
            var pl2 = readback.Pl2Enabled ? "启用" : "未启用";
            return SelectedProfileId == "custom"
                ? $"GCU 配置回读 · {readback.SourceName} · PL1 {readback.Pl1Watts} W（{pl1}） · PL2 {readback.Pl2Watts} W（{pl2}）"
                : $"OEM 固件预设 · GCU 配置回显 PL1 {readback.Pl1Watts} W（{pl1}） / PL2 {readback.Pl2Watts} W（{pl2}）· 非实际硬件 PL";
        }
    }

    public string PerformanceValidationText => IsPerformanceDraftValid
        ? "本地草稿有效 · PL1 不高于 PL2"
        : "数值无效 · 请检查 5–250 W 范围与 PL1 / PL2 顺序";

    public const int MinimumFrequencyCapMhz = 1000;
    public const int MaximumFrequencyCapMhz = 6000;
    /// <summary>The slider's extra notch right of 6000: "不限". A place on screen only; settings never hold it.</summary>
    public const int UnlimitedFrequencyPosition = 6100;
    // The only first-use value. Office shows it; only the user's own switch puts it into effect.
    private const int OfficeFirstUseFrequencyMhz = 4500;

    /// <summary>One profile's frequency cap as the user left it. The numbers stay while the cap is off.</summary>
    /// <param name="Configured">The cap was switched on or off in this profile at least once.</param>
    /// <param name="PerformanceMhz">The cap, or the P-core cap with separate caps: 1000–6000 MHz, or null for "不限".</param>
    /// <param name="Separate">Separate P- and E-core caps. They need a P-core value.</param>
    /// <param name="EfficiencyMhz">The E-core cap last chosen; null before separate caps were first used.</param>
    private sealed record FrequencyDraft(
        bool Configured, bool Enabled, int? PerformanceMhz, bool Separate, int? EfficiencyMhz);

    // Office starts from a visible 4500; every other profile starts at "不限", so turning its cap on caps nothing.
    private static FrequencyDraft FirstUseFrequencyDraft(string key) => new(false, false,
        string.Equals(key, "office:1", StringComparison.OrdinalIgnoreCase) ? OfficeFirstUseFrequencyMhz : null,
        false, null);

    private FrequencyDraft FrequencyDraftFor(string key) =>
        frequencyDrafts.TryGetValue(key, out var draft) ? draft : FirstUseFrequencyDraft(key);

    private void UpdateCurrentFrequencyDraft(Func<FrequencyDraft, FrequencyDraft> change) =>
        frequencyDrafts[CurrentPowerLimitKey] = change(FrequencyDraftFor(CurrentPowerLimitKey));

    public bool IsProcessorFrequencyLimitEnabled
    {
        get => isProcessorFrequencyLimitEnabled;
        set
        {
            if (isProcessorFrequencyLimitEnabled == value) return;
            isProcessorFrequencyLimitEnabled = value;
            // The profile keeps its numbers and its separate-caps choice either way.
            UpdateCurrentFrequencyDraft(draft => draft with { Configured = true, Enabled = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanToggleSeparateCoreFrequencyLimits));
        }
    }

    /// <summary>
    /// The cap for all cores, or for the P-cores when <see cref="IsSeparateCoreFrequencyLimitEnabled"/>: 1000–6000
    /// MHz, or <see cref="UnlimitedFrequencyPosition"/> for "不限", which only one cap for every core offers.
    /// </summary>
    public int SelectedMaximumProcessorFrequencyMhz
    {
        get => selectedMaximumProcessorFrequencyMhz ?? UnlimitedFrequencyPosition;
        set => SetProcessorFrequencyCap(value >= UnlimitedFrequencyPosition && !isSeparateCoreFrequencyLimitEnabled
            ? null
            : Math.Clamp(value, MinimumFrequencyCapMhz, MaximumFrequencyCapMhz));
    }

    /// <summary>The editor beside the slider: a number of MHz, or "不限".</summary>
    public string ProcessorFrequencyLimitEditorText
    {
        get => selectedMaximumProcessorFrequencyMhz is { } cap
            ? cap.ToString(CultureInfo.InvariantCulture)
            : UiTextCatalog.Translate("不限", SelectedUiLanguageCode);
        set
        {
            var text = value?.Trim() ?? "";
            // 0 is Windows' own "no limit". Typed, it must never turn into a cap at the 1000 MHz floor.
            var unlimited = text == "0" || text == "不限" ||
                string.Equals(text, UiTextCatalog.Translate("不限", SelectedUiLanguageCode), StringComparison.OrdinalIgnoreCase);
            if (unlimited && !isSeparateCoreFrequencyLimitEnabled) SetProcessorFrequencyCap(null);
            else if (!unlimited && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mhz))
                SetProcessorFrequencyCap(Math.Clamp(mhz, MinimumFrequencyCapMhz, MaximumFrequencyCapMhz));
            // Anything else keeps the value, shown again.
            OnPropertyChanged();
        }
    }

    // "不限" needs no unit after it.
    public string ProcessorFrequencyLimitUnitText => selectedMaximumProcessorFrequencyMhz is null ? "" : "MHz";

    /// <summary>The slider reaches the "不限" notch only while one cap covers every core.</summary>
    public int ProcessorFrequencySliderMaximum =>
        isSeparateCoreFrequencyLimitEnabled ? MaximumFrequencyCapMhz : UnlimitedFrequencyPosition;

    private void SetProcessorFrequencyCap(int? cap)
    {
        if (selectedMaximumProcessorFrequencyMhz == cap) return;
        selectedMaximumProcessorFrequencyMhz = cap;
        NotePerformanceEdit();
        // "不限" is one cap for every core; the E-core value stays for later.
        UpdateCurrentFrequencyDraft(draft => draft with { PerformanceMhz = cap, Separate = cap is not null && draft.Separate });
        NotifyProcessorFrequencyCap();
    }

    private void NotifyProcessorFrequencyCap()
    {
        OnPropertyChanged(nameof(SelectedMaximumProcessorFrequencyMhz));
        OnPropertyChanged(nameof(ProcessorFrequencyLimitEditorText));
        OnPropertyChanged(nameof(ProcessorFrequencyLimitUnitText));
        OnPropertyChanged(nameof(CanToggleSeparateCoreFrequencyLimits));
    }

    /// <summary>The E-core cap; only used when <see cref="IsSeparateCoreFrequencyLimitEnabled"/>.</summary>
    public int SelectedMaximumEfficiencyCoreFrequencyMhz
    {
        get => selectedMaximumEfficiencyCoreFrequencyMhz;
        set
        {
            var clamped = Math.Clamp(value, MinimumFrequencyCapMhz, MaximumFrequencyCapMhz);
            if (selectedMaximumEfficiencyCoreFrequencyMhz == clamped) return;
            selectedMaximumEfficiencyCoreFrequencyMhz = clamped;
            NotePerformanceEdit();
            if (isSeparateCoreFrequencyLimitEnabled)
                UpdateCurrentFrequencyDraft(draft => draft with { EfficiencyMhz = clamped });
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Windows reports P-cores and E-cores, so the user may give each type its own cap.
    /// Otherwise, or when the core types could not be read, one cap covers every core.
    /// </summary>
    public bool CanSeparateCoreFrequencyLimits => processorCoreClasses?.CanLimitSeparately == true;

    /// <summary>Separate caps need a P-core value: "不限" is offered only as one cap for every core.</summary>
    public bool CanToggleSeparateCoreFrequencyLimits =>
        IsProcessorFrequencyLimitEnabled && selectedMaximumProcessorFrequencyMhz is not null;

    /// <summary>
    /// Off by default: one cap covers every core, as before V1.0.8. Kept per profile, with its E-core value,
    /// also while the cap or this choice is off.
    /// </summary>
    public bool IsSeparateCoreFrequencyLimitEnabled
    {
        get => isSeparateCoreFrequencyLimitEnabled;
        set
        {
            var enabled = value && CanSeparateCoreFrequencyLimits && selectedMaximumProcessorFrequencyMhz is not null;
            if (isSeparateCoreFrequencyLimitEnabled == enabled) return;
            isSeparateCoreFrequencyLimitEnabled = enabled;
            if (enabled)
            {
                // The profile's own E-core value comes back. The first time it starts from the current cap, so
                // turning this on changes nothing until a slider moves.
                selectedMaximumEfficiencyCoreFrequencyMhz = FrequencyDraftFor(CurrentPowerLimitKey).EfficiencyMhz
                    ?? selectedMaximumProcessorFrequencyMhz!.Value;
                OnPropertyChanged(nameof(SelectedMaximumEfficiencyCoreFrequencyMhz));
            }
            UpdateCurrentFrequencyDraft(draft => draft with
            {
                Separate = enabled,
                EfficiencyMhz = enabled ? selectedMaximumEfficiencyCoreFrequencyMhz : draft.EfficiencyMhz
            });
            OnPropertyChanged();
            // The P-core value is a cap here, so the notch can come and go without moving the slider.
            OnPropertyChanged(nameof(ProcessorFrequencySliderMaximum));
        }
    }

    /// <summary>
    /// Switched on at "不限": that sets no cap, so nothing is written and the Windows value stays as it is.
    /// Only the choice is saved. False when there is something to apply.
    /// </summary>
    public bool SaveFrequencyLimitWithoutWriting()
    {
        if (!IsProcessorFrequencyLimitEnabled || selectedMaximumProcessorFrequencyMhz is not null) return false;
        // A failed save changes nothing here either: there is still nothing to write. The switch stays on for now.
        StatusMessage = SaveFrequencyChoice(CurrentPowerLimitKey)
            ? "已打开频率限制，当前为“不限”，未写入任何设置；选择数值后才会生效。"
            : "已打开频率限制，当前为“不限”，未写入任何设置；但设置保存失败，重启后不会保留。";
        return true;
    }

    public string ProcessorFrequencyLimitStatusText
    {
        get => processorFrequencyLimitStatusText;
        private set
        {
            if (processorFrequencyLimitStatusText == value) return;
            processorFrequencyLimitStatusText = value;
            OnPropertyChanged();
        }
    }

    private const string FrequencyReadbackUpdatingText = "频率回读 · 正在更新";
    private const string FrequencyReadbackUnconfirmedText = "频率回读 · 未确认";

    private void ShowFrequencyReadback(ProcessorFrequencyLimitPolicy frequency)
    {
        frequencyReadbackOwed = false;
        frequencyReadbackShown = true;
        ProcessorFrequencyLimitStatusText = FormatFrequencyReadback(frequency);
    }

    /// <summary>
    /// A switch changed the profile on screen: the value shown belongs to the one before. Before any value was
    /// read, the start-up placeholder stays.
    /// </summary>
    private void OweFrequencyReadback()
    {
        if (frequencyLimitController is null || !frequencyReadbackShown) return;
        frequencyReadbackOwed = true;
        ProcessorFrequencyLimitStatusText = FrequencyReadbackUpdatingText;
    }

    // A check that ended without a read for the profile now on screen.
    private void ShowFrequencyReadbackUnconfirmedIfOwed()
    {
        if (!frequencyReadbackOwed) return;
        frequencyReadbackOwed = false;
        ProcessorFrequencyLimitStatusText = FrequencyReadbackUnconfirmedText;
    }

    /// <summary>
    /// After a switch or a check that read nothing for the profile now on screen: one plain read, or unconfirmed.
    /// It only reads. A check still pending reads for itself.
    /// </summary>
    private async Task SettleFrequencyReadbackAsync()
    {
        if (!frequencyReadbackOwed || frequencyLimitController is null || isShuttingDown ||
            pendingFrequencyObservation is not null) return;
        var key = CurrentPowerLimitKey;
        try
        {
            var frequency = await frequencyLimitController.ReadAsync(CancellationToken.None);
            if (frequencyReadbackOwed && key == CurrentPowerLimitKey) ShowFrequencyReadback(frequency);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!frequencyReadbackOwed || key != CurrentPowerLimitKey) return;
            frequencyReadbackOwed = false;
            ProcessorFrequencyLimitStatusText = FrequencyReadbackUnconfirmedText;
        }
    }

    public bool CanApplyCustomPerformance => CanEditAdvancedPerformance;

    public bool CanEditAdvancedPerformance =>
        IsCustomProfileSelected && customPerformanceController is not null && !isApplyingCustomPerformance &&
        !isReadingCustomPerformance && !isApplyingPlatformMode;

    private bool isReadingCustomPerformance;
    private long customPerformanceReadRevision;

    public bool IsCustomProfileSelected => SelectedProfileId == "custom";

    public bool CustomOverclockingEnabled
    {
        get => customOverclockingEnabled;
        set
        {
            if (customOverclockingEnabled == value) return;
            customOverclockingEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEditGpuPower));
            OnPropertyChanged(nameof(CanEditGpuClockOffsets));
        }
    }

    public bool CustomCpuTemperatureWallEnabled
    {
        get => customCpuTemperatureWallEnabled;
        set { if (customCpuTemperatureWallEnabled == value) return; customCpuTemperatureWallEnabled = value; OnPropertyChanged(); }
    }

    public int CustomCpuTemperatureWallC
    {
        get => customCpuTemperatureWallC;
        set { var v = Math.Clamp(value, 70, 105); if (customCpuTemperatureWallC == v) return; customCpuTemperatureWallC = v; OnPropertyChanged(); }
    }

    public int CustomCpuBurstPowerLimitWatts
    {
        get => customCpuBurstPowerLimitWatts;
        set { var v = Math.Clamp(value, 5, 400); if (customCpuBurstPowerLimitWatts == v) return; customCpuBurstPowerLimitWatts = v; OnPropertyChanged(); }
    }

    public bool CustomCpuAdvancedMenuEnabled
    {
        get => customCpuAdvancedMenuEnabled;
        set { if (customCpuAdvancedMenuEnabled == value) return; customCpuAdvancedMenuEnabled = value; OnPropertyChanged(); }
    }

    public int CustomGpuTgpWatts
    {
        get => customGpuTgpWatts;
        set { var v = Math.Clamp(value, 25, 250); if (customGpuTgpWatts == v) return; customGpuTgpWatts = v; OnPropertyChanged(); }
    }

    public bool CustomGpuDynamicBoostEnabled
    {
        get => customGpuDynamicBoostEnabled;
        set { if (customGpuDynamicBoostEnabled == value) return; customGpuDynamicBoostEnabled = value; OnPropertyChanged(); }
    }

    public int CustomGpuDynamicBoostWatts
    {
        get => customGpuDynamicBoostWatts;
        set { var v = Math.Clamp(value, 0, 50); if (customGpuDynamicBoostWatts == v) return; customGpuDynamicBoostWatts = v; OnPropertyChanged(); }
    }

    public int CustomGpuCoreOffsetMhz
    {
        get => customGpuCoreOffsetMhz;
        set { var v = Math.Clamp(value, CustomGpuCoreOffsetMinimum, CustomGpuCoreOffsetMaximum); if (customGpuCoreOffsetMhz == v) return; customGpuCoreOffsetMhz = v; OnPropertyChanged(); }
    }

    public int CustomGpuMemoryOffsetMhz
    {
        get => customGpuMemoryOffsetMhz;
        set { var v = Math.Clamp(value, CustomGpuMemoryOffsetMinimum, CustomGpuMemoryOffsetMaximum); if (customGpuMemoryOffsetMhz == v) return; customGpuMemoryOffsetMhz = v; OnPropertyChanged(); }
    }

    private GpuClockOffsetLimits gpuClockOffsetLimits = GpuClockOffsetLimits.InputBounds;
    private GpuPowerLimits? gpuPowerLimits;
    private bool hasGpuClockOffsetReadback;
    public int CustomGpuCoreOffsetMinimum => gpuClockOffsetLimits.CoreMinimum;
    public int CustomGpuCoreOffsetMaximum => gpuClockOffsetLimits.CoreMaximum;
    public int CustomGpuMemoryOffsetMinimum => gpuClockOffsetLimits.MemoryMinimum;
    public int CustomGpuMemoryOffsetMaximum => gpuClockOffsetLimits.MemoryMaximum;
    public bool CanEditGpuClockOffsets => CanEditAdvancedPerformance && CustomOverclockingEnabled && hasGpuClockOffsetReadback;
    public bool CanEditGpuPower => CanEditAdvancedPerformance && CustomOverclockingEnabled && gpuPowerLimits is not null;
    public int CustomGpuTgpMinimum => gpuPowerLimits is { } limits ? GpuPowerBudgetRange.MinimumTarget(limits) : 25;
    public int CustomGpuTgpMaximum => gpuPowerLimits?.TgpMaximum ?? 250;
    public int CustomGpuDynamicBoostMinimum => gpuPowerLimits?.DynamicBoostMinimum ?? 0;
    public int CustomGpuDynamicBoostMaximum => gpuPowerLimits?.DynamicBoostMaximum ?? 50;
    public string GpuOffsetRangeText => hasGpuClockOffsetReadback
        ? $"可尝试范围：核心 {CustomGpuCoreOffsetMinimum}～{CustomGpuCoreOffsetMaximum} MHz；显存 {CustomGpuMemoryOffsetMinimum}～{CustomGpuMemoryOffsetMaximum} MHz。" +
          (CustomGpuCoreOffsetMinimum >= 0 ? "本机未开放核心负偏移。" : "核心负值须经 OEM 回读确认，部分机型会拒绝。")
        : "偏移范围待读取；负值仅在 OEM 支持时可用。";

    private void ApplyGpuClockOffsetReadback(GpuClockOffsetState? state)
    {
        hasGpuClockOffsetReadback = state is { IsCustomMode: true, Limits: not null };
        gpuClockOffsetLimits = state?.Limits ?? GpuClockOffsetLimits.InputBounds;
        gpuPowerLimits = state is { IsCustomMode: true } ? state.PowerLimits : null;
        OnPropertyChanged(nameof(CustomGpuCoreOffsetMinimum));
        OnPropertyChanged(nameof(CustomGpuCoreOffsetMaximum));
        OnPropertyChanged(nameof(CustomGpuMemoryOffsetMinimum));
        OnPropertyChanged(nameof(CustomGpuMemoryOffsetMaximum));
        OnPropertyChanged(nameof(CanEditGpuClockOffsets));
        OnPropertyChanged(nameof(CanEditGpuPower));
        OnPropertyChanged(nameof(CustomGpuTgpMinimum));
        OnPropertyChanged(nameof(CustomGpuTgpMaximum));
        OnPropertyChanged(nameof(CustomGpuDynamicBoostMinimum));
        OnPropertyChanged(nameof(CustomGpuDynamicBoostMaximum));
        OnPropertyChanged(nameof(GpuOffsetRangeText));
        if (state is not null)
        {
            CustomOverclockingEnabled = state.OverclockingEnabled;
            CustomGpuCoreOffsetMhz = state.Offsets.CoreMhz;
            CustomGpuMemoryOffsetMhz = state.Offsets.MemoryMhz;
        }
    }

    private string gpuPowerStatusText = "";
    public string GpuPowerStatusText
    {
        get => gpuPowerStatusText;
        private set { if (gpuPowerStatusText == value) return; gpuPowerStatusText = value; OnPropertyChanged(); }
    }

    public string SelectedProfileId
    {
        get => selectedProfileId;
        private set
        {
            if (selectedProfileId == value)
            {
                return;
            }

            selectedProfileId = value;
            hasGpuClockOffsetReadback = false;
            gpuPowerLimits = null;
            OnPropertyChanged(nameof(CanEditGpuClockOffsets));
            OnPropertyChanged(nameof(CanEditGpuPower));
            OnPropertyChanged(nameof(GpuOffsetRangeText));
            livePerformanceReadbackText = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Tradeoff));
            OnPropertyChanged(nameof(IsTradeoffVisible));
            OnPropertyChanged(nameof(CurrentFanProfileLabel));
            OnPropertyChanged(nameof(DrawerSubtitle));
            NotifyModeColors();
            OnPropertyChanged(nameof(CanEditOemPowerLimits));
            OnPropertyChanged(nameof(CanEditDirectPowerLimits));
            OnPropertyChanged(nameof(CanEditPowerLimits));
            OnPropertyChanged(nameof(OemPowerLimitAvailabilityReason));
            OnPropertyChanged(nameof(CanApplyCustomPerformance));
            OnPropertyChanged(nameof(CanEditAdvancedPerformance));
            OnPropertyChanged(nameof(IsCustomProfileSelected));
            OnPropertyChanged(nameof(CanEditFanSettings));
            OnPropertyChanged(nameof(IsFanApplyEnabled));
            OnPropertyChanged(nameof(FanEditingAvailabilityText));
            OnPropertyChanged(nameof(FanCurveSurfaceOpacity));
            RefreshPerformanceProperties();
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set
        {
            if (!hasOperationFeedback)
            {
                hasOperationFeedback = true;
                OnPropertyChanged(nameof(HasOperationFeedback));
            }
            if (statusMessage == value)
            {
                return;
            }

            statusMessage = value;
            OnPropertyChanged();
        }
    }

    public string TelemetryStatusMessage => telemetryStatusMessage;
    public bool HasOperationFeedback => hasOperationFeedback;

    private void SetTelemetryStatus(string message)
    {
        if (telemetryStatusMessage != message)
        {
            telemetryStatusMessage = message;
            OnPropertyChanged(nameof(TelemetryStatusMessage));
        }
        // Keep operation feedback until another operation replaces it. Sensor updates
        // have their own display line and must never hide a failed control request.
        if (!hasOperationFeedback && statusMessage != message)
        {
            statusMessage = message;
            OnPropertyChanged(nameof(StatusMessage));
        }
    }

    public void SelectProfile(string profileId)
    {
        if (ShowProfile(profileId)) StatusMessage = "界面预览已切换 · 未向硬件发送指令";
    }

    private bool ShowProfile(string profileId)
    {
        if (!Profiles.Any(profile => profile.Id == profileId)) return false;
        SelectedProfileId = profileId;
        SwitchFanDraftForCurrentProfile();
        RefreshFanPoints();
        SwitchFrequencyDraftForCurrentProfile();
        return true;
    }

    private void InvalidateGpuRangesForProfileChange()
    {
        hasGpuClockOffsetReadback = false;
        gpuPowerLimits = null;
        GpuPowerStatusText = "";
        OnPropertyChanged(nameof(CanEditGpuClockOffsets));
        OnPropertyChanged(nameof(CanEditGpuPower));
        OnPropertyChanged(nameof(CustomGpuTgpMinimum));
        OnPropertyChanged(nameof(CustomGpuTgpMaximum));
        OnPropertyChanged(nameof(CustomGpuDynamicBoostMinimum));
        OnPropertyChanged(nameof(CustomGpuDynamicBoostMaximum));
        OnPropertyChanged(nameof(GpuOffsetRangeText));
    }

    public void ApplyTelemetry(HardwareTelemetrySnapshot snapshot)
    {
        RefreshAmdCurveReadinessIfSettingsOpen();
        var oem = Volatile.Read(ref oemCpuTemperature);
        double? freshOemTemperature = oem is not null &&
            snapshot.CapturedAt - oem.At <= TelemetryMaximumAge ? oem.Celsius : null;
        var cpuTelemetry = snapshot.Devices.FirstOrDefault(device => device.Kind is DeviceKind.Cpu);
        // Sensors first, then the OEM service, then the firmware's thermal zone.
        var cpuPackageTemperature = cpuTelemetry?.TemperatureC;
        if (cpuPackageTemperature is not { } packageTemperature ||
            !double.IsFinite(packageTemperature) ||
            packageTemperature <= 0)
        {
            cpuPackageTemperature = freshOemTemperature ?? cpuTelemetry?.ZoneTemperatureC;
        }

        foreach (var telemetry in snapshot.Devices)
        {
            var matchIndex = FindTelemetryDeviceIndex(telemetry);
            if (matchIndex < 0)
            {
                continue;
            }

            var device = Devices[matchIndex];
            deviceSampleTimes[(device.Kind, device.Model)] = snapshot.CapturedAt;
            var formatted = TelemetryFormatter.Format(telemetry);
            // The row's kind comes from the PCI facts; the sensor library's guess only helps find the row.
            var sharesCpuPackageTemperature = device.Kind is DeviceKind.IntegratedGpu &&
                                               telemetry.TemperatureC is null &&
                                               cpuPackageTemperature is { };
            var defaultDetails = device.Details;
            foreach (var original in Dashboard.Devices)
            {
                if (original.Kind == device.Kind &&
                    string.Equals(original.Model, device.Model, StringComparison.OrdinalIgnoreCase))
                {
                    defaultDetails = original.Details;
                    break;
                }
            }
            var dedicatedMemoryDetails = device.Kind is DeviceKind.DiscreteGpu or DeviceKind.UnknownGpu
                ? FormatDedicatedMemory(telemetry.DedicatedMemoryMegabytes)
                : null;
            var temperature = sharesCpuPackageTemperature
                ? FormatTemperature(cpuPackageTemperature!.Value)
                : telemetry.Kind is DeviceKind.Cpu &&
                  telemetry.TemperatureC is null &&
                  (freshOemTemperature ?? telemetry.ZoneTemperatureC) is { } fallbackTemperature
                    ? FormatTemperature(fallbackTemperature)
                    : formatted.Temperature;
            var details = dedicatedMemoryDetails ?? defaultDetails;
            if (device.Usage == formatted.Usage && device.Temperature == temperature &&
                device.Power == formatted.Power && device.Frequency == formatted.Frequency &&
                device.Voltage == formatted.Voltage && device.Details == details) continue;

            Devices[matchIndex] = device with
            {
                Usage = formatted.Usage,
                Temperature = temperature,
                Power = formatted.Power,
                Frequency = formatted.Frequency,
                Voltage = formatted.Voltage,
                Details = details
            };
        }

        ExpireTelemetry(snapshot.CapturedAt);
        NotifyFanCurveTemperatureIfOpen();
        NotifyOfficeWhenIdleIfOpen();
        SetTelemetryStatus($"只读传感器 · 更新于 {snapshot.CapturedAt:HH:mm:ss}");
    }

    private void ExpireTelemetry(DateTimeOffset now)
    {
        for (var index = 0; index < Devices.Count; index++)
        {
            var device = Devices[index];
            if (deviceSampleTimes.TryGetValue((device.Kind, device.Model), out var lastSeen) &&
                now - lastSeen <= TelemetryMaximumAge) continue;
            var temperature = device.Kind == DeviceKind.Cpu && Volatile.Read(ref oemCpuTemperature) is { } oem &&
                now - oem.At <= TelemetryMaximumAge
                    ? FormatTemperature(oem.Celsius) : "N/A";
            var expired = device with { Usage = "N/A", Temperature = temperature, Power = "N/A", Frequency = "N/A", Voltage = "" };
            if (expired != device) Devices[index] = expired;
        }
    }

    private int FindTelemetryDeviceIndex(DeviceTelemetry telemetry)
    {
        // Windows and LibreHardwareMonitor spell GPU names differently ("Radeon(TM) 610M"),
        // and an unrecognised name leaves the row as UnknownGpu. The same cleaned name is
        // stronger evidence than the guessed kind, so it wins first.
        if (telemetry.Kind is not DeviceKind.Cpu)
        {
            var telemetryName = HomeDashboardFactory.NormalizeAdapterName(telemetry.Model);
            for (var index = 0; index < Devices.Count; index++)
            {
                var device = Devices[index];
                if (device.Kind is not DeviceKind.Cpu &&
                    string.Equals(device.Model, telemetryName, StringComparison.OrdinalIgnoreCase))
                    return index;
            }
        }

        // The vendor is a fact from the drivers on both sides; one row of that vendor is the device.
        if (telemetry.Kind is not DeviceKind.Cpu && telemetry.Vendor is not HardwareVendor.Unknown)
        {
            var vendorIndex = -1;
            var vendorCount = 0;
            for (var index = 0; index < Devices.Count; index++)
            {
                if (Devices[index].Kind is DeviceKind.Cpu || Devices[index].Vendor != telemetry.Vendor) continue;
                vendorIndex = index;
                vendorCount++;
            }
            if (vendorCount == 1) return vendorIndex;
        }

        var candidateIndex = -1;
        var candidateCount = 0;
        for (var index = 0; index < Devices.Count; index++)
        {
            var device = Devices[index];
            if (device.Kind != telemetry.Kind) continue;
            if (string.Equals(device.Model, telemetry.Model, StringComparison.OrdinalIgnoreCase))
                return index;
            candidateIndex = index;
            candidateCount++;
        }

        return candidateCount == 1 ? candidateIndex : -1;
    }

    private static string? FormatDedicatedMemory(double? megabytes)
    {
        if (megabytes is not { } value || !double.IsFinite(value) || value <= 0)
        {
            return null;
        }

        var gigabytes = Math.Round(value / 1024d, MidpointRounding.AwayFromZero);
        return gigabytes > 0 ? $"{gigabytes:0} GB 显存" : null;
    }

    public void ApplyOemCpuStatus(OemCpuStatus status, bool refreshDisplay = true)
    {
        if (status.TemperatureC is not { } temperature || !double.IsFinite(temperature) || temperature <= 0)
        {
            return;
        }

        Volatile.Write(ref oemCpuTemperature, new OemTemperature(temperature, utcNow(), amdTimestamp()));
        if (!refreshDisplay) return;

        var match = Devices
            .Select((device, index) => (device, index))
            .FirstOrDefault(item => item.device.Kind is DeviceKind.Cpu);
        if (match.device is null)
        {
            return;
        }

        var updated = match.device with
        {
            Temperature = FormatTemperature(temperature)
        };
        if (updated == match.device) return;
        Devices[match.index] = updated;
        NotifyFanCurveTemperatureIfOpen();
    }

    private void NotifyFanCurveTemperatureIfOpen()
    {
        if (ActiveDrawer == HomeDrawer.Fan) OnPropertyChanged(nameof(FanCurveTemperature));
    }

    public void ApplyFanTable(FanCurveTable table)
    {
        var key = CurrentFanCurveKey;
        fanReadback = CloneTable(table);
        fanDraft = CloneTable(fanReadback);
        fanReadbacksByProfile[key] = fanReadback;
        fanDraftsByProfile[key] = fanDraft;
        showingCpuFan = table.Cpu.Count > 0;
        isFanIndependentOutputEnabled = table.IndependentCpuGpuControl;
        OnPropertyChanged(nameof(IsFanIndependentOutputEnabled));
        RefreshFanPoints();
        ShowStatus(HomeDrawer.Fan, IsCustomProfileSelected
            ? "已读取当前方案的风扇设置"
            : "已读取官方风扇设置", PageStatusKind.Ready);
        StatusMessage = fanController is null
            ? "已读取官方风扇曲线 · 当前控制器不可用"
            : IsCustomProfileSelected
                ? "已读取风扇曲线 · 调整后自动应用"
                : "已读取风扇曲线 · 官方预设仅供参考";
        OnPropertyChanged(nameof(CanEditFanSettings));
        OnPropertyChanged(nameof(IsFanApplyEnabled));
    }

    public void SelectFanChannel(bool cpu)
    {
        if (showingCpuFan == cpu)
        {
            return;
        }

        showingCpuFan = cpu;
        OnPropertyChanged(nameof(IsShowingCpuFan));
        OnPropertyChanged(nameof(IsShowingGpuFan));
        OnPropertyChanged(nameof(FanCurveTemperature));
        RefreshFanPoints();
    }

    public void ResetFanDraft()
    {
        SwitchFanDraftForCurrentProfile();
        if (fanReadback is null)
        {
            return;
        }

        fanDraft = CloneTable(fanReadback);
        fanDraftsByProfile[CurrentFanCurveKey] = fanDraft;
        RefreshFanPoints();
        ShowStatus(HomeDrawer.Fan, "已恢复该档位原厂默认曲线 · 未写入硬件", PageStatusKind.Done);
    }

    public async Task OpenFanCurveAsync(CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => ReadFanCurveCoreAsync(cancellationToken), cancellationToken);

    private async Task ReadFanCurveCoreAsync(CancellationToken cancellationToken)
    {
        var targetKey = CurrentFanCurveKey;
        OpenFanCurve();
        if (fanController is null)
        {
            ShowStatus(HomeDrawer.Fan, "本机风扇写入控制器不可用。", PageStatusKind.Attention);
            return;
        }

        SetFanBusy(true);
        try
        {
            var table = await fanController.ReadAsync(cancellationToken);
            var response = await fanController.ReadResponseAsync(cancellationToken);
            if (isShuttingDown || targetKey != CurrentFanCurveKey) return;
            if (table is null || response is null)
            {
                ShowStatus(HomeDrawer.Fan, "未取得完整风扇曲线与响应设置，请稍后重试。", PageStatusKind.Attention);
                return;
            }
            ApplyFanTable(table);
            ApplyFanResponse(response);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.Fan, $"读取风扇设置失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            SetFanBusy(false);
        }
    }

    public async Task ApplyFanCurveAsync(CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => ApplyFanCurveCoreAsync(cancellationToken), cancellationToken);

    private async Task ApplyFanCurveCoreAsync(CancellationToken cancellationToken)
    {
        var targetKey = CurrentFanCurveKey;
        var targetSelection = CurrentPlatformSelection();
        bool IsCurrentTarget() => !isShuttingDown && targetKey == CurrentFanCurveKey && targetSelection == CurrentPlatformSelection();
        if (!IsCustomProfileSelected)
        {
            ShowStatus(HomeDrawer.Fan, "请切换到自定义模式后调整风扇。", PageStatusKind.Attention);
            StatusMessage = FanStatusText;
            return;
        }
        if (!SupportsPlatformMode(PlatformMode.Custom) || !SupportsFeature(HardwareFeature.OemFanCurves))
        {
            ShowStatus(HomeDrawer.Fan, "自定义档位或风扇控制尚未确认，曲线仅供查看。", PageStatusKind.Attention);
            StatusMessage = FanStatusText;
            return;
        }
        if (fanController is null || fanDraft is null || !IsFanCurveValid || isFanBusy) return;
        SetFanBusy(true);
        try
        {
            var target = CloneTable(fanDraft) with
            {
                IndependentCpuGpuControl = IsFanIndependentOutputEnabled
            };
            var response = new FanResponseSettings(
                IsFanIndependentOutputEnabled,
                IsFanTransitionSensitivityEnabled,
                FanTransitionSensitivity);
            var result = await fanController.ApplyAsync(target, response, cancellationToken);
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Fan, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded)
            {
                var confirmed = await fanController.ReadAsync(cancellationToken);
                if (!IsCurrentTarget()) return;
                var confirmedResponse = await fanController.ReadResponseAsync(cancellationToken);
                if (!IsCurrentTarget()) return;
                if (confirmed is not null) ApplyFanTable(confirmed);
                if (confirmedResponse is not null) ApplyFanResponse(confirmedResponse);
                ShowStatus(HomeDrawer.Fan, result.Reason, PageStatusKind.Done);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Fan, $"风扇设置失败：{exception.Message}", PageStatusKind.Attention);
            StatusMessage = FanStatusText;
        }
        finally
        {
            SetFanBusy(false);
        }
    }

    public async Task RestoreOemFanCurveAsync(CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => RestoreOemFanCurveCoreAsync(cancellationToken), cancellationToken);

    private async Task RestoreOemFanCurveCoreAsync(CancellationToken cancellationToken)
    {
        var targetKey = CurrentFanCurveKey;
        var targetSelection = CurrentPlatformSelection();
        bool IsCurrentTarget() => !isShuttingDown && targetKey == CurrentFanCurveKey && targetSelection == CurrentPlatformSelection();
        if (!IsCustomProfileSelected)
        {
            ShowStatus(HomeDrawer.Fan, "请切换到自定义模式后恢复默认曲线。", PageStatusKind.Attention);
            StatusMessage = FanStatusText;
            return;
        }
        if (fanController is null || fanDraft is null || isFanBusy) return;
        SetFanBusy(true);
        try
        {
            var result = await fanController.RestoreAsync(fanDraft.Name, cancellationToken);
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Fan, result.Result.Reason, KindOf(result.Result));
            StatusMessage = result.Result.Reason;
            if (result.Result.Succeeded && result.Table is not null)
            {
                ApplyFanTable(result.Table);
                ShowStatus(HomeDrawer.Fan, result.Result.Reason, PageStatusKind.Done);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Fan, $"恢复原厂风扇曲线失败：{exception.Message}", PageStatusKind.Attention);
            StatusMessage = FanStatusText;
        }
        finally
        {
            SetFanBusy(false);
        }
    }

    public void ReportTelemetryUnavailable(string reason)
    {
        RefreshAmdCurveReadinessIfSettingsOpen();
        ExpireTelemetry(utcNow());
        SetTelemetryStatus("只读传感器暂不可用 · 将自动重试");
    }

    public void ReportOemStatusUnavailable(string reason)
    {
        if (fanReadback is null && fanReadbacksByProfile.Count == 0)
        {
            ShowStatus(HomeDrawer.Fan, reason.Contains("官方控制中心", StringComparison.Ordinal)
                ? reason
                : "官方 GCU 状态通道暂不可用 · 将自动重试", PageStatusKind.Attention);
        }
    }

    private string oemConnectionStatusText = "等待读取 GCU 控制通道状态。";
    public string OemConnectionStatusText => oemConnectionStatusText;
    public void ReportOemConnectionState(string message)
    {
        if (oemConnectionStatusText == message) return;
        oemConnectionStatusText = message;
        OnPropertyChanged(nameof(OemConnectionStatusText));
    }

    public void SelectTurboStrategy(TurboStrategy strategy)
    {
        SelectedTurboStrategy = strategy;
        SelectProfile("turbo");
        StatusMessage = strategy is TurboStrategy.Quiet
            ? "狂暴 · 静音策略预览 · 未向硬件发送指令"
            : "狂暴 · 高能策略预览 · 未向硬件发送指令";
    }

    public void SelectCustomProfile(int profileIndex)
    {
        if (profileIndex is < 1 or > PlatformModeSelection.CustomSlotCount)
        {
            return;
        }

        if (selectedCustomProfileIndex != profileIndex)
        {
            InvalidateGpuRangesForProfileChange();
            selectedCustomProfileIndex = profileIndex;
            OnPropertyChanged(nameof(SelectedCustomProfileIndex));
        }
        SelectProfile("custom");
        RefreshPerformanceProperties();
        StatusMessage = $"自定义方案 {profileIndex} 已切换 · 当前仅本地编辑";
    }

    public void ApplyCpuPowerLimitProfiles(IEnumerable<CpuPowerLimitProfile> profiles, bool preserveDrafts = false)
    {
        powerReadbacksByProfile.Clear();
        if (!preserveDrafts)
        {
            powerDraftsByProfile.Clear();
            placeholderPl1.Clear();
            placeholderPl2.Clear();
        }

        void UpdateDraft(string key, CpuPowerLimitProfile profile)
        {
            // A placeholder gives way to the readback; a value the user set stays, while the pair stays in order.
            var pl1Placeholder = placeholderPl1.Remove(key);
            var pl2Placeholder = placeholderPl2.Remove(key);
            var readback = CreatePowerDraft(profile);
            if (!preserveDrafts || !powerDraftsByProfile.TryGetValue(key, out var draft))
            {
                powerDraftsByProfile[key] = readback;
                return;
            }
            var pl1 = pl1Placeholder ? readback.Pl1Watts : draft.Pl1Watts;
            var pl2 = pl2Placeholder ? readback.Pl2Watts : draft.Pl2Watts;
            powerDraftsByProfile[key] = pl1 <= pl2 ? new(profile, pl1, pl2) : readback;
        }

        foreach (var profile in profiles)
        {
            powerReadbacksByProfile[profile.Key] = profile;
            UpdateDraft(profile.Key, profile);
            if (profile.Key.Equals("turbo:1", StringComparison.OrdinalIgnoreCase))
            {
                UpdateDraft("turbo:Quiet", profile);
                UpdateDraft("turbo:HighEfficiency", profile);
            }
        }

        if (!preserveDrafts) LoadSavedPerformanceProfiles(applicationSettings);

        RefreshPerformanceProperties();
        if (!preserveDrafts) StatusMessage = powerReadbacksByProfile.Count == 0
            ? "OEM 功耗档案暂不可用 · 性能调整保持安全锁定"
            : $"已只读加载 {powerReadbacksByProfile.Count} 个 OEM 功耗档案";
    }

    public void ResetPerformanceDraft()
    {
        var key = CurrentPowerLimitKey;
        var readback = ResolvePowerReadback(key);
        if (readback is null)
        {
            return;
        }

        powerDraftsByProfile[key] = CreatePowerDraft(readback);
        ClearPowerPlaceholder(key);
        RefreshPerformanceProperties();
        StatusMessage = "已恢复当前档位 OEM 功耗读取值 · 未写入硬件";
    }

    public async Task InitializePerformancePolicyAsync(CancellationToken cancellationToken)
    {
        if (isShuttingDown || isApplyingPlatformMode || isApplyingPerformancePolicy) return;
        if (cpuPolicyController is null || boostController is null)
        {
            StatusMessage = "性能控制通道未接入";
            return;
        }

        var selection = CurrentPlatformSelection();
        var requestRevision = Volatile.Read(ref platformRequestRevision);
        bool IsCurrentRead() => !isShuttingDown && !isApplyingPlatformMode && !isApplyingPerformancePolicy &&
            selection == CurrentPlatformSelection() && requestRevision == Volatile.Read(ref platformRequestRevision);

        try
        {
            var cpu = await cpuPolicyController.ReadCpuPolicyAsync(cancellationToken);
            if (!IsCurrentRead()) return;
            var boost = await boostController.ReadAsync(cancellationToken);
            if (!IsCurrentRead()) return;
            var frequency = frequencyLimitController is null
                ? null
                : await frequencyLimitController.ReadAsync(cancellationToken);
            if (!IsCurrentRead()) return;
            if (cpu is null)
            {
                StatusMessage = "GCU 未返回 CPU 功耗状态";
                return;
            }

            var draft = GetCurrentPowerDraft();
            // A profile saved with a placeholder has no PL of its own saved, but its Boost is.
            var savedProfile = applicationSettings.PerformanceProfiles?.GetValueOrDefault(CurrentPowerLimitKey);
            // The PL in effect is the profile's own only while the machine is in it: a profile only picked on screen
            // gets none of another profile's.
            if (CanEditPowerLimits && savedProfile is not { PowerLimitsPlaceholder: false } &&
                (CanEditDirectPowerLimits || draft.Readback is null) &&
                (confirmedPlatformSelection is not { } inEffect || SameProfile(inEffect, selection)))
            {
                draft.Pl1Watts = cpu.Pl1Watts;
                draft.Pl2Watts = cpu.Pl2Watts;
                // The PL in effect is this profile's own, read from the hardware: no longer a placeholder.
                ClearPowerPlaceholder(CurrentPowerLimitKey);
                if (savedProfile is null) boostDraftsByProfile[CurrentPowerLimitKey] = boost.AcMode;
            }
            selectedProcessorBoostMode = boostDraftsByProfile.TryGetValue(CurrentPowerLimitKey, out var draftBoost)
                ? draftBoost
                : boost.AcMode;
            livePerformanceReadbackText = CanEditPowerLimits
                ? FormatLivePerformanceReadback(cpu, boost)
                : null;
            if (frequency is not null)
            {
                // A live Windows value may have been written by an OEM service or an older
                // RevoHelper build. It is hardware evidence only, never implicit user intent.
                // Only a saved RevoHelper profile or an explicit toggle edit may enable it.
                ShowFrequencyReadback(frequency);
            }
            StatusMessage = CanEditOemPowerLimits
                ? "已读取 Custom 的 GCU PL 配置、Boost 与频率策略"
                : CanEditDirectPowerLimits
                    ? "已读取 CPU 直连 PL1 / PL2、Boost 与频率策略"
                    : "已读取 OEM 固件预设、Boost 与频率策略；预设 PL 不提供硬件回读";
            RefreshPerformanceProperties();
            OnPropertyChanged(nameof(SelectedProcessorBoostMode));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentRead()) return;
            StatusMessage = $"实时性能策略读取失败 · {exception.Message}";
        }
    }

    public async Task ApplyPerformancePolicyAsync(
        CancellationToken cancellationToken, bool userRequestedFrequencyDisable = false)
    {
        // Not queued behind an AMD curve request, which keeps the gate until the driver returns.
        if (isAmdCurveBusy)
        {
            StatusMessage = "AMD 曲线操作还在进行，性能设置未应用。请稍后再试。";
            return;
        }
        var selection = CurrentPlatformSelection();
        var revision = Volatile.Read(ref platformObservationRevision);
        await performanceTransitionGate.WaitAsync(cancellationToken);
        PerformanceApplyTrail? trail;
        try
        {
            // An editor event captured before a mode change must never reselect its old mode.
            if (isShuttingDown || selection != CurrentPlatformSelection() ||
                revision != Volatile.Read(ref platformObservationRevision)) return;
            trail = await ApplyPerformancePolicyCoreAsync(cancellationToken, userRequestedFrequencyDisable);
        }
        finally { performanceTransitionGate.Release(); }
        if (trail is not null) await FollowProfileChangedDuringApplyAsync(trail, cancellationToken);
    }

    /// <summary>
    /// What one performance apply leaves for the check after the gate, in its own result so a later apply cannot
    /// change it: how many reports had been set aside when its reads began, how many when it confirmed its profile,
    /// and, when it refused to write, what its read of the mode found and how many reports there were by then.
    /// </summary>
    private sealed record PerformanceApplyTrail(long ReadsFrom)
    {
        public long? ConfirmedAt { get; init; }
        public PlatformModeSelection? RefusedAt { get; init; }
        public long RefusedSetAside { get; init; }
    }

    /// <summary>
    /// A switch made elsewhere is followed like any other report: one the apply found before it wrote anything, whose
    /// report may not have come yet, or another profile reported after the apply confirmed its own. Checked like the
    /// end of a click: a report during the read makes a read of another profile out of date, and a click or an
    /// observation meanwhile takes over.
    /// </summary>
    private async Task FollowProfileChangedDuringApplyAsync(PerformanceApplyTrail trail, CancellationToken cancellationToken)
    {
        if (isShuttingDown || platformModeController is null) return;
        var confirmed = confirmedPlatformSelection;
        // A report from before the apply's final readback confirmed its profile is older than that readback. An apply
        // that confirmed none may have switched and rolled back itself: every report since its reads began counts.
        var since = trail.ConfirmedAt ?? trail.ReadsFrom;
        if (trail.RefusedAt is null && !(confirmed is not null && SetAsideOtherSince(since, confirmed))) return;
        var observed = Volatile.Read(ref platformObservationRevision);
        var reports = Interlocked.Read(ref platformReportRevision);
        var clicks = Volatile.Read(ref platformRequestRevision);
        var live = await ReadPlatformModeWithinAsync(TimeSpan.FromSeconds(2));
        if (live is null && reports == Interlocked.Read(ref platformReportRevision))
            live = trail.RefusedAt is { } found ? FollowedAfterRefusal(trail, found, confirmed)
                : trail.ConfirmedAt is { } confirmedAt && confirmed is not null ? LatestSetAsideOtherThan(confirmedAt, confirmed)
                // Failed without confirming a profile: a report may be from its own attempt or rollback, so none is
                // followed without a read.
                : null;
        if (isShuttingDown || clicks != Volatile.Read(ref platformRequestRevision) ||
            observed != Volatile.Read(ref platformObservationRevision)) return;
        if (live is null)
        {
            // A report that came meanwhile is observed on its own. Without one nothing tells which profile holds now:
            // the confirmed one stays, its check stays owed, and no cap is written on an old read.
            if (reports != Interlocked.Read(ref platformReportRevision)) return;
            OweFrequencyCheck(confirmedPlatformSelection);
            StatusMessage = trail.RefusedAt is not null
                ? $"{ChangedElsewhereBeforeApplyMessage} · {OtherProfileUnreadableMessage}"
                : OtherProfileUnreadableMessage;
            return;
        }
        // A report during the read is newer than it, unless the read found the confirmed profile anyway.
        if (live != confirmedPlatformSelection && reports != Interlocked.Read(ref platformReportRevision)) return;
        if (await ObservePlatformModeAsync(live, cancellationToken) && trail.RefusedAt is not null && !isShuttingDown &&
            clicks == Volatile.Read(ref platformRequestRevision))
            StatusMessage = ChangedElsewhereBeforeApplyMessage;
    }

    /// <summary>
    /// The profile a refused apply follows when the mode cannot be read again, or null when the evidence is split.
    /// Reports after the refusal are newer than the read it refused on: the latest stands, unless it echoes the
    /// confirmed profile after another was reported. Without one, the read stands only if no report since the reads
    /// began named another profile: such a report may be older or newer than the read.
    /// </summary>
    private PlatformModeSelection? FollowedAfterRefusal(
        PerformanceApplyTrail trail, PlatformModeSelection found, PlatformModeSelection? confirmed)
    {
        if (SetAsideSince(trail.RefusedSetAside) is { } newer)
            return confirmed is not null && SameProfile(newer, confirmed) && SetAsideOtherSince(trail.RefusedSetAside, confirmed)
                ? null
                : newer;
        return SetAsideOtherSince(trail.ReadsFrom, found) ? null : found;
    }

    /// <returns>What the apply leaves for the check after the gate; null when it reached no hardware.</returns>
    private async Task<PerformanceApplyTrail?> ApplyPerformancePolicyCoreAsync(
        CancellationToken cancellationToken, bool userRequestedFrequencyDisable = false)
    {
        var selection = CurrentPlatformSelection();
        var requestRevision = Volatile.Read(ref platformRequestRevision);
        bool IsCurrentTarget() => !isShuttingDown && !isApplyingPlatformMode &&
            selection == CurrentPlatformSelection() && requestRevision == Volatile.Read(ref platformRequestRevision);
        if (!await Experiments.PauseForManualControlAsync())
        {
            if (IsCurrentTarget()) StatusMessage = ManualControlBlockedMessage;
            return null;
        }
        if (IsCurrentTarget() && userRequestedFrequencyDisable &&
            !IsProcessorFrequencyLimitEnabled && frequencyLimitController is not null)
        {
            // Only the off click reaches this path. Initialization, observed OEM changes,
            // schedule retries and ordinary slider edits cannot discard an unknown baseline.
            var prepared = await frequencyLimitController.PrepareForExplicitDisableAsync(cancellationToken);
            if (!prepared.Succeeded)
            {
                if (IsCurrentTarget()) StatusMessage = prepared.Reason;
                return null;
            }
        }
        if (!IsCurrentTarget() || !IsPerformanceApplyEnabled || scheduleController is null)
        {
            return null;
        }

        Interlocked.Increment(ref platformObservationRevision);

        isApplyingPerformancePolicy = true;
        RefreshPerformanceProperties();
        PerformanceApplyTrail? trail = null;
        try
        {
            var powerKey = CurrentPowerLimitKey;
            var powerDraft = GetPowerDraft(powerKey);
            var setAsideAtApply = Interlocked.Read(ref setAsideReportRevision);
            var confirmedAtApply = confirmedPlatformSelection;
            // One of PL1/PL2 set alone: the scheduler completes the other for this write only, or PL is not written.
            // The draft takes it once it is written and read back.
            var (powerSkipped, completePair) = CanEditPowerLimits
                ? PowerPairCompletion(powerKey, powerDraft, selection, confirmedAtApply)
                : (null, null);
            CpuPolicy? completedPair = null;
            var schedule = CreateSchedule(selection) with
            {
                // A placeholder is not this profile's PL: the official one stays, unless the pair is completed.
                Cpu = !CanEditPowerLimits || (IsPowerPlaceholder(powerKey) && completePair is null)
                    ? null
                    : new CpuPolicy(powerDraft.Pl1Watts, powerDraft.Pl2Watts, null),
                Boost = new ProcessorBoostPolicy(
                    SelectedProcessorBoostMode, SelectedProcessorBoostMode)
            };
            // The edit was made against the profile last confirmed; a slot picked here only on screen is switched
            // to as before. A profile switched elsewhere since, found before the first write or reported meanwhile,
            // is not switched back: nothing is written, and that profile is followed once the gate is free. Unknown
            // before a first confirmation, as before. This runs inside the scheduler, possibly off the UI thread, so
            // it only reads and keeps what it found.
            PlatformModeSelection? refusedAt = null;
            long refusedSetAside = 0;
            var result = await scheduleController.ApplyAsync(
                schedule, platformAlreadySelected: true, cancellationToken,
                admitFirstWrite: found =>
                {
                    var admitted = confirmedAtApply is not { } known ||
                        (SameProfile(found, known) && !SetAsideOtherSince(setAsideAtApply, known));
                    if (!admitted)
                    {
                        refusedSetAside = Interlocked.Read(ref setAsideReportRevision);
                        refusedAt = found;
                    }
                    return admitted;
                },
                completeCpu: completePair is null ? null : live => completedPair = completePair(live));
            trail = new(setAsideAtApply) { RefusedAt = refusedAt, RefusedSetAside = refusedSetAside };
            if (!result.Succeeded)
            {
                if (IsCurrentTarget())
                    StatusMessage = refusedAt is not null ? ChangedElsewhereBeforeApplyMessage : result.Reason;
                return trail;
            }

            var applied = result.Readback?.Platform ?? selection;
            ConfirmPlatformSelection(applied);
            trail = trail with { ConfirmedAt = Interlocked.Read(ref confirmationSetAsideCount) };
            if (!IsCurrentTarget()) return trail;
            UpdatePerformanceReadback(result.Readback);
            // Written to this profile and read back, as the scheduler confirms every PL it writes: the completed value
            // is now the profile's own.
            if (completedPair is not null)
            {
                AdoptCompletedPowerPair(powerKey, completedPair);
                powerSkipped = null;
            }
            var saved = SavePerformanceProfile(selection);
            bool frequencyHeld;
            bool held;
            string verification;
            try
            {
                (frequencyHeld, held, verification) = await VerifyPerformancePolicyStabilityAsync(
                    result.Readback!, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The mode is already confirmed, so a failed read leaves its frequency check owed.
                (frequencyHeld, held, verification) = (false, false, $"性能策略应用异常 · {exception.Message}");
            }
            // PL and Boost hold, but the cap this app set is still in place: the next check of this mode retries it.
            if (result.FrequencyReleaseFailure is { } releaseFailure && frequencyHeld)
                (frequencyHeld, held, verification) =
                    (false, false, $"其余设置已应用并回读，但撤销本程序设置的频率上限失败：{releaseFailure}");
            // The frequency overwritten after its own readback: the next report of this mode checks it
            // again. A frequency that held settles a check owed for this mode; PL and Boost owe none.
            if (!frequencyHeld) OweFrequencyCheck(applied);
            else if (frequencyRetryOwed == applied) frequencyRetryOwed = null;
            // The hardware check comes first and is said as it is, then PL left out. A failed save is said alone when
            // everything held, and in front of the rest otherwise, so neither hides the other.
            var outcome = held ? powerSkipped ?? verification : verification;
            if (IsCurrentTarget())
                StatusMessage = saved ? outcome
                    : held && powerSkipped is null ? PerformanceSaveFailedMessage
                    : $"{SettingsNotSavedPrefix} · {outcome}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentTarget()) StatusMessage = $"性能策略应用异常 · {exception.Message}";
        }
        finally
        {
            isApplyingPerformancePolicy = false;
            RefreshPerformanceProperties();
        }
        return trail;
    }

    public void OpenPerformance() => ActiveDrawer = HomeDrawer.Performance;

    public async Task OpenPerformanceAsync(CancellationToken cancellationToken)
    {
        OpenPerformance();
        if (customPerformanceController is null || isApplyingPlatformMode || isApplyingCustomPerformance) return;
        var selection = CurrentPlatformSelection();
        var platformRevision = Volatile.Read(ref platformRequestRevision);
        var readRevision = Interlocked.Increment(ref customPerformanceReadRevision);
        bool IsCurrentRead() => !isShuttingDown && !isApplyingPlatformMode && !isApplyingCustomPerformance &&
            readRevision == Volatile.Read(ref customPerformanceReadRevision) &&
            platformRevision == Volatile.Read(ref platformRequestRevision) && selection == CurrentPlatformSelection();
        isReadingCustomPerformance = true;
        GpuPowerStatusText = "";
        NotifyCustomPerformanceAvailability();
        try
        {
            if (IsCustomProfileSelected)
            {
                hasGpuClockOffsetReadback = false;
                OnPropertyChanged(nameof(CanEditGpuClockOffsets));
                var profileIndex = SelectedCustomProfileIndex;
                var snapshot = await customPerformanceController.ReadSnapshotAsync(profileIndex, cancellationToken);
                if (!IsCurrentRead() || !IsCustomProfileSelected || profileIndex != SelectedCustomProfileIndex) return;
                var state = snapshot.State;
                if (state is null)
                {
                    ShowStatus(HomeDrawer.Performance, "OEM 未返回自定义高级参数，保留当前草稿。", PageStatusKind.Attention);
                    return;
                }
                ApplyCustomPerformanceState(state);
                ApplyGpuClockOffsetReadback(snapshot.Gpu);
                ShowStatus(HomeDrawer.Performance, hasGpuClockOffsetReadback
                    ? "已读取当前自定义方案的 CPU / GPU 高级参数。"
                    : "已读取高级参数；GPU 频率范围未确认，偏移调整暂不可用。", hasGpuClockOffsetReadback ? PageStatusKind.Ready : PageStatusKind.Attention);
                if (snapshot.PowerBudgetNote.Length > 0) ShowStatus(HomeDrawer.Performance, snapshot.PowerBudgetNote, PageStatusKind.Attention);
                return;
            }

            var gpu = await customPerformanceController.ReadGpuAsync(cancellationToken);
            if (!IsCurrentRead()) return;
            if (gpu is null)
            {
                ShowStatus(HomeDrawer.Performance, "OEM 当前模式未返回 GPU 高级字段；当前预设保持固件只读。", PageStatusKind.Ready);
                return;
            }
            ApplyGpuPerformanceState(gpu);
            ShowStatus(HomeDrawer.Performance, "已读取当前 OEM 模式的 GPU 字段，仅供参考；高级参数仅在自定义模式可调整。", PageStatusKind.Ready);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentRead()) return;
            ShowStatus(HomeDrawer.Performance, $"高级参数读取失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            if (readRevision == Volatile.Read(ref customPerformanceReadRevision))
            {
                isReadingCustomPerformance = false;
                NotifyCustomPerformanceAvailability();
            }
        }
    }

    public async Task ApplyCustomPerformanceSettingAsync(CustomPerformanceSetting setting, int value, CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => ApplyCustomPerformanceSettingCoreAsync(setting, value, cancellationToken), cancellationToken);

    private async Task ApplyCustomPerformanceSettingCoreAsync(CustomPerformanceSetting setting, int value, CancellationToken cancellationToken)
    {
        if (!CanEditAdvancedPerformance || customPerformanceController is null) return;
        if ((setting is CustomPerformanceSetting.GpuTgpWatts or CustomPerformanceSetting.GpuDynamicBoostEnabled or CustomPerformanceSetting.GpuDynamicBoostWatts) && !CanEditGpuPower) return;
        if ((setting is CustomPerformanceSetting.GpuCoreOffsetMhz or CustomPerformanceSetting.GpuMemoryOffsetMhz) && !CanEditGpuClockOffsets) return;
        var profileIndex = SelectedCustomProfileIndex;
        var targetSelection = CurrentPlatformSelection();
        var requestRevision = Volatile.Read(ref platformRequestRevision);
        var draftBeforeApply = CustomPerformanceDraftValue(setting);
        bool IsCurrentTarget() => !isShuttingDown && IsCustomProfileSelected &&
            profileIndex == SelectedCustomProfileIndex && targetSelection == CurrentPlatformSelection() &&
            requestRevision == Volatile.Read(ref platformRequestRevision);
        if (!await PauseDynamicForManualControlAsync() || !CanEditAdvancedPerformance || profileIndex != SelectedCustomProfileIndex) return;
        isApplyingCustomPerformance = true;
        NotifyCustomPerformanceAvailability();
        try
        {
            var result = await customPerformanceController.ApplySettingAsync(profileIndex, setting, value, cancellationToken);
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (IsGpuPowerSetting(setting)) GpuPowerStatusText = result.Reason;
            await RefreshEditedGpuFieldAsync(setting, draftBeforeApply, IsCurrentTarget, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, $"单项参数写入失败：{exception.Message}", PageStatusKind.Attention);
            StatusMessage = CustomPerformanceStatusText;
            if (IsGpuPowerSetting(setting)) GpuPowerStatusText = CustomPerformanceStatusText;
            try { await RefreshEditedGpuFieldAsync(setting, draftBeforeApply, IsCurrentTarget, cancellationToken); }
            catch (Exception readFailure) when (readFailure is not OperationCanceledException)
            {
                if (IsCurrentTarget())
                {
                    ShowStatus(HomeDrawer.Performance, $"{CustomPerformanceStatusText} · 无法回读实际值，请重新读取。", PageStatusKind.Attention);
                    if (IsGpuPowerSetting(setting)) GpuPowerStatusText = CustomPerformanceStatusText;
                }
            }
        }
        finally
        {
            isApplyingCustomPerformance = false;
            NotifyCustomPerformanceAvailability();
        }
    }

    private static bool IsGpuPowerSetting(CustomPerformanceSetting setting) => setting is
        CustomPerformanceSetting.GpuTgpWatts or CustomPerformanceSetting.GpuDynamicBoostEnabled or CustomPerformanceSetting.GpuDynamicBoostWatts;

    private int? CustomPerformanceDraftValue(CustomPerformanceSetting setting) => setting switch
    {
        CustomPerformanceSetting.GpuOverclockingEnabled => CustomOverclockingEnabled ? 1 : 0,
        CustomPerformanceSetting.GpuTgpWatts => CustomGpuTgpWatts,
        CustomPerformanceSetting.GpuDynamicBoostEnabled => CustomGpuDynamicBoostEnabled ? 1 : 0,
        CustomPerformanceSetting.GpuDynamicBoostWatts => CustomGpuDynamicBoostWatts,
        CustomPerformanceSetting.GpuCoreOffsetMhz => CustomGpuCoreOffsetMhz,
        CustomPerformanceSetting.GpuMemoryOffsetMhz => CustomGpuMemoryOffsetMhz,
        _ => null
    };

    private async Task RefreshEditedGpuFieldAsync(CustomPerformanceSetting setting, int? submittedDraft,
        Func<bool> isCurrentTarget, CancellationToken token)
    {
        if (submittedDraft is null || customPerformanceController is null) return;
        if (setting == CustomPerformanceSetting.GpuOverclockingEnabled)
        {
            var coreDraft = CustomGpuCoreOffsetMhz;
            var memoryDraft = CustomGpuMemoryOffsetMhz;
            var readback = await customPerformanceController.ReadGpuClockOffsetsAsync(token);
            if (!isCurrentTarget() || CustomPerformanceDraftValue(setting) != submittedDraft) return;
            var coreChanged = CustomGpuCoreOffsetMhz != coreDraft;
            var memoryChanged = CustomGpuMemoryOffsetMhz != memoryDraft;
            var latestCore = CustomGpuCoreOffsetMhz;
            var latestMemory = CustomGpuMemoryOffsetMhz;
            ApplyGpuClockOffsetReadback(readback);
            if (coreChanged) CustomGpuCoreOffsetMhz = latestCore;
            if (memoryChanged) CustomGpuMemoryOffsetMhz = latestMemory;
            return;
        }
        var live = await customPerformanceController.ReadGpuAsync(token);
        if (live is null || !isCurrentTarget() || CustomPerformanceDraftValue(setting) != submittedDraft) return;
        // Synchronize only this submitted field. A later draft belongs to the next operation.
        switch (setting)
        {
            case CustomPerformanceSetting.GpuTgpWatts: CustomGpuTgpWatts = live.GpuConfigurableTgpWatts; break;
            case CustomPerformanceSetting.GpuDynamicBoostEnabled: CustomGpuDynamicBoostEnabled = live.GpuDynamicBoostEnabled; break;
            case CustomPerformanceSetting.GpuDynamicBoostWatts: CustomGpuDynamicBoostWatts = live.GpuDynamicBoostWatts; break;
            case CustomPerformanceSetting.GpuCoreOffsetMhz: CustomGpuCoreOffsetMhz = live.GpuCoreClockOffsetMhz; break;
            case CustomPerformanceSetting.GpuMemoryOffsetMhz: CustomGpuMemoryOffsetMhz = live.GpuMemoryClockOffsetMhz; break;
        }
    }

    private void NotifyCustomPerformanceAvailability()
    {
        OnPropertyChanged(nameof(CanEditFanSettings));
        OnPropertyChanged(nameof(IsFanApplyEnabled));
        OnPropertyChanged(nameof(CanApplyCustomPerformance));
        OnPropertyChanged(nameof(CanEditAdvancedPerformance));
        OnPropertyChanged(nameof(CanEditGpuPower));
        OnPropertyChanged(nameof(CanEditGpuClockOffsets));
    }

    public async Task ApplyCustomPerformanceAsync(CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => ApplyCustomPerformanceCoreAsync(cancellationToken), cancellationToken);

    private async Task ApplyCustomPerformanceCoreAsync(CancellationToken cancellationToken)
    {
        var targetSelection = CurrentPlatformSelection();
        var profileIndex = SelectedCustomProfileIndex;
        bool IsCurrentTarget() => !isShuttingDown && IsCustomProfileSelected &&
            profileIndex == SelectedCustomProfileIndex && targetSelection == CurrentPlatformSelection();
        var state = new CustomPerformanceState(
            CustomOverclockingEnabled,
            CustomCpuTemperatureWallEnabled,
            CustomCpuTemperatureWallC,
            CustomCpuBurstPowerLimitWatts,
            CustomCpuAdvancedMenuEnabled,
            CustomGpuTgpWatts,
            CustomGpuDynamicBoostEnabled,
            CustomGpuDynamicBoostWatts,
            CustomGpuCoreOffsetMhz,
            CustomGpuMemoryOffsetMhz);
        if (!await PauseDynamicForManualControlAsync() || isShuttingDown ||
            profileIndex != SelectedCustomProfileIndex || targetSelection != CurrentPlatformSelection()) return;
        if (!IsCustomProfileSelected)
        {
            ShowStatus(HomeDrawer.Performance, "OEM 预设的 CPU / GPU 高级参数由固件锁定；仅在自定义模式允许调整。", PageStatusKind.Attention);
            StatusMessage = CustomPerformanceStatusText;
            return;
        }
        if (!CanApplyCustomPerformance || customPerformanceController is null) return;
        isApplyingCustomPerformance = true;
        OnPropertyChanged(nameof(CanApplyCustomPerformance));
        OnPropertyChanged(nameof(CanEditAdvancedPerformance));
        try
        {
            var result = await customPerformanceController.ApplyAsync(
                profileIndex, state, cancellationToken);
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded)
            {
                var readback = await customPerformanceController.ReadAsync(profileIndex, cancellationToken);
                if (!IsCurrentTarget() || readback is null) return;
                if (readback == state)
                    ApplyCustomPerformanceState(readback);
                else
                {
                    ShowStatus(HomeDrawer.Performance, "命令已提交；OEM 状态尚未同步，保留本次输入值。", PageStatusKind.Attention);
                    StatusMessage = CustomPerformanceStatusText;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, $"高级参数写入失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            isApplyingCustomPerformance = false;
            OnPropertyChanged(nameof(CanApplyCustomPerformance));
            OnPropertyChanged(nameof(CanEditAdvancedPerformance));
        }
    }

    public async Task ApplyGpuClockOffsetsAsync(CancellationToken cancellationToken)
        => await RunProfileEditAsync(() => ApplyGpuClockOffsetsCoreAsync(cancellationToken), cancellationToken);

    private async Task ApplyGpuClockOffsetsCoreAsync(CancellationToken cancellationToken)
    {
        var targetSelection = CurrentPlatformSelection();
        var profileIndex = SelectedCustomProfileIndex;
        bool IsCurrentTarget() => !isShuttingDown && IsCustomProfileSelected &&
            profileIndex == SelectedCustomProfileIndex && targetSelection == CurrentPlatformSelection();
        if (!IsCustomProfileSelected || !CustomOverclockingEnabled || !CanEditGpuClockOffsets ||
            customPerformanceController is null) return;
        var target = new GpuClockOffsets(CustomGpuCoreOffsetMhz, CustomGpuMemoryOffsetMhz);
        if (!await PauseDynamicForManualControlAsync()) return;
        if (!IsCurrentTarget() || !CustomOverclockingEnabled || !CanEditGpuClockOffsets) return;
        isApplyingCustomPerformance = true;
        OnPropertyChanged(nameof(CanEditAdvancedPerformance));
        OnPropertyChanged(nameof(CanEditGpuClockOffsets));
        try
        {
            var result = await customPerformanceController.ApplyGpuClockOffsetsAsync(profileIndex, target, cancellationToken);
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsCurrentTarget()) return;
            ShowStatus(HomeDrawer.Performance, $"GPU 频率偏移写入失败：{exception.Message}", PageStatusKind.Attention);
            StatusMessage = CustomPerformanceStatusText;
        }
        finally
        {
            isApplyingCustomPerformance = false;
            OnPropertyChanged(nameof(CanEditAdvancedPerformance));
            OnPropertyChanged(nameof(CanEditGpuClockOffsets));
        }
    }

    private void ApplyCustomPerformanceState(CustomPerformanceState state)
    {
        CustomOverclockingEnabled = state.OverclockingEnabled;
        CustomCpuTemperatureWallEnabled = state.CpuTemperatureWallEnabled;
        CustomCpuTemperatureWallC = state.CpuTemperatureWallC;
        CustomCpuBurstPowerLimitWatts = state.CpuBurstPowerLimitWatts;
        CustomCpuAdvancedMenuEnabled = state.CpuAdvancedMenuEnabled;
        CustomGpuTgpWatts = state.GpuConfigurableTgpWatts;
        CustomGpuDynamicBoostEnabled = state.GpuDynamicBoostEnabled;
        CustomGpuDynamicBoostWatts = state.GpuDynamicBoostWatts;
        CustomGpuCoreOffsetMhz = state.GpuCoreClockOffsetMhz;
        CustomGpuMemoryOffsetMhz = state.GpuMemoryClockOffsetMhz;
    }

    private void ApplyGpuPerformanceState(GpuPerformanceState state)
    {
        CustomOverclockingEnabled = state.OverclockingEnabled;
        CustomGpuTgpWatts = state.GpuConfigurableTgpWatts;
        CustomGpuDynamicBoostEnabled = state.GpuDynamicBoostEnabled;
        CustomGpuDynamicBoostWatts = state.GpuDynamicBoostWatts;
        CustomGpuCoreOffsetMhz = state.GpuCoreClockOffsetMhz;
        CustomGpuMemoryOffsetMhz = state.GpuMemoryClockOffsetMhz;
    }

    public void OpenFanCurve()
    {
        ActiveDrawer = HomeDrawer.Fan;
        StatusMessage = fanDraft is null
            ? "风扇抽拉面板已展开 · 正在等待读取"
            : fanController is null
                ? "风扇曲线已读取 · 当前控制器不可用"
                : "风扇曲线已读取 · 可应用并回读确认";
    }

    private void ApplyFanResponse(FanResponseSettings response)
    {
        isFanIndependentOutputEnabled = response.IndependentCpuGpuControl;
        isFanTransitionSensitivityEnabled = response.TransitionSensitivityEnabled;
        fanTransitionSensitivity = Math.Clamp(response.TransitionSensitivity,
            FanResponseSettings.MinimumTransitionDelayMilliseconds,
            FanResponseSettings.MaximumTransitionDelayMilliseconds);
        if (fanDraft is not null)
        {
            fanDraft = fanDraft with { IndependentCpuGpuControl = isFanIndependentOutputEnabled };
            fanDraftsByProfile[CurrentFanCurveKey] = fanDraft;
        }
        OnPropertyChanged(nameof(IsFanIndependentOutputEnabled));
        OnPropertyChanged(nameof(IsFanTransitionSensitivityEnabled));
        OnPropertyChanged(nameof(FanTransitionSensitivity));
        OnPropertyChanged(nameof(FanTransitionSensitivityText));
    }

    private void SetFanBusy(bool value)
    {
        if (isFanBusy == value) return;
        isFanBusy = value;
        OnPropertyChanged(nameof(CanEditFanSettings));
        OnPropertyChanged(nameof(IsFanApplyEnabled));
    }

    public async Task OpenGpuOutputAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.GpuOutput;
        await InitializeGpuOutputModeAsync(cancellationToken);
    }

    public async Task OpenKeyboardControlsAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.Keyboard;
        if (quickControlsController is null)
        {
            ShowStatus(HomeDrawer.Keyboard, "官方快捷控制通道未接入。", PageStatusKind.Attention);
            return;
        }

        await ReadKeyboardControlsAsync(cancellationToken);
    }

    /// <summary>
    /// For the one look after a settle (ShowsObserved): switches changed in the official console or by a hotkey
    /// meanwhile show as they are now. Only while the key drawer shows them, and never across a switch write.
    /// </summary>
    public Task RefreshKeyboardControlsIfOpenAsync() =>
        ActiveDrawer == HomeDrawer.Keyboard && quickControlsController is not null && keyboardControlWrites == 0
            ? ReadKeyboardControlsAsync(CancellationToken.None)
            : Task.CompletedTask;

    private async Task ReadKeyboardControlsAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is not { } controller) return;
        // A write that starts while this read is out has the last word in the status line too.
        var generation = keyboardControlWriteGeneration;
        // A status or write naming a switch while this read is out is newer than what the read brings back.
        var since = keyFieldSequence;
        var failures = new List<string>();
        var readAny = await ReadQuickControlPartAsync("按键状态",
            () => controller.ReadShortcutsAsync(cancellationToken), state => ApplyShortcuts(state, since), failures,
            cancellationToken);
        readAny |= await ReadQuickControlPartAsync("设备开关状态",
            () => controller.ReadSystemTogglesAsync(cancellationToken), state => ApplySystemToggles(state, since),
            failures, cancellationToken);
        readAny |= await ReadQuickControlPartAsync("键盘灯光状态",
            () => controller.ReadKeyboardLightingAsync(cancellationToken), ApplyKeyboardLighting, failures, cancellationToken);
        if (generation != keyboardControlWriteGeneration || keyboardControlWrites > 0) return;
        ShowStatus(HomeDrawer.Keyboard, failures.Count == 0
            ? "Windows 通用开关与官方按键状态已读取。"
            : (readAny ? "部分状态读取失败，已保留已确认状态：" : "按键与设备状态读取失败：") + string.Join("；", failures), failures.Count == 0 ? PageStatusKind.Ready : PageStatusKind.Attention);
    }

    /// <summary>
    /// A key or device switch status the service sent, whatever asked for it: each switch it names shows as it
    /// is now and as supported, the others stay as they were.
    /// </summary>
    public void ApplyKeyControlsUpdate(SystemToggleState? toggles, ShortcutState? shortcuts)
    {
        if (toggles?.WifiEnabled is not null) MarkKeyFieldChanged(SystemToggleControl.Wifi);
        if (toggles?.BluetoothEnabled is not null) MarkKeyFieldChanged(SystemToggleControl.Bluetooth);
        if (toggles?.TouchpadEnabled is not null) MarkKeyFieldChanged(SystemToggleControl.Touchpad);
        if (toggles?.WebcamEnabled is not null) MarkKeyFieldChanged(SystemToggleControl.Webcam);
        if (toggles?.CopilotKeyEnabled is not null) MarkKeyFieldChanged(SystemToggleControl.CopilotKey);
        if (shortcuts?.WinKeyEnabled is not null) MarkKeyFieldChanged(ShortcutControl.WinKey);
        if (shortcuts?.FnKeyEnabled is not null) MarkKeyFieldChanged(ShortcutControl.FnKey);
        if (shortcuts?.OsdEnabled is not null) MarkKeyFieldChanged(ShortcutControl.Osd);
        ApplySystemToggles(toggles, since: null);
        ApplyShortcuts(shortcuts, since: null);
    }

    private void MarkKeyFieldChanged(Enum control) => keyFieldChangedAt[control] = ++keyFieldSequence;

    // Nothing newer has named the switch since the read that brought this state went out (null: a status the
    // service sent, which is the newest word itself).
    private bool NothingNewerSince(Enum control, long? since) =>
        since is not { } start || !keyFieldChangedAt.TryGetValue(control, out var changed) || changed <= start;

    private int BeginKeyboardControlWrite(Enum control, bool target)
    {
        keyboardControlWrites++;
        var write = ++keyboardControlWriteGeneration;
        keyControlTargets[control] = new(target, write, null);
        MarkKeyFieldChanged(control);
        return write;
    }

    // A confirmed write settles on its target; any other end lets the switch show what is read again. A different
    // state kept off the switch while the write was out is looked at again: once the write has settled, or at once
    // when nothing holds the switch any more.
    private void EndKeyboardControlWrite(Enum control, int write, bool? confirmed)
    {
        keyboardControlWrites--;
        if (!keyControlTargets.TryGetValue(control, out var target) || target.Write != write) return;
        if (confirmed is { } value)
        {
            var settlesAt = utcNow() + KeyControlSettleTime;
            keyControlTargets[control] = target with { Value = value, SettlesAt = settlesAt };
            if (target.HidDifferentState) ScheduleKeyControlRecheck(settlesAt);
            return;
        }
        keyControlTargets.Remove(control);
        if (target.HidDifferentState) ScheduleKeyControlRecheck(utcNow());
    }

    // Lets the switch show what is read again. True when the write had kept a different state off it meanwhile.
    private bool ReleaseKeyControlTarget(Enum control, int write)
    {
        if (!keyControlTargets.TryGetValue(control, out var target) || target.Write != write) return false;
        keyControlTargets.Remove(control);
        return target.HidDifferentState;
    }

    // Writes to one switch go out one after another, so each reads the state the one before it left; writes to
    // different switches do not wait for each other.
    private SemaphoreSlim KeyControlWriteGate(Enum control) =>
        keyControlWriteGates.TryGetValue(control, out var gate) ? gate : keyControlWriteGates[control] = new(1, 1);

    // Only the latest click on a switch decides what it shows.
    private bool NoNewerKeyControlWrite(Enum control, int write) =>
        !keyControlTargets.TryGetValue(control, out var target) || target.Write <= write;

    // Whether a switch may show this state read or pushed now. A write of its own that is out or still settling
    // keeps a different state off it: that state is older than the write, a packet already queued or a radio
    // still on its way. One kept off is looked at again once the settle is over, in case the switch really
    // changed back meanwhile; one that came while the write was still out waits for the write to end first.
    private bool ShowsObserved(Enum control, bool observed)
    {
        if (!keyControlTargets.TryGetValue(control, out var target)) return true;
        if (target.SettlesAt is { } settlesAt && utcNow() >= settlesAt)
        {
            keyControlTargets.Remove(control);
            return true;
        }
        if (observed == target.Value) return true;
        if (target.SettlesAt is { } settling) ScheduleKeyControlRecheck(settling);
        else keyControlTargets[control] = target with { HidDifferentState = true };
        return false;
    }

    // Whether a switch may show this state: nothing newer has named it since the read that brought it went out,
    // and no write of its own decides it for now.
    private bool ShowsObserved(Enum control, bool observed, long? since) =>
        NothingNewerSince(control, since) && ShowsObserved(control, observed);

    // One look covers every switch that has settled by then.
    private void ScheduleKeyControlRecheck(DateTimeOffset settlesAt)
    {
        if (keyControlRecheckAt is { } due && due >= settlesAt) return;
        keyControlRecheckAt = settlesAt;
        _ = RecheckKeyControlsAsync(settlesAt);
    }

    private async Task RecheckKeyControlsAsync(DateTimeOffset settlesAt)
    {
        var wait = settlesAt - utcNow();
        await verificationDelay((wait > TimeSpan.Zero ? wait : TimeSpan.Zero) + TimeSpan.FromMilliseconds(100),
            CancellationToken.None);
        if (keyControlRecheckAt != settlesAt) return;
        keyControlRecheckAt = null;
        // A write still out answers for its own switch only, so the look waits for it rather than lapse.
        if (keyboardControlWrites > 0)
        {
            ScheduleKeyControlRecheck(utcNow() + TimeSpan.FromSeconds(1));
            return;
        }
        await RefreshKeyboardControlsIfOpenAsync();
    }

    private static async Task<bool> ReadQuickControlPartAsync<T>(
        string label, Func<ValueTask<T?>> read, Action<T?> apply, List<string> failures,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var state = await read();
            if (state is null)
            {
                failures.Add($"{label}未返回可识别状态。");
                return false;
            }
            apply(state);
            if (state is SystemToggleState toggles) failures.AddRange(toggles.ReadWarnings);
            if (state is PowerSettingsState power) failures.AddRange(power.ReadWarnings);
            return state switch
            {
                SystemToggleState value => value.WifiEnabled.HasValue || value.BluetoothEnabled.HasValue ||
                    value.TouchpadEnabled.HasValue || value.WebcamEnabled.HasValue || value.CopilotKeyEnabled.HasValue,
                PowerSettingsState value => value.UsbChargingWhileOffEnabled.HasValue || value.SupportsAcAutoBoot ||
                    value.AcAutoBootEnabled.HasValue || value.HighPerformancePowerModeEnabled.HasValue ||
                    value.DeepSleepEnabled.HasValue || value.DeepSleepMinutes.HasValue || value.BatteryChargeLimitPercent.HasValue,
                _ => true
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failures.Add($"{label}读取失败：{exception.Message}");
            return false;
        }
    }

    private static string AppendQuickControlWarnings(string message, IEnumerable<string> warnings)
    {
        var additional = warnings.Distinct(StringComparer.Ordinal)
            .Where(warning => !message.Contains(warning, StringComparison.Ordinal)).ToArray();
        return additional.Length == 0 ? message : $"{message} 部分状态未读取：{string.Join("；", additional)}";
    }

    public async Task OpenLiquidCoolingAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.LiquidCooling;
        if (quickControlsController is null) { ShowStatus(HomeDrawer.LiquidCooling, "官方快捷控制通道未接入。", PageStatusKind.Attention); return; }
        await CheckLiquidCoolingAsync("drawer", connectSavedDevice: false, cancellationToken);
    }

    public async Task RefreshLiquidCoolingStatusAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown || IsLiquidCoolingBusy || isRefreshingLiquidCoolingStatus
            || !await liquidCoolingOperationGate.WaitAsync(0, cancellationToken)) return;
        isRefreshingLiquidCoolingStatus = true;
        try
        {
            var revision = liquidCoolingSelectionRevision;
            var state = await quickControlsController.ReadLiquidCoolingAsync(cancellationToken);
            if (IsCurrentCoolerRequest(revision))
                await ReconcileLiquidCoolingAsync(state, "periodic", false, revision, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            MarkLiquidCoolingReadUnavailable();
            StatusMessage = $"水冷状态刷新失败：{exception.Message}";
        }
        finally
        {
            isRefreshingLiquidCoolingStatus = false;
            IsLiquidCoolingBusy = false;
            liquidCoolingOperationGate.Release();
        }
    }

    public Task<ControlResult> TryAutoConnectLiquidCoolingAsync(CancellationToken cancellationToken, string source = "startup") =>
        CheckLiquidCoolingAsync(source, connectSavedDevice: true, cancellationToken);

    public async Task ScanLiquidCoolingDevicesAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown) return;
        CancelLiquidCoolingRecovery();
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        IsLiquidCoolingBusy = true;
        ShowStatus(HomeDrawer.LiquidCooling, "正在通过机械革命 GCU 扫描兼容蓝牙水冷设备…", PageStatusKind.Done);
        try
        {
            if (isShuttingDown) return;
            var scanned = await quickControlsController.ScanLiquidCoolingDevicesAsync(cancellationToken);
            var revision = liquidCoolingSelectionRevision;
            await ReadCoolingLinkAsync(scanned, "scan", revision, cancellationToken);
            if (!IsCurrentCoolerRequest(revision)) return;
            if (LiquidCoolingDevices.Count == 0)
                ShowStatus(HomeDrawer.LiquidCooling, "暂未发现兼容水冷；请确认水冷已通电并靠近电脑，然后重新扫描。", PageStatusKind.Attention);
            else if (scanned?.Connected == true)
                ShowStatus(HomeDrawer.LiquidCooling, LiquidCoolingConnectionStatusText, PageStatusKind.Ready);
            else if (scanned?.Devices.Count == 0)
                ShowStatus(HomeDrawer.LiquidCooling, "GCU 已记住此设备，但扫描列表暂为空；可以点击连接重试。", PageStatusKind.Attention);
            else
                ShowStatus(HomeDrawer.LiquidCooling, $"发现 {LiquidCoolingDevices.Count} 个兼容水冷设备，请选择后连接。", PageStatusKind.Done);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.LiquidCooling, $"扫描水冷设备失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsLiquidCoolingBusy = false;
            liquidCoolingOperationGate.Release();
        }
    }

    public async Task ConnectLiquidCoolingAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown || !CanConnectLiquidCooling ||
            SelectedLiquidCoolingDeviceId is not { Length: > 0 } device) return;
        CancelLiquidCoolingRecovery();
        liquidCoolingManuallyDisconnected = false;
        var revision = liquidCoolingSelectionRevision;
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        IsLiquidCoolingBusy = true;
        try
        {
            if (!IsCurrentCoolerRequest(revision)) return;
            if (!SameCooler(device, lastLiquidCoolingState?.SelectedDeviceId))
            {
                var selection = await quickControlsController.SelectLiquidCoolingDeviceAsync(device, cancellationToken);
                if (!IsCurrentCoolerRequest(revision)) return;
                if (!selection.Succeeded) { ShowStatus(HomeDrawer.LiquidCooling, selection.Reason, PageStatusKind.Attention); return; }
            }
            liquidCoolingSelectionDraft = false;
            liquidCoolingStartupAutoConnectSuppressed = false;
            if (liquidCoolingGcuConnected == true && windowsLiquidCoolingConnected == false)
                attemptedStaleCooler = device;
            var result = await ConnectSelectedCoolerAsync(device, true, revision, cancellationToken);
            if (!IsCurrentCoolerRequest(revision)) return;
            ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = result.Reason, KindOf(result));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (IsCurrentCoolerRequest(revision)) ShowStatus(HomeDrawer.LiquidCooling, "连接过程被中断，请检查水冷状态。", PageStatusKind.Attention);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentCoolerRequest(revision)) ShowStatus(HomeDrawer.LiquidCooling, $"连接水冷失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsLiquidCoolingBusy = false;
            liquidCoolingOperationGate.Release();
        }
    }

    public async Task DisconnectLiquidCoolingAsync(CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown) return;
        // A user's disconnect keeps automatic connection off until the user connects again, and nothing connects
        // automatically while it runs. One that plainly did not happen puts back exactly what was there before.
        var device = lastLiquidCoolingState?.SelectedDeviceId;
        var (manualBefore, suppressedBefore, pausedBefore) =
            (liquidCoolingManuallyDisconnected, liquidCoolingStartupAutoConnectSuppressed, pausedCooler);
        var reconnectBefore = liquidCoolingReconnect.Capture();
        liquidCoolingManuallyDisconnected = true;
        CancelLiquidCoolingRecovery();
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        IsLiquidCoolingBusy = true;
        try
        {
            if (isShuttingDown) return;
            ControlResult result;
            try { result = await quickControlsController.DisconnectLiquidCoolingAsync(cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { result = ControlResult.Rejected($"断开水冷失败：{exception.Message}"); }
            var revision = liquidCoolingSelectionRevision;
            // Evidence is a plain answer about this cooler, or a plain disconnect that names no cooler.
            bool AboutThisCooler(LiquidCoolingState? candidate) => candidate is { HasConnectionReadback: true } &&
                (SameCooler(candidate.SelectedDeviceId, device) ||
                 !candidate.Connected && string.IsNullOrWhiteSpace(candidate.SelectedDeviceId));
            // A confirmed disconnect, or one refused before it was sent, is read once. Otherwise it is read, and only
            // read, a few times until the GCU says plainly whether this cooler is still connected.
            LiquidCoolingState? state = null;
            for (var attempt = 0; attempt < (result.Succeeded || result.NoCommandIssued ? 1 : 3); attempt++)
            {
                if (attempt > 0) await verificationDelay(TimeSpan.FromMilliseconds(400), cancellationToken);
                try { state = await quickControlsController.ReadLiquidCoolingAsync(cancellationToken); }
                catch (Exception exception) when (exception is not OperationCanceledException) { state = null; }
                if (AboutThisCooler(state)) break;
            }
            await ReadCoolingLinkAsync(state, "manual action", revision, cancellationToken);
            if (!IsCurrentCoolerRequest(revision)) return;
            if (result.Succeeded)
            {
                ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = result.Reason, PageStatusKind.Done);
                return;
            }
            var evidence = AboutThisCooler(state);
            diagnostic?.Invoke("water-link", "manual disconnect " +
                (result.NoCommandIssued ? "refused before sending" : "not confirmed") + "; GCU=" +
                (evidence ? state!.Connected.ToString() : "unknown") + "; Windows=" +
                (windowsLiquidCoolingConnected?.ToString() ?? "unknown"));
            if (evidence && !state!.Connected)
                ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = "水冷已断开。", PageStatusKind.Done);
            // A disconnect refused before it was sent changed nothing. Otherwise the cooler is still connected only
            // when the GCU and Windows both say so for it; an unknown leaves automatic connection paused.
            else if (result.NoCommandIssued || evidence && state!.Connected && windowsLiquidCoolingConnected == true)
            {
                liquidCoolingManuallyDisconnected = manualBefore;
                liquidCoolingStartupAutoConnectSuppressed = suppressedBefore;
                pausedCooler = pausedBefore;
                // Automatic reconnection gets back what it held before the click, then takes in the reply read
                // after it like any other. A reply that says nothing about the link leaves it as it was.
                liquidCoolingReconnect.Restore(reconnectBefore);
                if (state is not null && (!state.Connected || windowsLiquidCoolingConnected != false))
                    liquidCoolingReconnect.Observe(state);
                ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = result.NoCommandIssued ? result.Reason : "断开未完成，水冷仍处于连接状态。", PageStatusKind.Attention);
            }
            else
                ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = "断开结果未确认，自动连接已暂停；之后在本页手动连接即可恢复。", PageStatusKind.Attention);
        }
        finally
        {
            IsLiquidCoolingBusy = false;
            liquidCoolingOperationGate.Release();
        }
    }

    public Task StartLiquidCoolingPrimingAsync(CancellationToken cancellationToken) =>
        RunLiquidCoolingActionAsync(
            controller => controller.StartLiquidCoolingPrimingAsync(cancellationToken),
            "启动注水模式失败", cancellationToken);

    public Task ResetLiquidCoolingDeviceAsync(CancellationToken cancellationToken) =>
        RunLiquidCoolingActionAsync(
            controller => controller.ResetLiquidCoolingDeviceAsync(cancellationToken),
            "重设水冷失败", cancellationToken);

    public async Task OpenBatteryAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.Battery;
        if (quickControlsController is null)
        {
            ShowStatus(HomeDrawer.Battery, "官方快捷控制通道未接入。", PageStatusKind.Attention);
            return;
        }

        var failures = new List<string>();
        var readAny = await ReadQuickControlPartAsync("电池保护状态",
            () => quickControlsController.ReadBatteryProtectionAsync(cancellationToken), ApplyBattery, failures, cancellationToken);
        readAny |= await ReadQuickControlPartAsync("电源设置状态",
            () => quickControlsController.ReadPowerSettingsAsync(cancellationToken), ApplyPowerSettings, failures, cancellationToken);
        ShowStatus(HomeDrawer.Battery, failures.Count > 0
            ? (readAny ? "部分状态读取失败，已保留已确认状态：" : "电源与电池状态读取失败：") + string.Join("；", failures)
            : BatteryPercent is { } percent
                ? $"电源与电池状态已读取 · 当前电量 {percent}%"
                : "电源与电池状态已读取。", failures.Count > 0 ? PageStatusKind.Attention : PageStatusKind.Ready);
    }

    public async Task OpenDisplayAsync(CancellationToken cancellationToken)
    {
        await displayOperationGate.WaitAsync(cancellationToken);
        try { await OpenDisplayCoreAsync(cancellationToken); }
        finally { IsDisplayBusy = false; displayOperationGate.Release(); }
    }

    private async Task OpenDisplayCoreAsync(CancellationToken cancellationToken)
    {
        ActiveDrawer = HomeDrawer.DisplayColor;
        IsDisplayBusy = true;
        var windowsDisplayRead = false;
        try
        {
            if (displayController is not null)
            {
                ApplyDisplaySnapshot(await displayController.ReadAsync(cancellationToken));
                ShowStatus(HomeDrawer.DisplayColor, "已读取当前显示器、分辨率与可用刷新率。", PageStatusKind.Ready);
                windowsDisplayRead = true;
            }
            else
            {
                ShowStatus(HomeDrawer.DisplayColor, "Windows 显示控制器未接入。", PageStatusKind.Attention);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"读取 Windows 显示设置失败：{exception.Message}", PageStatusKind.Attention);
        }

        if (quickControlsController is not null)
        {
            try
            {
                ApplyDisplayFeatures(await quickControlsController.ReadDisplayFeaturesAsync(cancellationToken));
                if (windowsDisplayRead) ShowStatus(HomeDrawer.DisplayColor, "显示器、刷新率与 OEM 显示功能状态已读取。", PageStatusKind.Ready);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ShowStatus(HomeDrawer.DisplayColor, $"刷新率已读取；OEM 显示功能状态读取失败：{exception.Message}", PageStatusKind.Attention);
            }
        }
        IsDisplayBusy = false;
    }

    public Task OpenDisplayColorAsync(CancellationToken cancellationToken) => OpenDisplayAsync(cancellationToken);

    public async Task RefreshDisplayAsync(CancellationToken cancellationToken)
    {
        if (displayController is null || IsDisplayBusy) return;
        await displayOperationGate.WaitAsync(cancellationToken);
        IsDisplayBusy = true;
        try
        {
            ApplyDisplaySnapshot(await displayController.ReadAsync(cancellationToken));
            ShowStatus(HomeDrawer.DisplayColor, "显示模式列表已刷新。", PageStatusKind.Ready);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"刷新显示模式失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsDisplayBusy = false;
            displayOperationGate.Release();
        }
    }

    public Task SetWinKeyAsync(bool enabled, CancellationToken cancellationToken) =>
        SetShortcutAsync(ShortcutControl.WinKey, enabled, cancellationToken);

    public Task SetFnKeyAsync(bool enabled, CancellationToken cancellationToken) =>
        SetShortcutAsync(ShortcutControl.FnKey, enabled, cancellationToken);

    public Task SetOsdAsync(bool enabled, CancellationToken cancellationToken) =>
        SetShortcutAsync(ShortcutControl.Osd, enabled, cancellationToken);

    public async Task SetSystemToggleAsync(
        SystemToggleControl control, bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        var write = BeginKeyboardControlWrite(control, enabled);
        var gate = KeyControlWriteGate(control);
        bool? confirmed = null;
        await gate.WaitAsync();
        try
        {
            // A click that a newer one on this switch replaced while it waited is not sent at all.
            if (!NoNewerKeyControlWrite(control, write)) return;
            var result = await quickControlsController.SetSystemToggleAsync(control, enabled, cancellationToken);
            // A newer click on this switch has the last word, in the status line too: an answer that comes back
            // after it changes nothing more. The command itself has run to its end in the hardware layer.
            if (!NoNewerKeyControlWrite(control, write)) return;
            ShowStatus(HomeDrawer.Keyboard, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded)
            {
                // The hardware controller has already waited for authoritative readback.
                // A second immediate GETSTATUS can still expose the preceding cached radio
                // state, especially while Bluetooth is completing its slow transition.
                confirmed = enabled;
                ApplyConfirmedSystemToggle(control, enabled);
            }
            else
            {
                var keptOff = ReleaseKeyControlTarget(control, write);
                var failures = new List<string>();
                var since = keyFieldSequence;
                var named = false;
                await ReadQuickControlPartAsync("设备开关状态",
                    () => quickControlsController.ReadSystemTogglesAsync(cancellationToken),
                    state =>
                    {
                        // In this merged read the touchpad may come from Setting/Status alone, which has not been
                        // shown to speak for it, so that does not settle the touchpad.
                        named = control != SystemToggleControl.Touchpad && SystemToggleValue(state, control) is not null;
                        ApplySystemToggles(state, since);
                    }, failures, cancellationToken);
                // A newer click while this read was out has the last word.
                if (!NoNewerKeyControlWrite(control, write)) return;
                // A different state kept off the switch while the write was out is settled only by a read that
                // names the switch; otherwise one more look comes, and nothing is sent again.
                if (keptOff && !named) ScheduleKeyControlRecheck(utcNow());
                ShowStatus(HomeDrawer.Keyboard, AppendQuickControlWarnings(result.Reason, failures), PageStatusKind.Attention);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (NoNewerKeyControlWrite(control, write)) ShowStatus(HomeDrawer.Keyboard, $"系统开关切换失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            gate.Release();
            EndKeyboardControlWrite(control, write, confirmed);
            // The click already moved the switch; one that was not confirmed goes back to what is known,
            // unless a newer click on it is still to come.
            if (confirmed is null && NoNewerKeyControlWrite(control, write)) NotifySystemToggle(control);
        }
    }

    public async Task SetBatteryProtectionAsync(BatteryProtectionMode mode, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        try
        {
            var result = await quickControlsController.SetBatteryProtectionAsync(mode, cancellationToken);
            ShowStatus(HomeDrawer.Battery, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded) SelectedBatteryProtectionMode = mode;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.Battery, $"电池保护切换失败：{exception.Message}", PageStatusKind.Attention);
        }
    }

    public async Task SetPowerToggleAsync(
        PowerToggleControl control, bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        try
        {
            var result = await quickControlsController.SetPowerToggleAsync(control, enabled, cancellationToken);
            ShowStatus(HomeDrawer.Battery, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            var failures = new List<string>();
            await ReadQuickControlPartAsync("电源设置状态",
                () => quickControlsController.ReadPowerSettingsAsync(cancellationToken), ApplyPowerSettings, failures, cancellationToken);
            ShowStatus(HomeDrawer.Battery, AppendQuickControlWarnings(result.Reason, failures), failures.Count > 0 ? PageStatusKind.Attention : KindOf(result));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.Battery, $"电源开关切换失败：{exception.Message}", PageStatusKind.Attention);
        }
    }

    public async Task SetDeepSleepAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        try
        {
            var result = await quickControlsController.SetDeepSleepAsync(enabled, SelectedDeepSleepMinutes, cancellationToken);
            ShowStatus(HomeDrawer.Battery, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            var failures = new List<string>();
            await ReadQuickControlPartAsync("电源设置状态",
                () => quickControlsController.ReadPowerSettingsAsync(cancellationToken), ApplyPowerSettings, failures, cancellationToken);
            ShowStatus(HomeDrawer.Battery, AppendQuickControlWarnings(result.Reason, failures), failures.Count > 0 ? PageStatusKind.Attention : KindOf(result));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.Battery, $"深度睡眠切换失败：{exception.Message}", PageStatusKind.Attention);
        }
    }

    public async Task SetBatteryChargeLimitAsync(int percent, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        var previous = BatteryChargeLimitPercent;
        BatteryChargeLimitPercent = percent;
        try
        {
            var result = await quickControlsController.SetBatteryChargeLimitAsync(percent, cancellationToken);
            ShowStatus(HomeDrawer.Battery, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded)
            {
                BatteryChargeLimitPercent = percent;
                SupportsBatteryChargeLimit = true;
            }
            else BatteryChargeLimitPercent = previous;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            BatteryChargeLimitPercent = previous;
            ShowStatus(HomeDrawer.Battery, $"充电上限设置失败：{exception.Message}", PageStatusKind.Attention);
        }
    }

    public async Task SetDisplayColorAsync(DisplayColorMode mode, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        try
        {
            var result = await quickControlsController.SetDisplayColorAsync(mode, cancellationToken);
            ShowStatus(HomeDrawer.DisplayColor, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded) SelectedDisplayColorMode = mode;
            else ReassertDisplayControlBindings();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"屏幕色彩切换失败：{exception.Message}", PageStatusKind.Attention);
            ReassertDisplayControlBindings();
        }
    }

    public async Task SetDisplayColorManagementAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null || !SupportsDisplayColorManagement) return;
        try
        {
            var result = await quickControlsController.SetDisplayColorEnabledAsync(enabled, SelectedDisplayColorMode, cancellationToken);
            ShowStatus(HomeDrawer.DisplayColor, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded) IsDisplayColorManagementEnabled = enabled;
            else ReassertDisplayControlBindings();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"色彩管理切换失败：{exception.Message}", PageStatusKind.Attention);
            ReassertDisplayControlBindings();
        }
    }

    public async Task SetMiniLedLocalDimmingAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null || !SupportsMiniLedLocalDimming) return;
        try
        {
            var result = await quickControlsController.SetLocalDimmingAsync(enabled, cancellationToken);
            ShowStatus(HomeDrawer.DisplayColor, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded) IsMiniLedLocalDimmingEnabled = enabled;
            else ReassertDisplayControlBindings();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"Mini LED 局部调光切换失败：{exception.Message}", PageStatusKind.Attention);
            ReassertDisplayControlBindings();
        }
    }

    public async Task ApplyDisplayRefreshRateAsync(CancellationToken cancellationToken)
    {
        if (!CanApplyDisplayRefreshRate || displayController is null)
        {
            OnPropertyChanged(nameof(CurrentDisplayRefreshRateHz));
            return;
        }
        var selectedRate = SelectedDisplayRefreshRateHz;
        Interlocked.Increment(ref displayRequestRevision);
        await displayOperationGate.WaitAsync(cancellationToken);
        IsDisplayBusy = true;
        try
        {
            var result = await displayController.SetRefreshRateAsync(selectedRate, cancellationToken);
            ShowStatus(HomeDrawer.DisplayColor, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded && TrySaveSettings(applicationSettings with
            { PreferredAcRefreshRateHz = selectedRate }))
            {
                OnPropertyChanged(nameof(PreferredAcRefreshRateHz));
            }
            ApplyDisplaySnapshot(await displayController.ReadAsync(cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"刷新率切换失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsDisplayBusy = false;
            displayOperationGate.Release();
            // The click already marked the new rate; the mark goes back to the rate in effect when it was refused.
            OnPropertyChanged(nameof(CurrentDisplayRefreshRateHz));
        }
    }

    public async Task SetAutomaticRefreshRateAsync(bool enabled, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TrySaveSettings(applicationSettings with { AutomaticRefreshRate = enabled }))
        {
            Interlocked.Increment(ref displayRequestRevision);
            OnPropertyChanged(nameof(IsAutomaticRefreshRateEnabled));
            ShowStatus(HomeDrawer.DisplayColor, enabled
                ? "自动刷新率已开启：DC 使用最低刷新率，AC 恢复偏好刷新率。"
                : "自动刷新率已关闭。", PageStatusKind.Done);
            if (!enabled && displayController is not null)
            {
                await displayOperationGate.WaitAsync(cancellationToken);
                try
                {
                    var restored = await displayController.RestoreTemporaryRefreshRateAsync(cancellationToken);
                    ShowStatus(HomeDrawer.DisplayColor, restored.Reason, KindOf(restored));
                    ApplyDisplaySnapshot(await displayController.ReadAsync(cancellationToken));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    ShowStatus(HomeDrawer.DisplayColor, $"自动刷新率已关闭，但临时状态恢复失败：{exception.Message}", PageStatusKind.Attention);
                }
                finally { displayOperationGate.Release(); }
            }
        }
    }

    public async Task ApplyAutomaticRefreshRateForPowerSourceAsync(bool onAcPower, CancellationToken cancellationToken)
    {
        if (!IsAutomaticRefreshRateEnabled || displayController is null) return;
        var revision = Interlocked.Increment(ref displayRequestRevision);
        await displayOperationGate.WaitAsync(cancellationToken);
        try
        {
            if (!IsAutomaticRefreshRateEnabled || revision != Volatile.Read(ref displayRequestRevision)) return;
            IsDisplayBusy = true;
            var snapshot = await displayController.ReadAsync(cancellationToken);
            ApplyDisplaySnapshot(snapshot);
            if (snapshot.AvailableRefreshRatesHz.Count == 0) return;
            var preferred = PreferredAcRefreshRateHz;
            if (!IsAutomaticRefreshRateEnabled || revision != Volatile.Read(ref displayRequestRevision)) return;
            // Without a valid explicit AC preference, restore our own temporary change;
            // do not choose a new maximum rate on the user's behalf.
            var result = onAcPower && !snapshot.AvailableRefreshRatesHz.Contains(preferred)
                ? await displayController.RestoreTemporaryRefreshRateAsync(cancellationToken)
                : await displayController.SetTemporaryRefreshRateAsync(
                    onAcPower ? preferred : snapshot.AvailableRefreshRatesHz.Min(), cancellationToken);
            ShowStatus(HomeDrawer.DisplayColor, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            ApplyDisplaySnapshot(await displayController.ReadAsync(cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.DisplayColor, $"自动刷新率应用失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsDisplayBusy = false;
            displayOperationGate.Release();
        }
    }

    public async Task SetLiquidCoolingFanAsync(LiquidCoolingFanMode mode, CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown) return;
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        try
        {
            if (isShuttingDown) return;
            IsLiquidCoolingBusy = true;
            var result = await quickControlsController.SetLiquidCoolingFanAsync(mode, cancellationToken);
            ShowStatus(HomeDrawer.LiquidCooling, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded)
            {
                SelectedLiquidCoolingFanMode = mode;
                ApplyLiquidCooling(await quickControlsController.ReadLiquidCoolingAsync(cancellationToken));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.LiquidCooling, $"水冷风扇切换失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally { IsLiquidCoolingBusy = false; liquidCoolingOperationGate.Release(); }
    }

    public async Task SetLiquidCoolingPumpAsync(LiquidCoolingPumpMode mode, CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown) return;
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        try
        {
            if (isShuttingDown) return;
            IsLiquidCoolingBusy = true;
            var result = await quickControlsController.SetLiquidCoolingPumpAsync(mode, cancellationToken);
            ShowStatus(HomeDrawer.LiquidCooling, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (result.Succeeded) SelectedLiquidCoolingPumpMode = mode;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.LiquidCooling, $"水冷泵切换失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally { IsLiquidCoolingBusy = false; liquidCoolingOperationGate.Release(); }
    }

    private async Task SetShortcutAsync(ShortcutControl control, bool enabled, CancellationToken cancellationToken)
    {
        if (quickControlsController is null) return;
        var write = BeginKeyboardControlWrite(control, enabled);
        var gate = KeyControlWriteGate(control);
        bool? confirmed = null;
        await gate.WaitAsync();
        try
        {
            // A click that a newer one on this key replaced while it waited is not sent at all.
            if (!NoNewerKeyControlWrite(control, write)) return;
            var result = await quickControlsController.SetShortcutAsync(control, enabled, cancellationToken);
            // A newer click on this key has the last word, in the status line too.
            if (!NoNewerKeyControlWrite(control, write)) return;
            ShowStatus(HomeDrawer.Keyboard, result.Reason, KindOf(result));
            StatusMessage = result.Reason;
            if (!result.Succeeded) return;
            confirmed = enabled;
            switch (control)
            {
                case ShortcutControl.WinKey: IsWinKeyEnabled = enabled; break;
                case ShortcutControl.FnKey: IsFnKeyEnabled = enabled; break;
                case ShortcutControl.Osd: IsOsdEnabled = enabled; break;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (NoNewerKeyControlWrite(control, write)) ShowStatus(HomeDrawer.Keyboard, $"按键开关切换失败：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            gate.Release();
            EndKeyboardControlWrite(control, write, confirmed);
            // The click already moved the switch; one that was not confirmed goes back to what is known,
            // unless a newer click on it is still to come.
            if (confirmed is null && NoNewerKeyControlWrite(control, write))
                OnPropertyChanged(control switch
                {
                    ShortcutControl.WinKey => nameof(IsWinKeyEnabled),
                    ShortcutControl.FnKey => nameof(IsFnKeyEnabled),
                    _ => nameof(IsOsdEnabled)
                });
        }
    }

    // Each key the status names, unless something newer or a write of its own decides it for now.
    private void ApplyShortcuts(ShortcutState? state, long? since)
    {
        if (state is null) return;
        if (state.WinKeyEnabled is { } win)
        {
            if (!winKeyStateKnown)
            {
                winKeyStateKnown = true;
                OnPropertyChanged(nameof(HomeKeyboardState));
            }
            if (ShowsObserved(ShortcutControl.WinKey, win, since)) IsWinKeyEnabled = win;
        }
        if (state.FnKeyEnabled is { } fn && ShowsObserved(ShortcutControl.FnKey, fn, since)) IsFnKeyEnabled = fn;
        if (state.OsdEnabled is { } osd && ShowsObserved(ShortcutControl.Osd, osd, since)) IsOsdEnabled = osd;
    }

    // A read or a status the service sent. A switch it names is supported from then on; one it leaves out (an
    // answer naming Wi-Fi alone, or a status about other switches) keeps the support already confirmed.
    private void ApplySystemToggles(SystemToggleState? state, long? since)
    {
        if (state is null) return;
        if (state.WifiEnabled.HasValue) SupportsWifiToggle = true;
        if (state.BluetoothEnabled.HasValue) SupportsBluetoothToggle = true;
        if (state.TouchpadEnabled.HasValue) SupportsTouchpadToggle = true;
        if (state.WebcamEnabled.HasValue) SupportsWebcamToggle = true;
        if (state.CopilotKeyEnabled.HasValue) SupportsCopilotKeyToggle = true;
        NotifySystemToggleSupport();
        ApplySystemToggleValues(state, since);
    }

    private void NotifySystemToggleSupport()
    {
        OnPropertyChanged(nameof(SupportsWifiToggle));
        OnPropertyChanged(nameof(SupportsBluetoothToggle));
        OnPropertyChanged(nameof(SupportsTouchpadToggle));
        OnPropertyChanged(nameof(SupportsWebcamToggle));
        OnPropertyChanged(nameof(SupportsCopilotKeyToggle));
        OnPropertyChanged(nameof(SupportsAnySystemToggle));
    }

    // Each switch the status names, unless something newer or a write of its own decides it for now.
    private void ApplySystemToggleValues(SystemToggleState state, long? since)
    {
        if (state.WifiEnabled is { } wifi && ShowsObserved(SystemToggleControl.Wifi, wifi, since)) IsWifiEnabled = wifi;
        if (state.BluetoothEnabled is { } bluetooth && ShowsObserved(SystemToggleControl.Bluetooth, bluetooth, since))
            IsBluetoothEnabled = bluetooth;
        if (state.TouchpadEnabled is { } touchpad && ShowsObserved(SystemToggleControl.Touchpad, touchpad, since))
            IsTouchpadEnabled = touchpad;
        if (state.WebcamEnabled is { } webcam && ShowsObserved(SystemToggleControl.Webcam, webcam, since))
            IsWebcamEnabled = webcam;
        if (state.CopilotKeyEnabled is { } copilot && ShowsObserved(SystemToggleControl.CopilotKey, copilot, since))
            IsCopilotKeyEnabled = copilot;
    }

    private static bool? SystemToggleValue(SystemToggleState? state, SystemToggleControl control) => control switch
    {
        SystemToggleControl.Wifi => state?.WifiEnabled,
        SystemToggleControl.Bluetooth => state?.BluetoothEnabled,
        SystemToggleControl.Touchpad => state?.TouchpadEnabled,
        SystemToggleControl.Webcam => state?.WebcamEnabled,
        SystemToggleControl.CopilotKey => state?.CopilotKeyEnabled,
        _ => null
    };

    private void NotifySystemToggle(SystemToggleControl control) => OnPropertyChanged(control switch
    {
        SystemToggleControl.Wifi => nameof(IsWifiEnabled),
        SystemToggleControl.Bluetooth => nameof(IsBluetoothEnabled),
        SystemToggleControl.Touchpad => nameof(IsTouchpadEnabled),
        SystemToggleControl.Webcam => nameof(IsWebcamEnabled),
        _ => nameof(IsCopilotKeyEnabled)
    });

    private void ApplyConfirmedSystemToggle(SystemToggleControl control, bool enabled)
    {
        switch (control)
        {
            case SystemToggleControl.Wifi: IsWifiEnabled = enabled; break;
            case SystemToggleControl.Bluetooth: IsBluetoothEnabled = enabled; break;
            case SystemToggleControl.Touchpad: IsTouchpadEnabled = enabled; break;
            case SystemToggleControl.Webcam: IsWebcamEnabled = enabled; break;
            case SystemToggleControl.CopilotKey: IsCopilotKeyEnabled = enabled; break;
        }
    }

    private void ApplyBattery(BatteryProtectionState? state)
    {
        if (state is null) return;
        SelectedBatteryProtectionMode = state.Mode;
        BatteryPercent = state.BatteryPercent;
    }

    private void ApplyPowerSettings(PowerSettingsState? state)
    {
        if (state is null) return;
        var partial = state.ReadWarnings.Count > 0;
        SupportsUsbChargingWhileOff = state.UsbChargingWhileOffEnabled.HasValue || (partial && SupportsUsbChargingWhileOff);
        SupportsHighPerformancePowerMode = state.HighPerformancePowerModeEnabled.HasValue || (partial && SupportsHighPerformancePowerMode);
        SupportsDeepSleep = state.DeepSleepEnabled.HasValue || (partial && SupportsDeepSleep);
        OnPropertyChanged(nameof(SupportsUsbChargingWhileOff));
        OnPropertyChanged(nameof(SupportsHighPerformancePowerMode));
        OnPropertyChanged(nameof(SupportsDeepSleep));
        if (state.UsbChargingWhileOffEnabled is { } usb) IsUsbChargingWhileOffEnabled = usb;
        if (state.SettingStatusReadSucceeded) SupportsAcAutoBoot = state.SupportsAcAutoBoot;
        OnPropertyChanged(nameof(SupportsAnyPowerSetting));
        if (state.AcAutoBootEnabled is { } ac) IsAcAutoBootEnabled = ac;
        if (state.HighPerformancePowerModeEnabled is { } performance) IsHighPerformancePowerModeEnabled = performance;
        if (state.DeepSleepEnabled is { } deepSleep) IsDeepSleepEnabled = deepSleep;
        if (state.DeepSleepMinutes is { } minutes && minutes is >= 5 and <= 120) SelectedDeepSleepMinutes = minutes;
        if (state.BatteryChargeLimitPercent is { } limit && limit is >= 50 and <= 100)
        {
            BatteryChargeLimitPercent = limit;
            SupportsBatteryChargeLimit = true;
        }
    }

    private void ApplyDisplayFeatures(DisplayFeatureState? state)
    {
        if (state is null) return;
        SupportsDisplayColorManagement = state.SupportsColorCalibration;
        SupportsMiniLedLocalDimming = state.SupportsLocalDimming;
        if (state.ColorCalibrationEnabled is { } colorEnabled) IsDisplayColorManagementEnabled = colorEnabled;
        if (state.ColorMode is { } mode) SelectedDisplayColorMode = mode;
        if (state.LocalDimmingEnabled is { } localDimming) IsMiniLedLocalDimmingEnabled = localDimming;
    }

    private void ReassertDisplayControlBindings()
    {
        OnPropertyChanged(nameof(SelectedDisplayColorMode));
        OnPropertyChanged(nameof(IsDisplayColorDefault));
        OnPropertyChanged(nameof(IsDisplayColorSrgb));
        OnPropertyChanged(nameof(IsDisplayColorP3));
        OnPropertyChanged(nameof(IsDisplayColorAdobeRgb));
        OnPropertyChanged(nameof(IsDisplayColorManagementEnabled));
        OnPropertyChanged(nameof(IsMiniLedLocalDimmingEnabled));
    }

    private void ApplyDisplaySnapshot(DisplaySnapshot snapshot)
    {
        DisplayName = snapshot.DisplayName;
        DisplayResolutionText = $"{snapshot.Width} × {snapshot.Height}";
        CurrentDisplayRefreshRateHz = snapshot.CurrentRefreshRateHz;
        var rates = snapshot.AvailableRefreshRatesHz.Distinct().Order().ToArray();
        if (!DisplayRefreshRates.SequenceEqual(rates))
        {
            DisplayRefreshRates.Clear();
            foreach (var rate in rates) DisplayRefreshRates.Add(rate);
        }
        SelectedDisplayRefreshRateHz = snapshot.CurrentRefreshRateHz;
        // A changed mode list clears the control's selection even when the current Hz is unchanged.
        OnPropertyChanged(nameof(SelectedDisplayRefreshRateHz));
        OnPropertyChanged(nameof(CanApplyDisplayRefreshRate));
        OnPropertyChanged(nameof(SupportsDisplayRefreshRate));
    }

    private void ApplyLiquidCooling(LiquidCoolingState? state, bool linkChecked = false, bool? windows = null)
    {
        if (state is null) { MarkLiquidCoolingReadUnavailable(); return; }
        var sameCooler = SameCooler(lastLiquidCoolingState?.SelectedDeviceId, state.SelectedDeviceId);
        if (!sameCooler)
        {
            windowsLiquidCoolingConnected = null;
        }
        var gcu = GcuConnection(state);
        // A reply without the connection fields is partial: for the same cooler, what it leaves out keeps its value.
        var partial = !state.HasConnectionReadback && sameCooler && lastLiquidCoolingState is not null;
        if (!state.HasConnectionReadback && lastReplyHadConnection)
            diagnostic?.Invoke("water-status", $"reply without connection fields; shown={gcu?.ToString() ?? "unknown"}");
        lastReplyHadConnection = state.HasConnectionReadback;
        liquidCoolingGcuConnected = gcu;
        if (state.SelectedDeviceId is { Length: > 0 } id && !SameCooler(id, attemptedStaleCooler))
            attemptedStaleCooler = null;
        if (linkChecked) windowsLiquidCoolingConnected = windows;
        lastLiquidCoolingState = state;
        liquidCoolingReadUnavailable = false;
        if (state.Connected && windowsLiquidCoolingConnected == true)
        {
            attemptedStaleCooler = null;
            deferredCooler = null;
        }
        // Only the original OEM disconnect path belongs to the timed recovery coordinator.
        // A disagreement with Windows has its own, single verified recovery attempt.
        if (!state.Connected || windowsLiquidCoolingConnected != false) liquidCoolingReconnect.Observe(state);

        liquidCoolingFanDutyPercent = partial ? state.FanDutyPercent ?? liquidCoolingFanDutyPercent : state.FanDutyPercent;
        liquidCoolingPumpDutyPercent = partial ? state.PumpDutyPercent ?? liquidCoolingPumpDutyPercent : state.PumpDutyPercent;
        liquidCoolingFirmwareVersion = partial ? state.FirmwareVersion ?? liquidCoolingFirmwareVersion : state.FirmwareVersion;
        liquidCoolingCanControl = partial ? state.CanControl ?? liquidCoolingCanControl : state.CanControl;
        IsLiquidCoolingPriming = state.IsPriming;
        liquidCoolingMeterNormal = state.MeterNormal;
        var previousSelection = SelectedLiquidCoolingDeviceId;
        applyingLiquidCoolingState = true;
        try
        {
            LiquidCoolingDevices.Clear();
            foreach (var device in state.Devices) LiquidCoolingDevices.Add(device.Id);
            if (!string.IsNullOrWhiteSpace(state.SelectedDeviceId) &&
                !LiquidCoolingDevices.Contains(state.SelectedDeviceId, StringComparer.OrdinalIgnoreCase))
                LiquidCoolingDevices.Add(state.SelectedDeviceId);
            SelectedLiquidCoolingDeviceId = liquidCoolingSelectionDraft && !string.IsNullOrWhiteSpace(previousSelection)
                ? previousSelection
                : state.SelectedDeviceId is { Length: > 0 } selected && LiquidCoolingDevices.Contains(selected)
                    ? selected
                    : previousSelection is { Length: > 0 } previous && LiquidCoolingDevices.Contains(previous)
                        ? previous
                        : LiquidCoolingDevices.FirstOrDefault();
        }
        finally { applyingLiquidCoolingState = false; }
        IsLiquidCoolingConnected = gcu == true && windowsLiquidCoolingConnected != false;
        if (state.FanMode is { } fan) SelectedLiquidCoolingFanMode = fan;
        if (state.PumpMode is { } pump) SelectedLiquidCoolingPumpMode = pump;
        OnPropertyChanged(nameof(LiquidCoolingFanStatusText));
        OnPropertyChanged(nameof(LiquidCoolingPumpStatusText));
        OnPropertyChanged(nameof(LiquidCoolingConnectionStatusText));
        OnPropertyChanged(nameof(LiquidCoolingDeviceDisplayName));
        OnPropertyChanged(nameof(LiquidCoolingDeviceDetailsText));
        OnPropertyChanged(nameof(HomeLiquidCoolingState));
        NotifyPageHeaderIfOpen(HomeDrawer.LiquidCooling);
        RefreshLiquidCoolingActions();
    }

    private static bool IsDeviceDescription(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !string.Equals(value, "Connected", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(value, "Disconnected", StringComparison.OrdinalIgnoreCase);

    private async Task RunLiquidCoolingActionAsync(
        Func<IQuickControlsController, ValueTask<ControlResult>> action,
        string failurePrefix,
        CancellationToken cancellationToken)
    {
        if (quickControlsController is null || isShuttingDown) return;
        CancelLiquidCoolingRecovery();
        await liquidCoolingOperationGate.WaitAsync(cancellationToken);
        IsLiquidCoolingBusy = true;
        try
        {
            if (isShuttingDown) return;
            var result = await action(quickControlsController);
            var revision = liquidCoolingSelectionRevision;
            var state = await quickControlsController.ReadLiquidCoolingAsync(cancellationToken);
            await ReadCoolingLinkAsync(state, "manual action", revision, cancellationToken);
            if (IsCurrentCoolerRequest(revision)) ShowStatus(HomeDrawer.LiquidCooling, StatusMessage = result.Reason, KindOf(result));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.LiquidCooling, $"{failurePrefix}：{exception.Message}", PageStatusKind.Attention);
        }
        finally
        {
            IsLiquidCoolingBusy = false;
            liquidCoolingOperationGate.Release();
        }
    }

    private void RefreshLiquidCoolingActions()
    {
        OnPropertyChanged(nameof(CanScanLiquidCooling));
        OnPropertyChanged(nameof(CanConnectLiquidCooling));
        OnPropertyChanged(nameof(CanDisconnectLiquidCooling));
        OnPropertyChanged(nameof(CanPrimeLiquidCooling));
        OnPropertyChanged(nameof(CanResetLiquidCooling));
        OnPropertyChanged(nameof(CanControlLiquidCoolingStrategy));
    }

    public async Task<bool> InitializeGpuOutputModeAsync(CancellationToken cancellationToken)
    {
        if (gpuOutputModeController is null)
        {
            ShowStatus(HomeDrawer.GpuOutput, "显卡输出控制器未接入", PageStatusKind.Attention);
            return false;
        }

        try
        {
            var state = await gpuOutputModeController.ReadStateAsync(cancellationToken);
            if (state is null)
            {
                ShowStatus(HomeDrawer.GpuOutput, "GCU 未返回可识别的显卡输出模式", PageStatusKind.Attention);
                return false;
            }
            ApplyGpuOutputState(state);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.GpuOutput, $"读取失败：{exception.Message}", PageStatusKind.Attention);
            RefreshGpuOutputProperties();
            return false;
        }
    }

    public void ApplyGpuOutputState(GpuOutputModeState state)
    {
        gpuOutputState = state = WithRestartDue(state);
        SelectedGpuOutputMode = state.Mode;
        ShowGpuOutputState(state);
        RefreshGpuOutputProperties();
    }

    private void ShowGpuOutputState(GpuOutputModeState state) =>
        ShowStatus(HomeDrawer.GpuOutput, state.IsPendingRestart
            ? $"已设置为{GpuModeLabel(state.Mode)}，尚未生效 · 请点“重启”，关机再开机可能不生效"
            : $"当前：{GpuModeLabel(state.Mode)} · 更改后需要重启生效", state.IsPendingRestart ? PageStatusKind.Attention : PageStatusKind.Ready);

    private GpuOutputModeState WithRestartDue(GpuOutputModeState state) =>
        state with { ChangedSinceStart = gpuOutputSwitched && state.Mode != gpuOutputModeInEffect };

    public async Task ApplyGpuOutputModeAsync(CancellationToken cancellationToken)
    {
        if (gpuOutputModeController is null || gpuOutputState is null ||
            !gpuOutputState.Capabilities.Supports(SelectedGpuOutputMode)) return;

        if (isApplyingGpuOutputMode) return;
        var requestedMode = SelectedGpuOutputMode;
        var before = gpuOutputState;
        isApplyingGpuOutputMode = true;
        RefreshGpuOutputProperties();
        try
        {
            ShowStatus(HomeDrawer.GpuOutput, $"正在写入并回读：{GpuModeLabel(SelectedGpuOutputMode)}", PageStatusKind.Done);
            var result = await gpuOutputModeController.SetModeAsync(requestedMode, cancellationToken);
            if (result.Succeeded)
            {
                if (!gpuOutputSwitched)
                    gpuOutputModeInEffect = !before.IsPendingRestart ? before.Mode
                        : before.PanelOnDiscreteGpu == true ? GpuOutputMode.Discrete : null;
                gpuOutputSwitched = true;
                gpuOutputState = WithRestartDue(gpuOutputState with { Mode = requestedMode });
            }
            // Back to the mode that is still running, there is nothing to restart for.
            if (result.Succeeded && !gpuOutputState.IsPendingRestart) ShowGpuOutputState(gpuOutputState);
            // Also when it worked: nothing changes on screen before the restart the text asks for.
            else ShowStatus(HomeDrawer.GpuOutput, result.Reason, PageStatusKind.Attention);
            StatusMessage = GpuOutputStatusText;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ShowStatus(HomeDrawer.GpuOutput, $"切换失败：{exception.Message}", PageStatusKind.Attention);
            StatusMessage = GpuOutputStatusText;
        }
        finally
        {
            isApplyingGpuOutputMode = false;
            RefreshGpuOutputProperties();
        }
    }

    public void OpenSettings()
    {
        // The official console may have been opened or closed since startup.
        RefreshOfficialConsoleStatus();
        ActiveDrawer = HomeDrawer.Settings;
        RefreshAmdCurveReadinessIfSettingsOpen();
    }

    public void CloseDrawer() => ActiveDrawer = HomeDrawer.None;

    private void RefreshGpuOutputProperties()
    {
        OnPropertyChanged(nameof(SupportsHybridGpuMode));
        OnPropertyChanged(nameof(SupportsDiscreteGpuMode));
        OnPropertyChanged(nameof(SupportsIntegratedGpuMode));
        OnPropertyChanged(nameof(IsGpuOutputApplyEnabled));
        OnPropertyChanged(nameof(HybridGpuModeTag));
        OnPropertyChanged(nameof(DiscreteGpuModeTag));
        OnPropertyChanged(nameof(IntegratedGpuModeTag));
        OnPropertyChanged(nameof(HomeGpuOutputState));
        NotifyPageHeaderIfOpen(HomeDrawer.GpuOutput);
    }

    private static string GpuModeLabel(GpuOutputMode mode) => mode switch
    {
        GpuOutputMode.Hybrid => "混合输出",
        GpuOutputMode.Discrete => "独显直连",
        GpuOutputMode.Integrated => "纯核显模式",
        _ => mode.ToString()
    };

    public void SaveWindowPosition(double left, double top)
    {
        if (!RememberWindowPosition || !double.IsFinite(left) || !double.IsFinite(top))
        {
            return;
        }

        if (TrySaveSettings(applicationSettings with { WindowLeft = left, WindowTop = top }))
        {
            OnPropertyChanged(nameof(SavedWindowLeft));
            OnPropertyChanged(nameof(SavedWindowTop));
        }
    }

    private bool TrySaveSettings(ApplicationSettings settings)
    {
        try
        {
            settingsStore.Save(settings);
            if (Volatile.Read(ref activeAmdRecording) is { } recording && SavedAmdProfile(applicationSettings) != SavedAmdProfile(settings))
                recording.ConditionsChanged = true;
            applicationSettings = settings;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "设置保存失败 · 未修改现有状态";
            return false;
        }
    }

    private void RefreshFanPoints()
    {
        FanPoints.Clear();
        var points = fanDraft is null
            ? Array.Empty<FanCurvePoint>()
            : (showingCpuFan ? fanDraft.Cpu : fanDraft.Gpu);
        // 255 is GCU's inactive tail sentinel, not a user-facing temperature.
        // Keep those records in fanDraft for exact readback/validation but hide them here.
        foreach (var point in points.Where(point => point.UpTemperatureC < 255))
        {
            FanPoints.Add(new(
                point.Id,
                point.UpTemperatureC,
                point.DownTemperatureC,
                point.DutyPercent,
                UpdateFanPoint));
        }

        ValidateFanDraft();
    }

    private void UpdateFanPoint(FanCurvePointViewModel edited)
    {
        if (fanDraft is null)
        {
            return;
        }

        var source = showingCpuFan ? fanDraft.Cpu : fanDraft.Gpu;
        var index = Array.FindIndex(source.ToArray(), point => point.Id == edited.Id);
        if (index >= 0)
        {
            int? previous = index > 0 ? source[index - 1].DutyPercent : null;
            int? next = index + 1 < source.Count ? source[index + 1].DutyPercent : null;
            var clamped = FanCurveChartMath.ClampDuty(edited.DutyPercent, previous, next);
            if (clamped != edited.DutyPercent)
            {
                edited.DutyPercent = clamped;
                return;
            }
        }

        var updated = source
            .Select(point => point.Id == edited.Id
                ? point with { DutyPercent = edited.DutyPercent }
                : point)
            .ToArray();
        fanDraft = showingCpuFan
            ? fanDraft with { Cpu = updated }
            : fanDraft with { Gpu = updated };
        fanDraftsByProfile[CurrentFanCurveKey] = fanDraft;
        ValidateFanDraft();
    }

    private string CurrentFanCurveKey => SelectedProfileId switch
    {
        "turbo" => $"turbo:{SelectedTurboStrategy}",
        "custom" => $"custom:{SelectedCustomProfileIndex}",
        _ => SelectedProfileId
    };

    private async Task RunProfileEditAsync(Func<Task> edit, CancellationToken token)
    {
        if (isShuttingDown) return;
        var target = CurrentPlatformSelection();
        await performanceTransitionGate.WaitAsync(token);
        try
        {
            if (isShuttingDown || target != CurrentPlatformSelection()) return;
            await edit();
        }
        finally { performanceTransitionGate.Release(); }
    }

    public void BeginShutdown()
    {
        isShuttingDown = true;
        StopOfficialConsoleWatch();
        officialConsoleCloseCancellation?.Cancel();
        CancelLiquidCoolingRecovery();
        liquidCoolingLifetime.Cancel();
        CancelDiagnosticReport();
        CancelAmdCurveOperations();
        OnPropertyChanged(nameof(CanRecheckCapabilities));
    }

    /// <summary>
    /// Normal exit from the tray: no new performance change starts, and the one under way
    /// (mode switch, applied settings or their rollback) finishes before App.OnExit restores
    /// frequency, PL and Boost. Awaited on the UI thread, where the gate's holder releases it.
    /// The gate is kept, so nothing can start again afterwards.
    /// </summary>
    public async Task<bool> PrepareForExitAsync(TimeSpan timeout)
    {
        BeginShutdown();
        if (!exitHoldsPerformanceGate)
        {
            exitHoldsPerformanceGate = await performanceTransitionGate.WaitAsync(timeout);
        }
        return exitHoldsPerformanceGate;
    }

    /// <summary>
    /// For App.OnExit, which must not wait: true when no performance change can still be
    /// writing, so the exit restores cannot race one. Takes the gate if it is free and keeps it.
    /// </summary>
    public bool TryClaimForExitRecovery()
    {
        if (!exitHoldsPerformanceGate)
        {
            exitHoldsPerformanceGate = performanceTransitionGate.Wait(0);
        }
        return exitHoldsPerformanceGate;
    }

    private string CurrentPowerLimitKey => SelectedProfileId switch
    {
        "turbo" => $"turbo:{SelectedTurboStrategy}",
        "custom" => $"custom:{SelectedCustomProfileIndex}",
        _ => $"{SelectedProfileId}:1"
    };

    private void UpdatePerformanceReadback(PerformanceSchedule? readback)
    {
        if (readback is null)
        {
            return;
        }

        livePerformanceReadbackText = CanEditPowerLimits && readback.Cpu is not null
            ? FormatLivePerformanceReadback(readback.Cpu, readback.Boost)
            : null;
        if (readback.Frequency is { } frequency) ShowFrequencyReadback(frequency);
        RefreshPerformanceProperties();
    }

    /// <summary>Shows the profile's own cap. Nothing carries over from the profile shown before.</summary>
    private void SwitchFrequencyDraftForCurrentProfile()
    {
        var draft = FrequencyDraftFor(CurrentPowerLimitKey);
        isProcessorFrequencyLimitEnabled = draft.Enabled;
        selectedMaximumProcessorFrequencyMhz = draft.PerformanceMhz;
        isSeparateCoreFrequencyLimitEnabled = CanSeparateCoreFrequencyLimits && draft.Separate && draft.PerformanceMhz is not null;
        selectedMaximumEfficiencyCoreFrequencyMhz = draft.EfficiencyMhz ?? draft.PerformanceMhz ?? MaximumFrequencyCapMhz;
        OnPropertyChanged(nameof(IsProcessorFrequencyLimitEnabled));
        OnPropertyChanged(nameof(IsSeparateCoreFrequencyLimitEnabled));
        // A slider clamps its value to its range and the binding writes that back. So the notch is added before
        // the slider moves onto it, and taken away only after the slider has left it.
        if (draft.PerformanceMhz is null) OnPropertyChanged(nameof(ProcessorFrequencySliderMaximum));
        NotifyProcessorFrequencyCap();
        if (draft.PerformanceMhz is not null) OnPropertyChanged(nameof(ProcessorFrequencySliderMaximum));
        OnPropertyChanged(nameof(SelectedMaximumEfficiencyCoreFrequencyMhz));
    }

    /// <returns>Whether the Windows frequency policy held, apart from the overall message.</returns>
    /// <returns>Whether the frequency held, whether everything did, and what to say.</returns>
    private async Task<(bool FrequencyHeld, bool Held, string Message)> VerifyPerformancePolicyStabilityAsync(
        PerformanceSchedule expected,
        CancellationToken cancellationToken)
    {
        await verificationDelay(TimeSpan.FromSeconds(1), cancellationToken);
        var cpu = await cpuPolicyController!.ReadCpuPolicyAsync(cancellationToken);
        var boost = await boostController!.ReadAsync(cancellationToken);
        // Expected is a readback, which always holds the frequency.
        var frequency = frequencyLimitController is null
            ? expected.Frequency ?? ProcessorFrequencyLimitPolicy.Uniform(0)
            : await frequencyLimitController.ReadAsync(cancellationToken);
        var cpuChanged = expected.Cpu is not null && cpu != expected.Cpu;
        if (cpuChanged || boost != expected.Boost || frequency != expected.Frequency)
        {
            var cpuText = cpu is null
                ? "PL1 / PL2 回读不可用"
                : $"PL1 {cpu.Pl1Watts} W · PL2 {cpu.Pl2Watts} W";
            var powerText = expected.Cpu is null ? "OEM 预设 PL 未写入" : cpuText;
            return (frequency == expected.Frequency, false,
                $"写入后被覆盖 · {powerText} · Boost {BoostModeLabel(boost.AcMode)} · {FormatFrequencyReadback(frequency)}");
        }
        return (true, true, expected.Cpu is null
            ? "Boost 与 Windows 频率策略已应用、回读，并在 1 秒复查后保持不变；OEM 预设 PL 未写入。"
            : "整套性能策略已应用、回读，并在 1 秒复查后保持不变。");
    }

    /// <summary>
    /// A P/E summary only when it is unambiguous: Windows' classes map onto P- and E-cores,
    /// the E-core classes agree, and AC equals battery. Anything else shows the raw values.
    /// </summary>
    private string FormatFrequencyReadback(ProcessorFrequencyLimitPolicy frequency)
    {
        var raw = $"频率回读 · C0 {frequency.AcMaximumMhz} · C1 {frequency.AcClass1MaximumMhz} · C2 {frequency.AcClass2MaximumMhz} MHz";
        if (!frequency.AcMatchesDc())
        {
            return $"频率回读 · 接电 C0 {frequency.AcMaximumMhz} · C1 {frequency.AcClass1MaximumMhz} · C2 {frequency.AcClass2MaximumMhz} MHz · " +
                   $"电池 C0 {frequency.DcMaximumMhz} · C1 {frequency.DcClass1MaximumMhz} · C2 {frequency.DcClass2MaximumMhz} MHz";
        }

        if (processorCoreClasses is not { CanLimitSeparately: true } classes)
        {
            return raw;
        }

        var efficiencyValues = classes.EfficiencyClasses.Select(frequency.AcMaximumMhzForClass).Distinct().ToArray();
        if (efficiencyValues.Length != 1)
        {
            return raw;
        }

        var performance = frequency.AcMaximumMhzForClass(classes.PerformanceClass);
        var efficiency = efficiencyValues[0];
        return performance == efficiency
            ? $"频率回读 · {FrequencyCapText(performance)}"
            : $"频率回读 · P 核 {FrequencyCapText(performance)} · E 核 {FrequencyCapText(efficiency)}";
    }

    private static string FrequencyCapText(uint mhz) => mhz == 0 ? "不限" : $"{mhz} MHz";

    private void LoadSavedPerformanceProfiles(ApplicationSettings settings)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, profile) in settings.PerformanceProfiles ?? Enumerable.Empty<KeyValuePair<string, PerformanceProfileSettings>>())
        {
            if (profile.Pl1Watts is < 5 or > 250 ||
                profile.Pl2Watts is < 5 or > 250 ||
                profile.Pl1Watts > profile.Pl2Watts ||
                !Enum.IsDefined(profile.BoostMode))
            {
                continue;
            }
            // A placeholder saved with Boost and the cap is not the profile's PL: its readback, or the placeholder
            // again, stands in for it, as for a profile never saved.
            if (!profile.PowerLimitsPlaceholder)
            {
                powerDraftsByProfile[key] = new(null, profile.Pl1Watts, profile.Pl2Watts);
                ClearPowerPlaceholder(key);
            }
            boostDraftsByProfile[key] = profile.BoostMode;
            frequencyDrafts[key] = FrequencyDraftFromSettings(key, profile);
            loaded.Add(key);
        }
        // Only the frequency choice: the profile's PL and Boost stay as nothing saved them.
        foreach (var (key, choice) in settings.FrequencyOnlyProfiles ?? Enumerable.Empty<KeyValuePair<string, FrequencyOnlyProfileSettings>>())
        {
            if (!loaded.Contains(key)) frequencyDrafts[key] = FrequencyDraftFromSettings(key, choice);
        }
    }

    /// <summary>
    /// A profile as saved. Files from before V1.1.0 hold only the cap in effect: a value is on, and 0 is off or never
    /// set. A value such a file cleared cannot be brought back, so that profile shows its first-use draft.
    /// </summary>
    private static FrequencyDraft FrequencyDraftFromSettings(string key, PerformanceProfileSettings profile) =>
        profile.MaximumProcessorFrequencyConfigured
            ? SavedFrequencyDraft(key, profile.MaximumProcessorFrequencyMhz, profile.EfficiencyCoreMaximumFrequencyMhz,
                profile.FrequencyLimitEnabled, profile.FrequencyLimitDraftMhz, profile.SeparateCoreFrequencyLimits,
                profile.EfficiencyCoreFrequencyLimitDraftMhz)
            : FirstUseFrequencyDraft(key);

    private static FrequencyDraft FrequencyDraftFromSettings(string key, FrequencyOnlyProfileSettings choice) =>
        SavedFrequencyDraft(key, 0, 0, choice.FrequencyLimitEnabled, choice.FrequencyLimitDraftMhz,
            choice.SeparateCoreFrequencyLimits, choice.EfficiencyCoreFrequencyLimitDraftMhz);

    /// <param name="inEffectMhz">The cap in effect, as older builds kept it: 0 while off.</param>
    /// <param name="draftMhz">The cap kept while off, 0 for "不限"; null in files from older builds.</param>
    private static FrequencyDraft SavedFrequencyDraft(string key, int inEffectMhz, int inEffectEfficiencyMhz,
        bool? enabled, int? draftMhz, bool? separate, int? efficiencyDraftMhz)
    {
        static int? Cap(int? mhz) => mhz is >= MinimumFrequencyCapMhz and <= MaximumFrequencyCapMhz ? mhz : null;
        var inEffect = Cap(inEffectMhz);
        var performance = draftMhz is 0
            ? null
            : Cap(draftMhz) ?? inEffect ?? FirstUseFrequencyDraft(key).PerformanceMhz;
        var efficiency = Cap(efficiencyDraftMhz) ?? Cap(inEffectEfficiencyMhz);
        var split = (separate ?? Cap(inEffectEfficiencyMhz) is not null) && performance is not null && efficiency is not null;
        return new(true, enabled ?? inEffect is not null, performance, split, efficiency);
    }

    /// <summary>
    /// The old fields hold what older builds apply: the cap in effect, 0 while it is off or "不限". The new ones keep
    /// the rest. A profile whose cap was never switched leaves all of them unset, so it keeps its first-use draft.
    /// </summary>
    private static PerformanceProfileSettings WithFrequency(PerformanceProfileSettings profile, FrequencyDraft frequency)
    {
        if (!frequency.Configured)
        {
            return profile with
            {
                MaximumProcessorFrequencyMhz = 0, MaximumProcessorFrequencyConfigured = false,
                EfficiencyCoreMaximumFrequencyMhz = 0, FrequencyLimitEnabled = null, FrequencyLimitDraftMhz = null,
                SeparateCoreFrequencyLimits = null, EfficiencyCoreFrequencyLimitDraftMhz = null
            };
        }
        var inEffect = frequency.Enabled ? frequency.PerformanceMhz : null;
        return profile with
        {
            MaximumProcessorFrequencyMhz = inEffect ?? 0,
            MaximumProcessorFrequencyConfigured = true,
            // Kept even when the core types could not be read this time, so one failed read does not erase
            // separate P/E caps saved earlier.
            EfficiencyCoreMaximumFrequencyMhz = inEffect is not null && frequency.Separate ? frequency.EfficiencyMhz ?? 0 : 0,
            FrequencyLimitEnabled = frequency.Enabled,
            FrequencyLimitDraftMhz = frequency.PerformanceMhz ?? 0,
            SeparateCoreFrequencyLimits = frequency.Separate,
            EfficiencyCoreFrequencyLimitDraftMhz = frequency.EfficiencyMhz
        };
    }

    /// <returns>False when the settings could not be saved.</returns>
    private bool SavePerformanceProfile(PlatformModeSelection selection)
    {
        var key = PerformanceProfileKey(selection);
        var draft = GetPowerDraft(key);
        var profiles = SavedPerformanceProfiles();
        var boost = boostDraftsByProfile.TryGetValue(key, out var savedBoost)
            ? savedBoost
            : ProcessorBoostMode.Aggressive;
        // A placeholder is saved with the profile's Boost and cap, marked as such: after a restart it is neither
        // loaded nor written as the profile's PL.
        profiles[key] = WithFrequency(new(draft.Pl1Watts, draft.Pl2Watts, boost,
            PowerLimitsPlaceholder: IsPowerPlaceholder(key)), FrequencyDraftFor(key));
        // The profile's own entry holds its frequency choice from now on.
        return TrySaveSettings(applicationSettings with
        {
            PerformanceProfiles = profiles,
            FrequencyOnlyProfiles = FrequencyOnlyProfilesWithout(key)
        });
    }

    /// <summary>
    /// Only the profile's frequency choice. A profile saved before keeps its PL and Boost as they were. One never saved
    /// gets no PL or Boost at all: they would be values the user never chose, applied later as if saved.
    /// </summary>
    private bool SaveFrequencyChoice(string key)
    {
        var frequency = FrequencyDraftFor(key);
        var profiles = SavedPerformanceProfiles();
        if (profiles.TryGetValue(key, out var saved))
        {
            profiles[key] = WithFrequency(saved, frequency);
            return TrySaveSettings(applicationSettings with
            {
                PerformanceProfiles = profiles,
                FrequencyOnlyProfiles = FrequencyOnlyProfilesWithout(key)
            });
        }
        var choices = FrequencyOnlyProfilesWithout(key) ?? new(StringComparer.OrdinalIgnoreCase);
        if (frequency.Configured)
        {
            choices[key] = new(frequency.Enabled, frequency.PerformanceMhz ?? 0, frequency.Separate,
                frequency.EfficiencyMhz);
        }
        return TrySaveSettings(applicationSettings with { FrequencyOnlyProfiles = choices.Count == 0 ? null : choices });
    }

    private Dictionary<string, FrequencyOnlyProfileSettings>? FrequencyOnlyProfilesWithout(string key)
    {
        if (applicationSettings.FrequencyOnlyProfiles is not { } saved) return null;
        var choices = new Dictionary<string, FrequencyOnlyProfileSettings>(saved, StringComparer.OrdinalIgnoreCase);
        choices.Remove(key);
        return choices.Count == 0 ? null : choices;
    }

    private Dictionary<string, PerformanceProfileSettings> SavedPerformanceProfiles() =>
        applicationSettings.PerformanceProfiles is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(applicationSettings.PerformanceProfiles, StringComparer.OrdinalIgnoreCase);

    private CpuPowerLimitDraft GetCurrentPowerDraft()
        => GetPowerDraft(CurrentPowerLimitKey);

    private bool IsPowerPlaceholder(string key) => placeholderPl1.Contains(key) || placeholderPl2.Contains(key);

    private void MarkPowerPlaceholder(string key)
    {
        placeholderPl1.Add(key);
        placeholderPl2.Add(key);
    }

    private void ClearPowerPlaceholder(string key)
    {
        placeholderPl1.Remove(key);
        placeholderPl2.Remove(key);
    }

    /// <summary>
    /// The user set one of PL1/PL2 and the other is still the placeholder. The other is taken from this profile's PL
    /// as the scheduler reads it right after selecting the profile, only when the profile was already in effect and
    /// the pair stays in order: never from another profile, nor from a read made before that selection. The pair is
    /// for this write only: the draft and its marks stay as they are until it is written and read back, so a refused
    /// or failed apply leaves nothing of it behind.
    /// </summary>
    /// <returns>What to say when PL is not written, and how the scheduler completes the pair; neither when no single
    /// value is missing.</returns>
    private (string? Skipped, Func<CpuPolicy, CpuPolicy?>? Complete) PowerPairCompletion(
        string key, CpuPowerLimitDraft draft, PlatformModeSelection selection, PlatformModeSelection? inEffect)
    {
        var missingPl1 = placeholderPl1.Contains(key);
        if (missingPl1 == placeholderPl2.Contains(key)) return (null, null);
        var skipped = missingPl1 ? PowerPl1MissingMessage : PowerPl2MissingMessage;
        if (cpuPolicyController is null || inEffect is not { } known || !SameProfile(known, selection))
            return (skipped, null);
        // Taken now: the scheduler may complete the pair off the UI thread.
        var (setPl1, setPl2) = (draft.Pl1Watts, draft.Pl2Watts);
        return (skipped, live =>
        {
            var pl1 = missingPl1 ? live.Pl1Watts : setPl1;
            var pl2 = missingPl1 ? setPl2 : live.Pl2Watts;
            return pl1 is < 5 or > 250 || pl2 is < 5 or > 250 || pl1 > pl2 ? null : new CpuPolicy(pl1, pl2, null);
        });
    }

    /// <summary>
    /// A completed pair was written to its profile and read back: the value taken from the PL in effect becomes the
    /// profile's own. Only into the draft it was made from: once the user has set the other value too, or changed
    /// the one set, the draft stays as it is.
    /// </summary>
    private void AdoptCompletedPowerPair(string key, CpuPolicy pair)
    {
        var draft = GetPowerDraft(key);
        var missingPl1 = placeholderPl1.Contains(key);
        var missingPl2 = placeholderPl2.Contains(key);
        if (missingPl1 && !missingPl2 && draft.Pl2Watts == pair.Pl2Watts) draft.Pl1Watts = pair.Pl1Watts;
        else if (missingPl2 && !missingPl1 && draft.Pl1Watts == pair.Pl1Watts) draft.Pl2Watts = pair.Pl2Watts;
        else return;
        ClearPowerPlaceholder(key);
        RefreshPerformanceProperties();
    }

    private CpuPowerLimitDraft GetPowerDraft(string key)
    {
        if (powerDraftsByProfile.TryGetValue(key, out var draft))
        {
            return draft;
        }

        var readback = ResolvePowerReadback(key);
        draft = readback is null
            ? new(null, 45, 65)
            : CreatePowerDraft(readback);
        powerDraftsByProfile[key] = draft;
        // No OEM file and nothing saved: 45/65 only fills the editor until the user sets a value.
        if (readback is null) MarkPowerPlaceholder(key);
        return draft;
    }

    private CpuPowerLimitProfile? ResolvePowerReadback(string key)
    {
        if (powerReadbacksByProfile.TryGetValue(key, out var exact))
        {
            return exact;
        }

        if (key.StartsWith("turbo:", StringComparison.OrdinalIgnoreCase) &&
            powerReadbacksByProfile.TryGetValue("turbo:1", out var turbo))
        {
            return turbo;
        }

        return null;
    }

    private static CpuPowerLimitDraft CreatePowerDraft(CpuPowerLimitProfile readback)
    {
        var pl2 = Math.Clamp(readback.Pl2Watts, 5, 250);
        var pl1 = Math.Clamp(readback.Pl1Watts, 5, pl2);
        return new(readback, pl1, pl2);
    }

    private void RefreshPerformanceProperties()
    {
        OnPropertyChanged(nameof(SelectedPl1Watts));
        OnPropertyChanged(nameof(SelectedPl2Watts));
        OnPropertyChanged(nameof(IsPerformanceDraftValid));
        OnPropertyChanged(nameof(IsPerformanceApplyEnabled));
        OnPropertyChanged(nameof(PerformanceReadbackText));
        OnPropertyChanged(nameof(PerformanceValidationText));
        OnPropertyChanged(nameof(SelectedProcessorBoostMode));
    }

    private string FormatLivePerformanceReadback(CpuPolicy cpu, ProcessorBoostPolicy boost) =>
        $"GCU 配置回读 · PL1 {cpu.Pl1Watts} W · PL2 {cpu.Pl2Watts} W · Boost {BoostModeLabel(boost.AcMode)}";

    private string BoostModeLabel(ProcessorBoostMode mode) =>
        ProcessorBoostModes.First(option => option.Mode == mode).Label;

    private void SwitchFanDraftForCurrentProfile()
    {
        var key = CurrentFanCurveKey;
        if (fanDraftsByProfile.TryGetValue(key, out var draft))
        {
            fanDraft = draft;
            fanReadback = fanReadbacksByProfile.TryGetValue(key, out var readback)
                ? readback
                : null;
            return;
        }

        if (!IsCustomProfileSelected)
        {
            fanReadback = null;
            fanDraft = CreateOemFanReference(key);
            fanDraftsByProfile[key] = fanDraft;
            ShowStatus(HomeDrawer.Fan, $"{CurrentFanProfileLabel.Replace("当前：", string.Empty)} · 风扇曲线仅供参考", PageStatusKind.Ready);
            return;
        }

        // A custom slot without its own readback has no safe editable baseline.
        fanDraft = null;
        fanReadback = null;
        ShowStatus(HomeDrawer.Fan, "当前方案的风扇设置待读取，请重新打开风扇调整。", PageStatusKind.Attention);
        OnPropertyChanged(nameof(CanEditFanSettings));
        OnPropertyChanged(nameof(IsFanApplyEnabled));
    }

    private static FanCurveTable CreateOemFanReference(string key)
    {
        var visibleTemperatures = new[] { 40, 48, 52, 56, 60, 64, 68, 72, 76, 80, 85 };
        var duties = key.ToLowerInvariant() switch
        {
            "office" => new[] { 0, 25, 30, 35, 40, 45, 50, 60, 70, 80, 100 },
            "balanced" => new[] { 0, 30, 35, 40, 50, 55, 60, 70, 80, 90, 100 },
            "turbo:quiet" => new[] { 0, 31, 36, 41, 51, 56, 61, 71, 81, 91, 100 },
            "turbo:highefficiency" => new[] { 0, 35, 40, 45, 55, 60, 65, 75, 85, 94, 100 },
            _ => new[] { 0, 30, 35, 40, 50, 55, 60, 70, 80, 90, 100 }
        };

        var points = visibleTemperatures
            .Select((temperature, index) => new FanCurvePoint(
                index,
                temperature,
                index == 0 ? temperature : Math.Max(0, temperature - 3),
                duties[index]))
            .Concat(Enumerable.Range(visibleTemperatures.Length, 5)
                .Select(index => new FanCurvePoint(index, 255, 255, 100)))
            .ToArray();
        return new($"{key} reference", true, points, points.ToArray());
    }

    private void ValidateFanDraft()
    {
        var validation = fanDraft is null
            ? new FanCurveValidationResult(false, ["No curve loaded."])
            : FanCurveValidator.Validate(fanDraft);
        IsFanCurveValid = validation.IsValid;
        if (!validation.IsValid && fanDraft is not null)
        {
            ShowStatus(HomeDrawer.Fan, "曲线校验未通过 · 请检查递增关系与末端 100%", PageStatusKind.Attention);
        }
    }

    private static FanCurveTable CloneTable(FanCurveTable table) => table with
    {
        Cpu = table.Cpu.ToArray(),
        Gpu = table.Gpu.ToArray()
    };

    private static string FormatTemperature(double temperature) =>
        $"{Math.Round(temperature):0}°C";

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed record LightingLocalTarget(
        LightingZoneConfiguration Configuration,
        DateTimeOffset ExpiresAt);

    private sealed class NullSettingsStore : IApplicationSettingsStore
    {
        public static NullSettingsStore Instance { get; } = new();

        public ApplicationSettings Load() => new();

        public void Save(ApplicationSettings settings)
        {
        }
    }

    private sealed class NullStartupRegistration : IStartupRegistration
    {
        public static NullStartupRegistration Instance { get; } = new();

        public bool IsEnabled() => false;

        public void SetEnabled(bool enabled)
        {
        }
    }
}
