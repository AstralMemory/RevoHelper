using System.Globalization;
using System.Reflection;
using RevoHelper.App.Lifecycle;
using RevoHelper.App.Presentation;
using RevoHelper.App.Settings;
using RevoHelper.Core.Control;
using RevoHelper.Core.Dashboard;
using RevoHelper.Core.Hardware;

namespace RevoHelper.App.Tests.Presentation;

// The AMD Curve Optimizer Beta card: one request per click, never queued, never on its own.
public sealed partial class MainWindowViewModelTests
{
    private static readonly DateTimeOffset AmdCurveNow = new(2026, 12, 13, 6, 3, 0, TimeSpan.Zero);

    [Fact]
    public void AmdCurveCard_IsShownOnlyOnAListedMachineInTheMainProcess()
    {
        var factoryCalls = 0;
        IAmdCurveControl Factory(MachineIdentity _) { factoryCalls++; return new FakeAmdCurve(); }

        var intel = CreateAmdCurveViewModel(CreateDashboard(), Factory);
        var withoutFactory = CreateAmdCurveViewModel(AmdCurveDashboard(), null);
        var listed = CreateAmdCurveViewModel(AmdCurveDashboard(), Factory);
        var otherBrand = CreateAmdCurveViewModel(AmdCurveDashboard(manufacturer: "Contoso", product: "Laptop 16"), Factory);

        Assert.False(intel.IsAmdCurveCardVisible);
        Assert.Equal("调整后自动应用", intel.PerformanceApplyHintText);
        Assert.False(withoutFactory.IsAmdCurveCardVisible);
        Assert.False(otherBrand.IsAmdCurveCardVisible);
        Assert.True(listed.IsAmdCurveCardVisible);
        Assert.Equal("其他设置自动应用，AMD 曲线需手动应用", listed.PerformanceApplyHintText);
        // Showing the card or opening the drawer reads nothing.
        listed.OpenPerformance();
        Assert.Equal(0, factoryCalls);
        Assert.Equal("尚未读取当前值。", listed.AmdCurveStatusText);
        Assert.False(listed.HasAmdCurveLastCheck);
    }

    [Fact]
    public void AmdCurveDraft_IsClampedAndNegativeValuesNeedTheRiskSwitch()
    {
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => new FakeAmdCurve());

        Assert.Equal(0, vm.AmdCurveDraftSteps);
        Assert.Equal("0 步", vm.AmdCurveDraftText);
        Assert.Equal("请求零偏移。不能保证恢复 BIOS 原来的曲线。", vm.AmdCurveRiskText);
        Assert.True(vm.CanApplyAmdCurve);

        vm.AmdCurveDraftSteps = -12;
        Assert.Equal("−12 步", vm.AmdCurveDraftText);
        Assert.Equal("未在 AMD 笔记本上实测。当前请求 −12 步。可能死机、重启或丢失未保存的数据。请先保存工作。", vm.AmdCurveRiskText);
        Assert.False(vm.CanApplyAmdCurve);
        vm.AmdCurveRiskAcknowledged = true;
        Assert.True(vm.CanApplyAmdCurve);

