using System.Collections.Concurrent;
using System.Reflection;
using MQTTnet;
using RevoHelper.Core.Control;
using RevoHelper.Hardware.Windows.OemControl;
using RevoHelper.Hardware.Windows.OemStatus;

namespace RevoHelper.Hardware.Windows.Tests.OemStatus;

// S10 field test: a mode chosen in the official console never reached RevoHelper. The console sends its
// command on Fan/Control and need not ask for the status after it, so the service may announce nothing. The
// main session now watches Fan/Control and asks for the status until a fresh one shows the command's target.
public sealed class GcuModeCommandWatchTests
{
    private const string GetStatus = "{\"Action\":\"GETSTATUS\"}";
    private const string Office = """{"Action":"OPERATING_OFFICE_MODE","ProfileIndex":0}""";
    private const string Gaming = """{"Action":"OPERATING_GAMING_MODE","ProfileIndex":0}""";
    private const string Turbo = """{"Action":"OPERATING_TURBO_MODE","ProfileIndex":0}""";
    private const string Extreme = """{"Action":"SET_CPU_CORE_OFFSET_EXTREME","EXTREME":1}""";

    [Fact]
    public async Task OnlyTheMainSessionWatchesModeCommands()
    {
        await using (var main = await Session.StartAsync(Reads(400, 800, 1200)))
        {
            Assert.True(main.Fake.IsSubscribedTo("Fan/Control"));
            Assert.True(main.Fake.IsSubscribedTo("Fan/Status"));
        }
        await using (var bootWater = await Session.StartAsync(Reads(400, 800, 1200), GcuFrontendRole.BootWater))
        {
            Assert.False(bootWater.Fake.IsSubscribedTo("Fan/Control"));
            Assert.True(bootWater.Fake.IsSubscribedTo("Fan/Status"));
        }
    }

    [Fact]
    public async Task AnOfficialModeCommand_AsksForTheStatus_UntilAFreshStatusShowsItsTarget()
    {
        await using var session = await Session.StartAsync(Reads(30, 600, 1200));
        var beforeCommand = session.Fake.Count(GetStatus);

        await session.Fake.EmitAsync("Fan/Control", Gaming);
        Assert.True(session.Saw("OPERATING_GAMING_MODE", "seen"));
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) > beforeCommand);
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1,"GamingProfileIndex":0}""");

        // The status, not the command, drives the mode RevoHelper shows and syncs.
        Assert.True(session.Saw("OPERATING_GAMING_MODE", "confirmed"));
        Assert.Contains(session.Modes, mode => mode.Mode == PlatformMode.Balanced);
        var afterConfirmation = session.Fake.Count(GetStatus);
        await Task.Delay(1500);
        Assert.Equal(afterConfirmation, session.Fake.Count(GetStatus));
        Assert.DoesNotContain(session.Hints, hint => hint.Result.StartsWith("unconfirmed", StringComparison.Ordinal));
        Assert.Empty(session.Errors);
    }

    [Fact]
    public async Task AStatusWithoutTheTarget_KeepsAskingThreeTimes_ThenTheRoundEndsUnconfirmed()
    {
        await using var session = await Session.StartAsync(Reads(20, 60, 100));
        var beforeCommand = session.Fake.Count(GetStatus);

        await session.Fake.EmitAsync("Fan/Control", Turbo);
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1}""");
        await session.WaitForAsync(() => session.Saw("OPERATING_TURBO_MODE", "unconfirmed"));

        Assert.Equal(beforeCommand + 3, session.Fake.Count(GetStatus));
        Assert.False(session.Saw("OPERATING_TURBO_MODE", "confirmed"));
    }

    [Fact]
    public async Task FieldsKeptFromAnEarlierStatus_NeverConfirmACommand()
    {
        await using var session = await Session.StartAsync(Reads(400, 800, 1200));
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":2,"TurboProfileIndex":0}""");

        await session.Fake.EmitAsync("Fan/Control", Turbo);
        // A strategy-only update: merged with the status before it still says Turbo, but it says nothing
        // about the mode itself.
        await session.Fake.EmitFanStatusAsync("""{"Silent":1,"Extreme":0}""");
        Assert.Contains(session.Modes, mode => mode.Mode == PlatformMode.TurboQuiet);
        Assert.False(session.Saw("OPERATING_TURBO_MODE", "confirmed"));

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":2}""");
        Assert.True(session.Saw("OPERATING_TURBO_MODE", "confirmed"));
    }

    // S11 review: Balanced with a leftover Extreme flag, or both strategy flags at once, is not the Turbo strategy
    // the command chose. Taking it for one would stop the reads while the home page still showed the old mode.
    [Fact]
    public async Task AStrategyCommand_IsConfirmedOnlyByTurboWithThatStrategy_AndTheReadsGoOnUntilThen()
    {
        await using var session = await Session.StartAsync(Reads(30, 300, 600));
        var beforeCommand = session.Fake.Count(GetStatus);

        await session.Fake.EmitAsync("Fan/Control", Extreme);
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 1);
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1,"GamingProfileIndex":0,"Silent":0,"Extreme":1}""");
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":2,"TurboProfileIndex":0,"Silent":1,"Extreme":1}""");
        Assert.False(session.Saw("SET_CPU_CORE_OFFSET_EXTREME", "confirmed"));
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 2);

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":2,"TurboProfileIndex":0,"Silent":0,"Extreme":1}""");
        Assert.True(session.Saw("SET_CPU_CORE_OFFSET_EXTREME", "confirmed"));
        Assert.Equal(PlatformMode.TurboHigh, session.Modes.Last().Mode);
        Assert.Empty(session.Errors);
    }

    // S11 review: a Fan/Status answer carries no request id. A foreground read that starts after a background read
    // has asked waits for that answer, then asks itself, so it never takes the older answer for its own.
    [Fact]
    public async Task AForegroundReadStartingAfterABackgroundRead_AsksAfterItsAnswer_AndTakesItsOwn()
    {
        await using var session = await Session.StartAsync(Reads(30, 5000, 9000));
        var beforeCommand = session.Fake.Count(GetStatus);
        await session.Fake.EmitAsync("Fan/Control", Gaming);
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 1);

        var foreground = session.Source.ReadStatusAsync(CancellationToken.None).AsTask();
        await Task.Delay(100);
        Assert.Equal(beforeCommand + 1, session.Fake.Count(GetStatus));
        // The background read's answer, from before the switch took effect.
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":0}""");
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 2);
        Assert.False(foreground.IsCompleted);

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1}""");
        Assert.Equal(1, (await foreground).OperatingMode);
        Assert.True(session.Saw("OPERATING_GAMING_MODE", "confirmed"));
        Assert.Empty(session.Errors);
    }

    // S11 review: a newer command ends the round's remaining reads, but a request already sent is still with the
    // service. Its answer window stays held, so neither the waiting foreground read nor the new round asks until
    // that answer is in.
    [Fact]
    public async Task ACommandThatReplacesTheRound_LeavesTheSentReadsAnswerWindowHeld()
    {
        await using var session = await Session.StartAsync(Reads(30, 5000, 9000));
        var beforeCommand = session.Fake.Count(GetStatus);
        await session.Fake.EmitAsync("Fan/Control", Gaming);
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 1);
        var foreground = session.Source.ReadStatusAsync(CancellationToken.None).AsTask();

        await session.Fake.EmitAsync("Fan/Control", Turbo);
        await Task.Delay(100);
        Assert.Equal(beforeCommand + 1, session.Fake.Count(GetStatus));
        // The first read's late answer, from before either switch.
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":0}""");
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 2);
        Assert.False(foreground.IsCompleted);

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":2}""");
        Assert.Equal(2, (await foreground).OperatingMode);
        Assert.True(session.Saw("OPERATING_TURBO_MODE", "confirmed"));
        Assert.Empty(session.Errors);
    }

    [Fact]
    public async Task ABackgroundReadWithoutAnAnswer_HoldsAForegroundReadOnlyBriefly()
    {
        await using var session = await Session.StartAsync(Reads(30, 5000, 9000));
        var beforeCommand = session.Fake.Count(GetStatus);
        await session.Fake.EmitAsync("Fan/Control", Gaming);
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 1);

        var held = System.Diagnostics.Stopwatch.StartNew();
        var foreground = session.Source.ReadStatusAsync(CancellationToken.None).AsTask();
        await session.WaitForAsync(() => session.Fake.Count(GetStatus) == beforeCommand + 2);
        Assert.InRange(held.ElapsedMilliseconds, 0, 1500); // This session's operation timeout, 500 ms, bounds the hold.

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1}""");
        Assert.Equal(1, (await foreground).OperatingMode);
        Assert.Equal(1, session.Fake.Connects);
        Assert.Empty(session.Errors);
    }

    [Fact]
    public async Task TwoQuickCommands_FollowOnlyTheLast_AndTheReplacedRoundSendsNothingLate()
    {
        await using var session = await Session.StartAsync(Reads(300, 600, 900));
        var beforeCommands = session.Fake.Count(GetStatus);

        await session.Fake.EmitAsync("Fan/Control", Office);
        await session.Fake.EmitAsync("Fan/Control", Gaming);
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":0}""");
        Assert.DoesNotContain(session.Hints, hint => hint.Result == "confirmed");
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1}""");
        Assert.True(session.Saw("OPERATING_GAMING_MODE", "confirmed"));

        await Task.Delay(1200);
        Assert.Equal(beforeCommands, session.Fake.Count(GetStatus));
        Assert.DoesNotContain(session.Hints, hint => hint.Action == "OPERATING_OFFICE_MODE" && hint.Result != "seen");
    }

    [Fact]
    public async Task OtherFanControlTraffic_AndARetainedCommand_AreNoHint()
    {
        await using var session = await Session.StartAsync(Reads(20, 40, 60));
        var before = session.Fake.Count(GetStatus);

        foreach (var payload in new[]
                 {
                     GetStatus,
                     """{"Action":"SET_OPERATING_MODE_DETAIL","PL1":"45"}""",
                     """{"Action":"operating_office_mode"}""",
                     """{"Action":5}""",
                     "[1,2]",
                     "not json"
                 })
        {
            await session.Fake.EmitAsync("Fan/Control", payload);
        }
        await session.Fake.EmitAsync("Fan/Control", Gaming, retain: true);
        await Task.Delay(300);

        Assert.Empty(session.Hints);
        Assert.Equal(before, session.Fake.Count(GetStatus));
        Assert.Empty(session.Errors);
    }

    [Fact]
    public async Task ADisconnectOrExit_LeavesNoReadToBeSentLate()
    {
        var session = await Session.StartAsync(Reads(150, 300, 450));
        var fake = session.Fake;
        await fake.EmitAsync("Fan/Control", Office);
        var beforeExit = fake.Count(GetStatus);

        await session.DisposeAsync();
        await Task.Delay(700);

        Assert.Equal(beforeExit, fake.Count(GetStatus));
        Assert.DoesNotContain(session.Hints, hint => hint.Result.StartsWith("unconfirmed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AReadIsSkippedWhileAForegroundReadbackWaits_WhoseAnswerConfirmsTheCommand()
    {
        await using var session = await Session.StartAsync(Reads(60, 2000, 4000));
        var foreground = session.Source.ReadStatusAsync(CancellationToken.None).AsTask();
        var beforeCommand = session.Fake.Count(GetStatus);

        await session.Fake.EmitAsync("Fan/Control", Gaming);
        await Task.Delay(300);
        Assert.Equal(beforeCommand, session.Fake.Count(GetStatus));

        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1}""");
        Assert.Equal(1, (await foreground).OperatingMode);
        Assert.True(session.Saw("OPERATING_GAMING_MODE", "confirmed"));
    }

    [Fact]
    public async Task ThisAppsOwnSwitch_IsConfirmedByItsOwnReadback_WithoutAReadOfItsOwn()
    {
        await using var session = await Session.StartAsync(Reads(400, 800, 1200));
        var selection = new PlatformModeSelection(PlatformMode.Balanced, 0);

        await session.Source.WriteModeAsync(selection, CancellationToken.None);
        await session.Fake.EmitAsync("Fan/Control", GcuPlatformModeCommand.SelectMode(selection)); // The broker's echo.
        var verify = session.Source.ReadStatusAsync(CancellationToken.None).AsTask();
        await session.Fake.EmitFanStatusAsync("""{"OperatingMode":1,"GamingProfileIndex":0}""");
        await verify;

        Assert.True(session.Saw("OPERATING_GAMING_MODE", "confirmed"));
        var afterVerify = session.Fake.Count(GetStatus);
        await Task.Delay(1500);
        Assert.Equal(afterVerify, session.Fake.Count(GetStatus));
    }

    [Fact]
    public async Task AWatchThatFails_LeavesTheSessionAsItWas_AndIsTriedAgainOnTheNextConnection()
    {
        await using var session = await Session.StartAsync(Reads(400, 800, 1200),
            arrange: fake => fake.FailSubscriptionTo = "Fan/Control");

        Assert.True(session.Fake.IsSubscribedTo("Fan/Status"));
        Assert.False(session.Fake.IsSubscribedTo("Fan/Control"));
        Assert.Contains(session.Hints, hint => hint.Action == "watch" && hint.Result.StartsWith("unavailable IOException", StringComparison.Ordinal));
        Assert.Equal(1, session.Fake.Connects);
        Assert.Empty(session.Errors);

        // A passing failure must not cost the rest of the run its sync: the next connection watches again.
        session.Fake.FailSubscriptionTo = null;
        await session.ReconnectAsync();
        Assert.True(session.Fake.IsSubscribedTo("Fan/Control"));
    }

    [Fact]
    public async Task AWatchTheBrokerRefuses_LeavesTheSessionAsItWas_AndIsNotAskedForAgainThisRun()
    {
        await using var session = await Session.StartAsync(Reads(400, 800, 1200),
            arrange: fake => fake.RefuseSubscriptionTo = "Fan/Control");

        Assert.True(session.Fake.IsSubscribedTo("Fan/Status"));
        Assert.False(session.Fake.IsSubscribedTo("Fan/Control"));
        Assert.Contains(session.Hints, hint => hint.Action == "watch" && hint.Result.StartsWith("unavailable refused", StringComparison.Ordinal));
        Assert.Equal(1, session.Fake.Connects);
        Assert.Empty(session.Errors);

        await session.ReconnectAsync();
        Assert.Equal(1, session.Fake.AttemptsToSubscribeTo("Fan/Control"));
        Assert.Single(session.Hints, hint => hint.Action == "watch");
    }

    private static TimeSpan[] Reads(params int[] milliseconds) =>
        milliseconds.Select(value => TimeSpan.FromMilliseconds(value)).ToArray();

    private sealed class Session : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new(TimeSpan.FromSeconds(20));
        private Task run = Task.CompletedTask;
        private bool disposed;

        private Session(GcuMqttRecoveryTests.ClientProxy fake, GcuMqttStatusSource source)
        {
            Fake = fake;
            Source = source;
        }

        public GcuMqttRecoveryTests.ClientProxy Fake { get; }
        public GcuMqttStatusSource Source { get; }
        public ConcurrentQueue<(string Action, string Result)> Hints { get; } = new();
        public ConcurrentQueue<PlatformModeSelection> Modes { get; } = new();
        public ConcurrentQueue<Exception> Errors { get; } = new();
        private int controlSessions;

        public static async Task<Session> StartAsync(
            IReadOnlyList<TimeSpan> readTimes,
            GcuFrontendRole role = GcuFrontendRole.Main,
            Action<GcuMqttRecoveryTests.ClientProxy>? arrange = null)
        {
            var client = DispatchProxy.Create<IMqttClient, GcuMqttRecoveryTests.ClientProxy>();
            var fake = (GcuMqttRecoveryTests.ClientProxy)(object)client;
            arrange?.Invoke(fake);
            var source = new GcuMqttStatusSource(client, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(500),
                role, readTimes);
            var session = new Session(fake, source);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.run = source.RunAsync(update =>
            {
                switch (update)
                {
                    case OemControlSessionUpdate:
                        Interlocked.Increment(ref session.controlSessions);
                        ready.TrySetResult();
                        break;
                    case OemModeCommandHintUpdate hint: session.Hints.Enqueue((hint.Action, hint.Result)); break;
                    case OemPlatformModeUpdate mode: session.Modes.Enqueue(mode.Selection); break;
                }
                return ValueTask.CompletedTask;
            }, error =>
            {
                session.Errors.Enqueue(error);
                return ValueTask.CompletedTask;
            }, session.stop.Token);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return session;
        }

        public bool Saw(string action, string result) => Hints.Contains((action, result));

        /// <summary>A failed write sends the source through its normal reconnect; returns once the new session is up.</summary>
        public async Task ReconnectAsync()
        {
            var before = Volatile.Read(ref controlSessions);
            Fake.FailNextPublish = true;
            await Assert.ThrowsAsync<IOException>(() => Source.WriteSettingAsync("test-command", CancellationToken.None).AsTask());
            await WaitForAsync(() => Volatile.Read(ref controlSessions) > before);
        }

        public async Task WaitForAsync(Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 5000;
            while (!condition())
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("The condition was not met in time.");
                await Task.Delay(10);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) { }
            await Source.DisposeAsync();
            stop.Dispose();
        }
    }
}