        vm.AmdCurveDraftSteps = -40;
        Assert.Equal(-30, vm.AmdCurveDraftSteps);
        vm.AmdCurveDraftSteps = 5;
        Assert.Equal(0, vm.AmdCurveDraftSteps);
    }

    [Fact]
    public async Task AmdCurveApply_SendsTheDraftOnce_AndShowsWhatTheControllerFound()
    {
        var fake = new FakeAmdCurve
        {
            Respond = request => AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.Verified,
                "已核对：16/16 核两轮均返回 −5 步。只确认处理器返回的步数，不代表实际降压或稳定。", AmdCurveUniformReading(-5), writeStarted: true)
        };
        var log = new List<(string Area, string Message)>();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake, diagnostic: (area, message) => log.Add((area, message)));
        vm.AmdCurveDraftSteps = -5;

        await vm.ApplyAmdCurveAsync();
        Assert.Empty(fake.Requests);
        Assert.Equal("请先打开“我已保存工作，了解可能死机或丢失数据”开关。", vm.AmdCurveStatusText);

        vm.AmdCurveRiskAcknowledged = true;
        await vm.ApplyAmdCurveAsync();

        Assert.Equal([AmdCurveRequest.Apply(-5)], fake.Requests);
        Assert.Equal("已核对：16/16 核两轮均返回 −5 步。只确认处理器返回的步数，不代表实际降压或稳定。", vm.AmdCurveStatusText);
        Assert.Equal($"上次核对 16/16 核返回 −5 步 {LocalTime()}", vm.AmdCurveLastCheckText);
        Assert.Contains(log, entry => entry.Area == "amd-co" && entry.Message.StartsWith("amd-co op=Apply", StringComparison.Ordinal));
        Assert.False(vm.IsAmdCurveBusy);
    }

    [Fact]
    public void AmdCurveReset_OnlyMovesTheSlider()
    {
        var fake = new FakeAmdCurve();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);
        vm.AmdCurveDraftSteps = -9;

        vm.ResetAmdCurveDraft();

        Assert.Equal(0, vm.AmdCurveDraftSteps);
        Assert.Equal("滑块已归零，再点“应用”才生效。", vm.AmdCurveStatusText);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task AmdCurve_ASecondClickIsRefusedAndTheGateIsKeptUntilTheControllerReturns()
    {
        var hold = new TaskCompletionSource<AmdCurveOutcome>();
        var fake = new FakeAmdCurve { Hold = hold };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);

        var first = vm.ReadAmdCurveAsync();
        Assert.True(vm.IsAmdCurveBusy);
        Assert.False(vm.CanReadAmdCurve);
        Assert.Equal("正在读取处理器的曲线值…", vm.AmdCurveStatusText);
        await vm.ApplyAmdCurveAsync();
        Assert.Equal("上一项曲线操作还在进行，未重复发送。", vm.AmdCurveStatusText);
        Assert.Single(fake.Requests);

        // A hung driver call keeps every performance change out, the exit included, and is asked to stop.
        Assert.False(await vm.PrepareForExitAsync(TimeSpan.FromMilliseconds(50)));
        Assert.True(fake.Tokens[0].IsCancellationRequested);

        hold.SetResult(AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 0 步。", AmdCurveUniformReading(0)));
        await first;

        Assert.False(vm.IsAmdCurveBusy);
        Assert.True(await vm.PrepareForExitAsync(TimeSpan.FromMilliseconds(50)));
        Assert.False(vm.CanReadAmdCurve);
    }

    [Fact]
    public async Task AmdCurve_IsNotQueuedBehindAnotherPerformanceChange()
    {
        var fake = new FakeAmdCurve();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);
        var gate = (SemaphoreSlim)typeof(MainWindowViewModel)
            .GetField("performanceTransitionGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
        Assert.True(gate.Wait(0));
        try
        {
            await vm.ReadAmdCurveAsync();
        }
        finally
        {
            gate.Release();
        }

        Assert.Empty(fake.Requests);
        Assert.Equal("其他性能设置正在应用，未发送。请稍后再试。", vm.AmdCurveStatusText);
        Assert.False(vm.IsAmdCurveBusy);
    }

    [Fact]
    public async Task AmdCurve_AnUnexpectedFailureSaysNothingWasResentAndFreesTheGate()
    {
        var fake = new FakeAmdCurve { Respond = _ => throw new InvalidOperationException("test") };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);

        await vm.ApplyAmdCurveAsync();

        Assert.Equal("发送结果不明，未重发。请先读取当前值。", vm.AmdCurveStatusText);
        Assert.True(await vm.PrepareForExitAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task AmdCurve_AfterShutdownBeginsNothingIsSent()
    {
        var fake = new FakeAmdCurve();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);

        vm.BeginShutdown();
        await vm.ReadAmdCurveAsync();
        await vm.ApplyAmdCurveAsync();

        Assert.Empty(fake.Requests);
        Assert.False(vm.CanReadAmdCurve);
        Assert.False(vm.CanApplyAmdCurve);
    }

    [Fact]
    public async Task AmdCurve_TheLastReadingIsMarkedOldAfterSleepOrAProfileChange()
    {
        var fake = new FakeAmdCurve
        {
            Respond = request => AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 −3 步。", AmdCurveUniformReading(-3))
        };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);
        var note = typeof(MainWindowViewModel).GetMethod("NoteAmdTestConditionChange", BindingFlags.NonPublic | BindingFlags.Instance)!;

        note.Invoke(vm, null);
        Assert.False(vm.HasAmdCurveLastCheck);

        await vm.ReadAmdCurveAsync();
        var fresh = $"上次核对 16/16 核返回 −3 步 {LocalTime()}";
        Assert.Equal(fresh, vm.AmdCurveLastCheckText);

        note.Invoke(vm, null);
        Assert.Equal(fresh + "（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText);
        Assert.Single(fake.Requests);

        await vm.ReadAmdCurveAsync();
        Assert.Equal(fresh, vm.AmdCurveLastCheckText);
    }

    [Fact]
    public async Task AmdCurve_AReadingThatReturnsAfterAConditionChangeIsOnlyHistory()
    {
        var session = new FakeAmdCurveSession { Notice = AmdCurveStartupNotice.AbnormalExit };
        var fake = new FakeAmdCurve
        {
            Respond = request => AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.ReadIncomplete,
                "15/16 核返回可辨认且两轮一致的读数，结果未确认。", null)
        };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake, session);
        var note = typeof(MainWindowViewModel).GetMethod("NoteAmdTestConditionChange", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await vm.ReadAmdCurveAsync();

        var hold = new TaskCompletionSource<AmdCurveOutcome>();
        fake.Hold = hold;
        var reading = vm.ReadAmdCurveAsync();
        note.Invoke(vm, null);
        hold.SetResult(AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 −3 步。", AmdCurveUniformReading(-3)));
        await reading;

        // Kept as an old reading; the reminder from the last run stays.
        Assert.Equal($"上次核对 16/16 核返回 −3 步 {LocalTime()}（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText);
        Assert.True(vm.HasAmdCurveNotice);
        Assert.Equal(0, session.Acknowledged);

        // Even over a fresh reading, a late one never clears the mark.
        fake.Hold = null;
        fake.Respond = null;
        await vm.ReadAmdCurveAsync();
        Assert.Equal($"上次核对 16/16 核返回 0 步 {LocalTime()}", vm.AmdCurveLastCheckText);
        hold = new TaskCompletionSource<AmdCurveOutcome>();
        fake.Hold = hold;
        reading = vm.ReadAmdCurveAsync();
        await vm.OnDesktopReturnAsync("display on");
        hold.SetResult(AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 −3 步。", AmdCurveUniformReading(-3)));
        await reading;
        Assert.EndsWith("（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AmdCurve_ANewIdentityStopsAnOperationThatHasNotSentAndKeepsItsResultAsHistory()
    {
        var session = new FakeAmdCurveSession { Notice = AmdCurveStartupNotice.AbnormalExit };
        var hold = new TaskCompletionSource<AmdCurveOutcome>();
        var created = new List<MachineIdentity>();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), identity =>
        {
            created.Add(identity);
            return created.Count == 1 ? new FakeAmdCurve { Hold = hold } : new FakeAmdCurve();
        }, session);

        var reading = vm.ReadAmdCurveAsync();
        var first = (FakeAmdCurve)typeof(MainWindowViewModel)
            .GetField("amdCurve", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
        vm.UpdateDashboard(AmdCurveDashboard(bios: "N.1.08"));

        // The operation is asked to stop; the gate stays held until the controller returns.
        Assert.True(first.Tokens[0].IsCancellationRequested);
        Assert.True(vm.IsAmdCurveBusy);
        hold.SetResult(AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 −3 步。", AmdCurveUniformReading(-3)));
        await reading;

        Assert.EndsWith("（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText, StringComparison.Ordinal);
        Assert.True(vm.HasAmdCurveNotice);
        Assert.Equal(0, session.Acknowledged);
        await vm.ReadAmdCurveAsync();
        Assert.Equal(2, created.Count);
        Assert.Equal("N.1.08", created[1].BiosVersion);
    }

    [Fact]
    public async Task AmdCurve_ASwitchOrSettingsCommitIsRefusedNotQueuedBehindAHungCurveOperation()
    {
        var hold = new TaskCompletionSource<AmdCurveOutcome>();
        var platform = new RecordingPlatformModeController(new(PlatformMode.Office));
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => new FakeAmdCurve { Hold = hold }, platform: platform);

        var reading = vm.ReadAmdCurveAsync();
        var switching = vm.ApplyPlatformProfileAsync("balanced", CancellationToken.None);
        Assert.True(switching.IsCompleted);
        Assert.False(await switching);
        Assert.Equal("AMD 曲线操作还在进行，未切换档位。请稍后再试。", vm.StatusMessage);
        Assert.False(vm.IsPlatformSwitchPending);

        var commit = vm.ApplyPerformancePolicyAsync(CancellationToken.None);
        Assert.True(commit.IsCompleted);
        Assert.Equal("AMD 曲线操作还在进行，性能设置未应用。请稍后再试。", vm.StatusMessage);

        hold.SetResult(AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 0 步。", AmdCurveUniformReading(0)));
        await reading;
        // Nothing that was refused runs late.
        Assert.Equal(0, platform.ApplyCalls);
    }

    [Theory]
    [InlineData("曲线读数与上一次请求不符，已停止接管，未发送。")]
    [InlineData("上一次请求已按当前读数核对，本次未发送。请再点一次“应用”。")]
    [InlineData("AMD 曲线操作还在进行，未切换档位。请稍后再试。")]
    [InlineData("AMD 曲线操作还在进行，性能设置未应用。请稍后再试。")]
    [InlineData("上次核对 16/16 核返回 −3 步 14:03（之后状态可能已变化，需重新读取）")]
    [InlineData("上次核对：各核心返回的值不同 14:03（之后状态可能已变化，需重新读取）")]
    [InlineData("按步统一调整所有核心的电压-频率曲线。负值请求下调曲线，实际效果取决于固件。只在点“应用”时发送一次，不会自动重试；重启后本程序不会重新应用。请勿与 BIOS 或其他工具设置的曲线混用。")]
    public void AmdCurve_NewMessagesHaveEnglish(string chinese)
    {
        var english = UiTextCatalog.Translate(chinese, "en-US");

        Assert.NotEqual(chinese, english);
        Assert.DoesNotMatch(@"[\u4e00-\u9fff]", english);
    }

    [Fact]
    public async Task AmdCurve_PerCoreAndIncompleteReadingsAreShownAsSuch()
    {
        var outcomes = new Queue<AmdCurveOutcome>(
        [
            AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "各核心返回的值不同（逐核设置）。",
                AmdCurveReading(-5, -5, -5, -5, -5, -5, -5, -5, 0, 0, 0, 0, 0, 0, 0, 0)),
            AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadIncomplete, "15/16 核返回可辨认且两轮一致的读数，结果未确认。",
                AmdCurveReading([-5, -5, -5, -5, -5, -5, -5, -5, -5, -5, -5, -5, -5, -5, -5, null]))
        ]);
        var fake = new FakeAmdCurve { Respond = _ => outcomes.Dequeue() };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake);

        await vm.ReadAmdCurveAsync();
        Assert.Equal($"上次核对：各核心返回的值不同 {LocalTime()}", vm.AmdCurveLastCheckText);

        await vm.ReadAmdCurveAsync();
        // An incomplete reading never replaces the last complete one.
        Assert.Equal("15/16 核返回可辨认且两轮一致的读数，结果未确认。", vm.AmdCurveStatusText);
        Assert.Equal($"上次核对：各核心返回的值不同 {LocalTime()}", vm.AmdCurveLastCheckText);
    }

    [Fact]
    public async Task AmdCurve_TheReminderFromTheLastRunStaysUntilACompletedRead()
    {
        var session = new FakeAmdCurveSession { Notice = AmdCurveStartupNotice.AbnormalExit };
        var outcomes = new Queue<AmdCurveOutcome>(
        [
            AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadIncomplete, "0/16 核返回可辨认且两轮一致的读数，结果未确认。", null),
            AmdCurveOutcomeFor(AmdCurveRequest.Read(), AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 0 步。", AmdCurveUniformReading(0))
        ]);
        var fake = new FakeAmdCurve { Respond = _ => outcomes.Dequeue() };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake, session);

        Assert.Equal([("9955HX", "1Ah/44h/0 pkg0")], session.Inspected);
        Assert.True(vm.HasAmdCurveNotice);
        Assert.Equal("上次调校后未正常退出，原因未知。未自动重试，请先检查当前值。", vm.AmdCurveNoticeText);

        await vm.ReadAmdCurveAsync();
        Assert.True(vm.HasAmdCurveNotice);
        Assert.Equal(0, session.Acknowledged);

        await vm.ReadAmdCurveAsync();
        Assert.False(vm.HasAmdCurveNotice);
        Assert.Equal(1, session.Acknowledged);
    }

    [Fact]
    public async Task AmdCurve_AWriteOfThisRunReplacesTheOldReminderWithoutAcknowledgingIt()
    {
        var session = new FakeAmdCurveSession { Notice = AmdCurveStartupNotice.UnfinishedRecord };
        var fake = new FakeAmdCurve
        {
            Respond = request => AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.AcceptedUnverified,
                "已接收，未核对：0/16 核两轮返回 0 步。未重发，请先读取当前值。", null, writeStarted: true)
        };
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), _ => fake, session);
        Assert.Equal("上次调校的结果没有记录完整。未自动重试，请先检查当前值。", vm.AmdCurveNoticeText);

        await vm.ApplyAmdCurveAsync();

        Assert.False(vm.HasAmdCurveNotice);
        Assert.Equal(0, session.Acknowledged);
    }

    [Fact]
    public void AmdCurve_NoRecordIsInspectedOnAnUnlistedMachine()
    {
        var session = new FakeAmdCurveSession { Notice = AmdCurveStartupNotice.AbnormalExit };

        var vm = CreateAmdCurveViewModel(CreateDashboard(), _ => new FakeAmdCurve(), session);

        Assert.Empty(session.Inspected);
        Assert.False(vm.HasAmdCurveNotice);
    }

    [Fact]
    public async Task AmdCurve_ANewMachineIdentityGetsANewControllerAndMarksTheReadingOld()
    {
        var created = new List<MachineIdentity>();
        var vm = CreateAmdCurveViewModel(AmdCurveDashboard(), identity =>
        {
            created.Add(identity);
            return new FakeAmdCurve
            {
                Respond = request => AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 0 步。", AmdCurveUniformReading(0))
            };
        });

        await vm.ReadAmdCurveAsync();
        await vm.ReadAmdCurveAsync();
        Assert.Single(created);

        vm.UpdateDashboard(AmdCurveDashboard(bios: "N.1.08"));
        Assert.EndsWith("（之后状态可能已变化，需重新读取）", vm.AmdCurveLastCheckText, StringComparison.Ordinal);
        await vm.ReadAmdCurveAsync();

        Assert.Equal(2, created.Count);
        Assert.Equal("N.1.08", created[1].BiosVersion);
    }

    private static MainWindowViewModel CreateAmdCurveViewModel(
        HomeDashboard dashboard,
        Func<MachineIdentity, IAmdCurveControl>? factory,
        IAmdCurveSessionLog? session = null,
        Action<string, string>? diagnostic = null,
        RecordingPlatformModeController? platform = null) =>
        new(
            dashboard,
            new ApplicationSettings(),
            new RecordingSettingsStore(),
            new RecordingStartupRegistration(),
            platformModeController: platform,
            utcNow: () => AmdCurveNow,
            diagnostic: diagnostic,
            amdCurveFactory: factory,
            amdCurveSession: session);

    private static HomeDashboard AmdCurveDashboard(
        string manufacturer = "MECHREVO",
        string product = "CANGLONG 16 Pro",
        string bios = "N.1.07") =>
        HomeDashboardFactory.Create(
            new MachineIdentity(
                manufacturer,
                product,
                "CANGLONG Series",
                "AMD Ryzen 9 9955HX 16-Core Processor",
                bios,
                16,
                32,
                new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", 0x1A, 0x44, 0, 9, 0)),
            ["AMD Radeon(TM) 610M", "NVIDIA GeForce RTX 5070 Ti Laptop GPU"]);

    private static string LocalTime() => AmdCurveNow.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    private static AmdCurveReadSummary AmdCurveUniformReading(int steps) =>
        AmdCurveReading(Enumerable.Repeat<int?>(steps, 16).ToArray());

    private static AmdCurveReadSummary AmdCurveReading(params int?[] steps)
    {
        var positions = steps.Select((_, index) => (index / 8, index % 8)).ToList();
        var round = steps.Select((value, index) => new AmdCurveCoreValue(index / 8, index % 8, value, value is null ? "调用失败" : null)).ToList();
        return AmdCurveReadSummary.Combine(positions, round, round);
    }

    private static AmdCurveOutcome AmdCurveOutcomeFor(
        AmdCurveRequest request,
        AmdCurveOutcomeKind result,
        string reason,
        AmdCurveReadSummary? reading,
        bool writeStarted = false) =>
        new(
            request.Kind,
            result,
            AmdCurveStage.Completed,
            request.Kind == AmdCurveOperationKind.Apply ? request.TargetSteps : null,
            writeStarted,
            writeStarted,
            reading?.CountMatching(request.TargetSteps) ?? 0,
            reading?.TotalCores ?? 16,
            null,
            reason,
            reading,
            AmdCurveOwnership.None,
            $"amd-co op={request.Kind} result={result}");

    private sealed class FakeAmdCurve : IAmdCurveControl
    {
        public AmdCurveEligibility Eligibility { get; } =
            new(AmdCurveEligibilityStatus.Eligible, AmdCurveCatalog.FindSku("9955HX"), AmdCurveSeries.Canglong, [], "test");

        public bool IsBusy => false;

        public List<AmdCurveRequest> Requests { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Func<AmdCurveRequest, AmdCurveOutcome>? Respond { get; set; }

        public TaskCompletionSource<AmdCurveOutcome>? Hold { get; set; }

        public Task<AmdCurveOutcome> RunAsync(AmdCurveRequest request, CancellationToken cancellation = default)
        {
            Requests.Add(request);
            Tokens.Add(cancellation);
            if (Hold is not null) return Hold.Task;
            return Task.FromResult(Respond?.Invoke(request)
                ?? AmdCurveOutcomeFor(request, AmdCurveOutcomeKind.ReadCompleted, "16/16 核返回 0 步。", AmdCurveUniformReading(0)));
        }
    }

    private sealed class FakeAmdCurveSession : IAmdCurveSessionLog
    {
        public AmdCurveStartupNotice Notice { get; init; }

        public List<(string Sku, string Signature)> Inspected { get; } = [];

        public int Acknowledged { get; private set; }

        public int CleanExits { get; private set; }

        public AmdCurveStartupNotice Inspect(string sku, string cpuSignature)
        {
            Inspected.Add((sku, cpuSignature));
            return Notice;
        }

        public void MarkAcknowledged() => Acknowledged++;

        public void MarkCleanExit() => CleanExits++;
    }
}
