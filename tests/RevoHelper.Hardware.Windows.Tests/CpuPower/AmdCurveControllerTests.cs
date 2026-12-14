using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;
using RevoHelper.Hardware.Windows.CpuPower;
using RevoHelper.Hardware.Windows.Discovery;

namespace RevoHelper.Hardware.Windows.Tests.CpuPower;

public sealed class AmdCurveControllerTests : IDisposable
{
    private readonly List<Rig> rigs = [];

    // Every fake call is checked after the test, outside the controller, so a broken rule cannot be swallowed
    // by the controller's own exception handling.
    public void Dispose()
    {
        foreach (var rig in rigs) rig.AssertCleanCalls();
    }

    private Rig Create(
        string skuName,
        string? product = null,
        uint fuse1 = 0x00C0_0000,
        byte[]? masks = null,
        ProcessorTopologySnapshot? windows = null,
        string? brand = null)
    {
        var rig = Rig.Create(skuName, product, fuse1, masks, windows, brand);
        rigs.Add(rig);
        return rig;
    }

    private static void AssertOwnership(Rig rig, int? verified, int? pending)
    {
        var ownership = rig.Controller.Ownership;
        Assert.Equal(verified, ownership.VerifiedSteps);
        Assert.Equal(pending, ownership.PendingSteps);
        if (!ownership.IsEmpty) Assert.NotNull(ownership.Fingerprint);
    }

    [Fact]
    public void Ineligible_Machine_NeverLoadsAModuleOrTakesTheLock()
    {
        var rig = Create("7945HX", product: "YAOSHI Series");

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(AmdCurveStage.Identity, outcome.Stage);
        Assert.Equal(0, rig.Hardware.SmuOpens + rig.Hardware.SmnOpens);
        Assert.Equal(0, rig.Lock.Enters);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Theory]
    [InlineData("7945HX", "AMD Ryzen 9 7945HX3D with Radeon Graphics")]
    [InlineData("9955HX", "AMD Ryzen 9 9950X 16-Core Processor")]
    [InlineData("9955HX", "AMD Ryzen 9 9955HX 12-Core Processor")]
    public void ABrandStringNamingAnotherProcessor_NeverLoadsAModule(string sku, string brand)
    {
        var rig = Create(sku, brand: brand);

        var outcome = rig.Controller.Run(AmdCurveRequest.Read());

        Assert.Equal(AmdCurveEligibilityStatus.ConflictingIdentity, rig.Controller.Eligibility.Status);
        Assert.Equal(AmdCurveStage.Identity, outcome.Stage);
        Assert.Equal(0, rig.Hardware.SmuOpens + rig.Hardware.SmnOpens);
        Assert.Equal(0, rig.Lock.Enters);
    }

    [Theory]
    [InlineData("CANGLONG-16Pro")]
    [InlineData("CANGLONG-18Ultra")]
    [InlineData("CANGLONG Series-16MAX")]
    public void AProductNameWithAHyphen_IsCheckedAsAProduct_AndNeverLoadsAModule(string product)
    {
        var rig = Create("9955HX3D", product: product);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.False(rig.Controller.Eligibility.IsEligible);
        Assert.Equal(AmdCurveStage.Identity, outcome.Stage);
        Assert.Equal(0, rig.Lock.Enters);
        Assert.Equal(0, rig.Hardware.SmuOpens + rig.Hardware.SmnOpens);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Fact]
    public void Read_QueriesEveryActiveCoreForwardThenReverseAndNeverWrites()
    {
        var rig = Create("9955HX");

        var outcome = rig.Controller.Run(AmdCurveRequest.Read());

        Assert.Equal(AmdCurveOutcomeKind.ReadCompleted, outcome.Result);
        Assert.Equal(0, outcome.Reading!.UniformSteps);
        Assert.Equal(16, outcome.TotalCores);
        var reads = rig.Hardware.ReadSelectors();
        Assert.Equal(32, reads.Count);
        Assert.Equal(reads.Take(16).Reverse(), reads.Skip(16));
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Empty(rig.Journal.Events);
        rig.AssertNoPerCoreWrite();
    }

    [Fact]
    public void Apply_FromZero_SendsOneAllCoreRequestAndVerifiesTwoRounds()
    {
        var rig = Create("9955HX");

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-20));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.True(outcome.WriteStarted);
        Assert.True(outcome.ModuleAccepted);
        Assert.Equal(16, outcome.MatchedCores);
        Assert.Equal(["07:000FFFEC"], rig.Hardware.Sends);
        AssertOwnership(rig, -20, null);
        Assert.Equal(["pending", "outcome:Verified:16/16"], rig.Journal.Events);
        // Two baseline rounds, one check round after the pending record, two readback rounds.
        Assert.Equal(80, rig.Hardware.ReadSelectors().Count);
        Assert.Equal(2, rig.Lock.Enters);
        Assert.Equal(2, rig.Lock.Releases);
        Assert.Single(rig.Lock.Threads.Distinct());
        Assert.Contains("result=Verified", outcome.Diagnostics, StringComparison.Ordinal);
        Assert.Contains("codename=17", outcome.Diagnostics, StringComparison.Ordinal);
        Assert.Contains("smu=84.79.0", outcome.Diagnostics, StringComparison.Ordinal);
        Assert.Contains("map=CCD0=0x00,CCD1=0x00", outcome.Diagnostics, StringComparison.Ordinal);
        Assert.Equal(2, rig.Hardware.Disposals);
        rig.AssertNoPerCoreWrite();
    }

    [Fact]
    public void Apply_TwelveCores_ReadsOnlyTheRealSlots()
    {
        var rig = Create("7845HX", product: "JIAOLONG 16 Pro", masks: [0x24, 0x81]);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.Equal(12, outcome.TotalCores);
        var expected = new[] { (0, 0), (0, 1), (0, 3), (0, 4), (0, 6), (0, 7), (1, 1), (1, 2), (1, 3), (1, 4), (1, 5), (1, 6) }
            .Select(core => AmdCurveProtocol.CoreSelector(core.Item1, core.Item2))
            .ToHashSet();
        Assert.True(expected.SetEquals(rig.Hardware.ReadSelectors()));
        Assert.Contains("smn:30081CD0", rig.Hardware.Calls);
        Assert.Contains("smn:32081CD0", rig.Hardware.Calls);
        Assert.Equal(["07:000FFFFB"], rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_EightCoreDragonRange_UsesTheSingleCcd()
    {
        var rig = Create("7745HX", product: "JIAOLONG 16 Pro", fuse1: 0x0040_0000);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-10));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.Equal(8, outcome.TotalCores);
        Assert.All(rig.Hardware.ReadSelectors(), selector => Assert.Equal(0u, selector >> 28));
    }

    [Fact]
    public void Apply_X3dFireRange_UsesTheFireRangeCoreMap()
    {
        var rig = Create("9955HX3D", product: "CANGLONG 16 Ultra");

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-15));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.Contains("smn:304A03DC", rig.Hardware.Calls);
        Assert.Contains("smn:324A03DC", rig.Hardware.Calls);
        Assert.DoesNotContain("smn:30081CD0", rig.Hardware.Calls);
    }

    [Fact]
    public void Apply_SameValueAsEveryCore_IsNotSentAndAddsNoOwnership()
    {
        var rig = Create("9955HX");
        rig.Hardware.SetAll(-5);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(AmdCurveStage.AlreadyAtTarget, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal(AmdCurveOwnership.None, rig.Controller.Ownership);
        Assert.Empty(rig.Journal.Events);
    }

    [Fact]
    public void Apply_ZeroWhenAlreadyZero_IsNotSent()
    {
        var rig = Create("9955HX");

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveStage.AlreadyAtTarget, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Fact]
    public void Apply_OverAnExternalOrPerCoreCurve_IsNotSent()
    {
        var external = Create("9955HX");
        external.Hardware.SetAll(-10);
        var perCore = Create("9955HX");
        perCore.Hardware.Steps[(1, 3)] = -7;
        var positive = Create("9955HX");
        positive.Hardware.SetAll(4);

        var a = external.Controller.Run(AmdCurveRequest.Apply(-5));
        var b = perCore.Controller.Run(AmdCurveRequest.Apply(-5));
        var c = positive.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, a.Result);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, b.Result);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, c.Result);
        Assert.False(c.WriteStarted);
        Assert.Equal(0, external.Hardware.AllCoreSends + perCore.Hardware.AllCoreSends + positive.Hardware.AllCoreSends);
    }

    [Theory]
    [InlineData("echo")]
    [InlineData("fail")]
    [InlineData("short")]
    [InlineData("ones")]
    [InlineData("high")]
    public void Apply_WhenAnyBaselineCoreIsUnreadable_IsNotSent(string fault)
    {
        var rig = Create("9955HX");
        rig.Hardware.ReadFault = (selector, _) => selector == 0x10500000 ? fault : null;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(AmdCurveStage.Baseline, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Contains("C1.5", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_WhenEveryReadEchoesTheSelector_OnlyTheZeroSelectorLooksValidAndNothingIsSent()
    {
        var rig = Create("9955HX");
        rig.Hardware.ReadFault = (_, _) => "echo";

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(1, outcome.Reading!.ConsistentCores);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Theory]
    [InlineData(16, AmdCurveStage.CodeName)]
    [InlineData(28, AmdCurveStage.CodeName)]
    [InlineData(-1, AmdCurveStage.CodeName)]
    public void Apply_WhenTheModuleNamesAnotherPlatform_StopsBeforeTheCoreMap(int codeName, AmdCurveStage stage)
    {
        var rig = Create("9955HX");
        rig.Hardware.CodeName = codeName;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(stage, outcome.Stage);
        Assert.Equal(0, rig.Hardware.SmnOpens);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Theory]
    [InlineData(0x0UL)]
    [InlineData(0xFFFF_FFFFUL)]
    public void Apply_WhenTheSmuVersionIsInvalid_Stops(ulong version)
    {
        var rig = Create("9955HX");
        rig.Hardware.SmuVersion = version;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.SmuVersion, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Fact]
    public void Apply_WhenAModuleIsUnavailable_ExplainsAndStops()
    {
        var smu = Create("9955HX");
        smu.Hardware.SmuAvailable = false;
        var smn = Create("9955HX");
        smn.Hardware.SmnAvailable = false;

        var a = smu.Controller.Run(AmdCurveRequest.Apply(-5));
        var b = smn.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.Module, a.Stage);
        Assert.Contains("RyzenSMU", a.Reason, StringComparison.Ordinal);
        Assert.Equal(AmdCurveStage.Module, b.Stage);
        Assert.Contains("AMDFamily17", b.Reason, StringComparison.Ordinal);
        Assert.Equal(0, smu.Hardware.AllCoreSends + smn.Hardware.AllCoreSends);
        // The module's own message names a local path; the log keeps only its fixed code.
        foreach (var outcome in new[] { a, b })
        {
            Assert.Contains("detail=lhm-unavailable:FileLoadException:0x80131621", outcome.Diagnostics, StringComparison.Ordinal);
            Assert.DoesNotContain(@"C:\Users", outcome.Diagnostics, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TestUser", outcome.Diagnostics, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Apply_WhenTheCoreMapDisagreesWithTheSkuOrWindows_Stops()
    {
        var map = Create("9955HX", masks: [0x24, 0x81]);
        var windows = Create("9955HX", windows: new ProcessorTopologySnapshot(12, [6, 6]));
        var l3 = Create("9955HX", windows: new ProcessorTopologySnapshot(16, [16]));

        Assert.Equal(AmdCurveStage.Topology, map.Controller.Run(AmdCurveRequest.Apply(-5)).Stage);
        Assert.Equal(AmdCurveStage.Topology, windows.Controller.Run(AmdCurveRequest.Apply(-5)).Stage);
        Assert.Equal(AmdCurveStage.Topology, l3.Controller.Run(AmdCurveRequest.Apply(-5)).Stage);
        Assert.Equal(0, map.Hardware.AllCoreSends + windows.Hardware.AllCoreSends + l3.Hardware.AllCoreSends);
        Assert.Empty(map.Hardware.ReadSelectors());
    }

    [Theory]
    [InlineData(PciBusLockFailure.Timeout)]
    [InlineData(PciBusLockFailure.Abandoned)]
    [InlineData(PciBusLockFailure.Unavailable)]
    public void Apply_WithoutThePciLock_TouchesNothing(PciBusLockFailure failure)
    {
        var rig = Create("9955HX");
        rig.Lock.Results.Enqueue(failure);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.Lock, outcome.Stage);
        Assert.Equal(0, rig.Hardware.SmuOpens);
        Assert.Equal(0, rig.Lock.Releases);
    }

    [Fact]
    public void Apply_WhenThePendingRecordCannotBeWritten_IsNotSent()
    {
        var rig = Create("9955HX");
        rig.Journal.FailPending = true;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.Journal, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal("previous", rig.Journal.State);
        Assert.Equal(AmdCurveOwnership.None, rig.Controller.Ownership);
    }

    [Fact]
    public void Apply_WhenTheJournalThrows_IsNotSent()
    {
        var rig = Create("9955HX");
        rig.Journal.ThrowOnPending = true;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.Journal, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
    }

    [Fact]
    public void Apply_CancelledBeforeStart_TakesNoLock()
    {
        var rig = Create("9955HX");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5), cancellation.Token);

        Assert.Equal(AmdCurveStage.Cancelled, outcome.Stage);
        Assert.Equal(0, rig.Lock.Enters);
    }

    [Fact]
    public void Apply_CancelledAfterThePendingRecord_RevertsItAndDoesNotSend()
    {
        var rig = Create("9955HX");
        using var cancellation = new CancellationTokenSource();
        rig.Journal.OnPending = cancellation.Cancel;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5), cancellation.Token);

        Assert.Equal(AmdCurveStage.Cancelled, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal(["pending", "revert"], rig.Journal.Events);
        Assert.Equal("previous", rig.Journal.State);
        Assert.Equal(AmdCurveOwnership.None, rig.Controller.Ownership);
        Assert.Contains("journal=reverted", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_ARevertThatFails_IsLoggedAsFailed()
    {
        var rig = Create("9955HX");
        using var cancellation = new CancellationTokenSource();
        rig.Journal.OnPending = cancellation.Cancel;
        rig.Journal.FailRevert = true;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5), cancellation.Token);

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Contains("journal=revert-failed", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_CancelledDuringTheSend_NeverResendsOrWritesBack()
    {
        var rig = Create("9955HX");
        using var cancellation = new CancellationTokenSource();
        rig.Hardware.DuringSend = cancellation.Cancel;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5), cancellation.Token);

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Equal(["07:000FFFFB"], rig.Hardware.Sends);
        AssertOwnership(rig, null, -5);
        Assert.Equal("Unverified", rig.Journal.State);
    }

    [Fact]
    public void Apply_CancelledDuringTheLastIdentityCheck_DoesNotSend()
    {
        var rig = Create("9955HX");
        using var cancellation = new CancellationTokenSource();
        rig.Hardware.OnCodeName = read => { if (read == 2) cancellation.Cancel(); };

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5), cancellation.Token);

        Assert.Equal(AmdCurveStage.Cancelled, outcome.Stage);
        Assert.False(outcome.WriteStarted);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal(["pending", "revert"], rig.Journal.Events);
    }

    [Fact]
    public void Apply_BudgetRunsOutDuringTheLastIdentityCheck_DoesNotSend()
    {
        var rig = Create("9955HX");
        rig.Hardware.OnCodeName = read => { if (read == 2) rig.Now += TimeSpan.FromSeconds(5); };

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveStage.Budget, outcome.Stage);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal(["pending", "revert"], rig.Journal.Events);
    }

    [Fact]
    public void Apply_CurveChangedWhileThePendingRecordWasWritten_DoesNotSendOrClaimIt()
    {
        var rig = Create("9955HX");
        rig.Journal.OnPending = () => rig.Hardware.SetAll(-12);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(0, rig.Hardware.AllCoreSends);
        Assert.Equal(["pending", "revert"], rig.Journal.Events);
        Assert.Contains("C0.0=-12", outcome.Diagnostics, StringComparison.Ordinal);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Apply_OwnedCurveChangedWhileThePendingRecordWasWritten_GivesUpOwnership()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-5)).Result);
        rig.Journal.OnPending = () => rig.Hardware.SetAll(-12);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-8));
        rig.Journal.OnPending = null;
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Equal(["07:000FFFFB"], rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Ownership_IsVoidAfterTheSmuVersionChangedEvenIfTheSameValueReturns()
    {
        var rig = Create("9955HX");
        rig.Hardware.DuringSend = () => rig.Hardware.SmuVersion = 0x00545000;

        var apply = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        var read = rig.Controller.Run(AmdCurveRequest.Read());
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));
        var other = rig.Controller.Run(AmdCurveRequest.Apply(-8));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, apply.Result);
        Assert.Equal(-5, read.Reading!.UniformSteps);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, other.Result);
        Assert.Equal(["07:000FFFFB"], rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Ownership_IsVoidWhenAVerifiedClaimMeetsANewFirmwareVersion()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-5)).Result);
        rig.Hardware.SmuVersion = 0x00545000;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-8));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Contains("fingerprint", outcome.Diagnostics, StringComparison.Ordinal);
        Assert.Single(rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Ownership_AMixedReadbackGivesUpTheClaimForGood_WithoutARead()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.FirstCcdOnly;
        var apply = rig.Controller.Run(AmdCurveRequest.Apply(-7));
        // The two readback rounds were complete and the cores differ: the claim is gone before any read.
        AssertOwnership(rig, null, null);
        rig.Hardware.SetAll(-7);

        var sameNumbers = rig.Controller.Run(AmdCurveRequest.Read());
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));
        var other = rig.Controller.Run(AmdCurveRequest.Apply(-9));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, apply.Result);
        Assert.True(apply.Reading!.IsPerCoreDifferent);
        Assert.Contains("ownership-void=readback", apply.Diagnostics, StringComparison.Ordinal);
        Assert.Equal(-7, sameNumbers.Reading!.UniformSteps);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, other.Result);
        Assert.Equal(["07:000FFFF9"], rig.Hardware.Sends);
        AssertOwnership(rig, null, null);

        // Once every core is back to zero (for example after a full restart) a new request may start again.
        rig.Hardware.Send = SendBehavior.Apply;
        rig.Hardware.SetAll(0);
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-4)).Result);
    }

    [Fact]
    public void Ownership_ABaselineThatContradictsTheUnconfirmedRequestGivesItUpForGood()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.NoChange;
        var apply = rig.Controller.Run(AmdCurveRequest.Apply(-8));
        AssertOwnership(rig, null, -8);
        rig.Hardware.SetAll(-10);

        var blocked = rig.Controller.Run(AmdCurveRequest.Apply(-4));
        rig.Hardware.SetAll(-8);
        var read = rig.Controller.Run(AmdCurveRequest.Read());
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));
        var other = rig.Controller.Run(AmdCurveRequest.Apply(-6));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, apply.Result);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, blocked.Result);
        Assert.False(blocked.WriteStarted);
        Assert.Equal("曲线读数与上一次请求不符，已停止接管，未发送。", blocked.Reason);
        Assert.Equal(-8, read.Reading!.UniformSteps);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, other.Result);
        Assert.Equal(["07:000FFFF8"], rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Ownership_IsVoidWhenThePreflightReadsAnotherCodeName_EvenIfTheOldOneComesBack()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-7)).Result);
        rig.Hardware.CodeName = 28;

        var mismatch = rig.Controller.Run(AmdCurveRequest.Read());
        rig.Hardware.CodeName = AmdCurveProtocol.ExpectedCodeName(AmdCurvePlatform.FireRange);
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveStage.CodeName, mismatch.Stage);
        Assert.Contains("ownership-void=fingerprint/code-name", mismatch.Diagnostics, StringComparison.Ordinal);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Single(rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Fact]
    public void Ownership_AKnownConflictIsNotHiddenByALaterFailure()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-7)).Result);
        rig.Hardware.SmuVersion = 0x00545000;
        rig.Hardware.SmnAvailable = false;

        var stopped = rig.Controller.Run(AmdCurveRequest.Read());
        rig.Hardware.SmuVersion = 0x00544F00;
        rig.Hardware.SmnAvailable = true;
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveStage.Module, stopped.Stage);
        Assert.Contains("ownership-void=fingerprint/smu-version", stopped.Diagnostics, StringComparison.Ordinal);
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, zero.Result);
        Assert.False(zero.WriteStarted);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Ownership_IsVoidWhenThePreflightReadsAnotherCoreMap()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-7)).Result);
        rig.Hardware.DisableMasks[1] = 0x01;

        var conflict = rig.Controller.Run(AmdCurveRequest.Read());
        rig.Hardware.DisableMasks[1] = 0x00;
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveStage.Topology, conflict.Stage);
        Assert.Contains("ownership-void=fingerprint/core-map", conflict.Diagnostics, StringComparison.Ordinal);
        Assert.False(zero.WriteStarted);
        Assert.Single(rig.Hardware.Sends);
        AssertOwnership(rig, null, null);
    }

    [Theory]
    [InlineData("codename")]
    [InlineData("smu")]
    public void Ownership_AnIdentityPartThatCannotBeReadKeepsTheClaim(string part)
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-7)).Result);
        if (part == "codename") rig.Hardware.CodeNameFails = true;
        else rig.Hardware.SmuVersion = 0;

        var unreadable = rig.Controller.Run(AmdCurveRequest.Read());
        rig.Hardware.CodeNameFails = false;
        rig.Hardware.SmuVersion = 0x00544F00;

        Assert.Equal(AmdCurveOutcomeKind.NotSent, unreadable.Result);
        Assert.DoesNotContain("ownership-void", unreadable.Diagnostics, StringComparison.Ordinal);
        AssertOwnership(rig, -7, null);
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(0)).Result);
        Assert.Equal(2, rig.Hardware.AllCoreSends);
    }

    [Fact]
    public void Apply_IdentityUnreadableBeforeTheSend_DoesNotSendButKeepsOwnership()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-5)).Result);
        // Reads 1–3 belong to the first apply; read 5 is the check after the second apply's pending record.
        rig.Hardware.OnCodeName = read => rig.Hardware.CodeNameFails = read == 5;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-8));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, outcome.Result);
        Assert.Equal("无法再次确认处理器识别，未发送。", outcome.Reason);
        Assert.Single(rig.Hardware.Sends);
        AssertOwnership(rig, -5, null);
    }

    [Fact]
    public void Apply_IdentityUnreadableBetweenReadbackRounds_StaysPendingForTheNextRead()
    {
        var rig = Create("9955HX");
        rig.Hardware.OnCodeName = read => rig.Hardware.CodeNameFails = read == 3;

        var apply = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        var read = rig.Controller.Run(AmdCurveRequest.Read());

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, apply.Result);
        Assert.Contains("detail=无法再次读取模块代号", apply.Diagnostics, StringComparison.Ordinal);
        Assert.Equal(AmdCurveOutcomeKind.ReadCompleted, read.Result);
        AssertOwnership(rig, -5, null);
    }

    [Fact]
    public void Apply_SecondLockTimeout_SaysTheReadbackStoppedNotThatNothingWasSent()
    {
        var rig = Create("9955HX");
        rig.Lock.Results.Enqueue(PciBusLockFailure.None);
        rig.Lock.Results.Enqueue(PciBusLockFailure.Timeout);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.DoesNotContain("未发送", outcome.Reason, StringComparison.Ordinal);
        Assert.Contains("未重发", outcome.Reason, StringComparison.Ordinal);
        Assert.Contains("detail=回读中断：其他硬件工具正在使用 PCI 总线", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_BudgetRunsOutBeforeTheSecondRound_IsNotReportedAsAnIdentityChange()
    {
        var rig = Create("9955HX");
        rig.Hardware.DuringSend = () => rig.Now += AmdCurveController.OperationBudget - TimeSpan.FromMilliseconds(100);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Contains("detail=超出时间预算，停止回读", outcome.Diagnostics, StringComparison.Ordinal);
        AssertOwnership(rig, null, -5);
    }

    [Fact]
    public void Apply_ModuleSuccessWithoutAnyChange_IsAcceptedUnverifiedAndBlocksTheNextApplyUntilARead()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.NoChange;

        var first = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        var blocked = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        var read = rig.Controller.Run(AmdCurveRequest.Read());
        rig.Hardware.Send = SendBehavior.Apply;
        var retried = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, first.Result);
        Assert.Equal(0, first.MatchedCores);
        Assert.Equal(AmdCurveStage.Ownership, blocked.Stage);
        Assert.Equal(AmdCurveOwnership.None, read.Ownership);
        Assert.Equal(AmdCurveOutcomeKind.Verified, retried.Result);
        Assert.Equal(["07:000FFFFB", "07:000FFFFB"], rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_ModuleFailureAfterTheChange_IsStillVerifiedFromTheReadback()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.ApplyThenFail;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.False(outcome.ModuleAccepted);
        Assert.Single(rig.Hardware.Sends);
    }

    [Theory]
    [InlineData(SendBehavior.Fail)]
    [InlineData(SendBehavior.ShortReply)]
    [InlineData(SendBehavior.Throw)]
    public void Apply_UnclearSendWithoutChange_IsSendUncertainAndNeverRetried(SendBehavior behavior)
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = behavior;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.SendUncertain, outcome.Result);
        Assert.True(outcome.WriteStarted);
        Assert.False(outcome.ModuleAccepted);
        Assert.Single(rig.Hardware.Sends);
        AssertOwnership(rig, null, -5);
        Assert.Equal("Uncertain", rig.Journal.State);
    }

    [Fact]
    public void Apply_OnlyOneCcdChanged_ReportsHowManyMatched()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.FirstCcdOnly;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Equal(8, outcome.MatchedCores);
        Assert.Contains("8/16", outcome.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_SecondRoundLosesACore_IsNotVerified()
    {
        var rig = Create("9955HX");
        rig.Hardware.ReadFault = (selector, index) => index >= 48 && selector == 0x00300000 ? "fail" : null;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Equal(15, outcome.MatchedCores);
        AssertOwnership(rig, null, -5);
    }

    [Fact]
    public void Apply_SmuVersionChangesBetweenReadbacks_IsNotVerified()
    {
        var rig = Create("9955HX");
        rig.Hardware.DuringSend = () => rig.Hardware.SmuVersion = 0x00545000;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Contains("detail=SMU 版本变化", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_SecondLockTimesOut_IsNotVerified()
    {
        var rig = Create("9955HX");
        rig.Lock.Results.Enqueue(PciBusLockFailure.None);
        rig.Lock.Results.Enqueue(PciBusLockFailure.Timeout);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_BudgetRunsOutDuringTheSend_StopsReadingAndNeverResends()
    {
        var rig = Create("9955HX");
        rig.Hardware.DuringSend = () => rig.Now += TimeSpan.FromSeconds(5);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, outcome.Result);
        Assert.Equal(48, rig.Hardware.ReadSelectors().Count);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_ExternalChangeAfterAVerifiedApply_StopsTakingOver()
    {
        var rig = Create("9955HX");
        Assert.Equal(AmdCurveOutcomeKind.Verified, rig.Controller.Run(AmdCurveRequest.Apply(-5)).Result);
        rig.Hardware.SetAll(-10);

        var changed = rig.Controller.Run(AmdCurveRequest.Apply(-8));
        var after = rig.Controller.Run(AmdCurveRequest.Apply(-8));

        Assert.Equal(AmdCurveOutcomeKind.NotSent, changed.Result);
        Assert.Contains("停止接管", changed.Reason, StringComparison.Ordinal);
        Assert.Equal(AmdCurveOwnership.None, rig.Controller.Ownership);
        Assert.Equal(AmdCurveOutcomeKind.NotSent, after.Result);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_ChangeFromAnOwnedValue_IsAllowed()
    {
        var rig = Create("9955HX");

        var first = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        var second = rig.Controller.Run(AmdCurveRequest.Apply(-12));
        var zero = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveOutcomeKind.Verified, first.Result);
        Assert.Equal(AmdCurveOutcomeKind.Verified, second.Result);
        Assert.Equal(AmdCurveOutcomeKind.Verified, zero.Result);
        Assert.Contains("已核对零偏移", zero.Reason, StringComparison.Ordinal);
        Assert.Equal(["07:000FFFFB", "07:000FFFF4", "07:00000000"], rig.Hardware.Sends);
        Assert.Equal(AmdCurveOwnership.None, rig.Controller.Ownership);
    }

    [Fact]
    public void Apply_ZeroThatDoesNotTake_IsRestoreUnconfirmedAndNotRetried()
    {
        var rig = Create("9955HX");
        rig.Controller.Run(AmdCurveRequest.Apply(-5));
        rig.Hardware.Send = SendBehavior.NoChange;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, outcome.Result);
        Assert.True(outcome.WriteStarted);
        Assert.Equal(0, outcome.MatchedCores);
        AssertOwnership(rig, -5, 0);
        Assert.Equal(["07:000FFFFB", "07:00000000"], rig.Hardware.Sends);
        Assert.Equal("RestoreUnconfirmed", rig.Journal.State);
    }

    [Fact]
    public void Apply_ZeroOverAnExternalChange_IsRestoreUnconfirmedWithoutSending()
    {
        var rig = Create("9955HX");
        rig.Controller.Run(AmdCurveRequest.Apply(-5));
        rig.Hardware.SetAll(-9);

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(0));

        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, outcome.Result);
        Assert.False(outcome.WriteStarted);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Read_AfterAnUncertainSend_ConfirmsFromTheReadingOnly()
    {
        var rig = Create("9955HX");
        rig.Hardware.Send = SendBehavior.ApplyThenFail;
        rig.Hardware.ReadFault = (_, index) => index >= 48 && index < 80 ? "fail" : null;
        var uncertain = rig.Controller.Run(AmdCurveRequest.Apply(-5));
        rig.Hardware.ReadFault = null;

        var read = rig.Controller.Run(AmdCurveRequest.Read());

        Assert.Equal(AmdCurveOutcomeKind.SendUncertain, uncertain.Result);
        Assert.Equal(AmdCurveOutcomeKind.ReadCompleted, read.Result);
        AssertOwnership(rig, -5, null);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public void Apply_OutcomeRecordFailure_KeepsThePendingRecord()
    {
        var rig = Create("9955HX");
        rig.Journal.FailOutcome = true;

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.Equal("pending", rig.Journal.State);
        Assert.Contains("journal=update-failed", outcome.Diagnostics, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-31)]
    [InlineData(1)]
    public void Apply_OutOfRangeRequest_IsRefusedBeforeAnyIo(int steps)
    {
        var rig = Create("9955HX");

        var outcome = rig.Controller.Run(AmdCurveRequest.Apply(steps));

        Assert.Equal(AmdCurveStage.Request, outcome.Stage);
        Assert.Equal(0, rig.Lock.Enters);
    }

    [Fact]
    public async Task RunAsync_HungDriverCall_StaysBusyRefusesTheNextRequestAndKeepsTheModulesLoaded()
    {
        var rig = Create("9955HX");
        using var release = new ManualResetEventSlim(false);
        rig.Hardware.HoldSend = release;
        using var cancellation = new CancellationTokenSource();

        var first = rig.Controller.RunAsync(AmdCurveRequest.Apply(-5), cancellation.Token);
        Assert.True(rig.Hardware.SendEntered.Wait(TimeSpan.FromSeconds(10)));
        cancellation.Cancel();
        var second = await rig.Controller.RunAsync(AmdCurveRequest.Apply(-6));
        var read = rig.Controller.Run(AmdCurveRequest.Read());

        Assert.False(first.IsCompleted);
        Assert.True(rig.Controller.IsBusy);
        Assert.Equal(AmdCurveStage.Busy, second.Stage);
        Assert.Equal(AmdCurveStage.Busy, read.Stage);
        Assert.Equal(0, rig.Hardware.Disposals);
        Assert.Single(rig.Hardware.Sends);

        release.Set();
        var outcome = await first.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(outcome.WriteStarted);
        Assert.False(rig.Controller.IsBusy);
        Assert.Equal(2, rig.Hardware.Disposals);
        Assert.Single(rig.Hardware.Sends);
    }

    [Fact]
    public async Task RunAsync_RunsOnOneDedicatedThreadThatAlsoReleasesTheLock()
    {
        var rig = Create("9955HX");

        var outcome = await rig.Controller.RunAsync(AmdCurveRequest.Apply(-5));

        Assert.Equal(AmdCurveOutcomeKind.Verified, outcome.Result);
        Assert.Single(rig.Lock.Threads.Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, rig.Lock.Threads[0]);
    }

    public enum SendBehavior
    {
        Apply,
        NoChange,
        FirstCcdOnly,
        ApplyThenFail,
        Fail,
        ShortReply,
        Throw
    }

    private sealed class Rig
    {
        private Rig(AmdCurveController controller, FakeAmdHardware hardware, FakePciLock pciLock, FakeJournal journal)
        {
            Controller = controller;
            Hardware = hardware;
            Lock = pciLock;
            Journal = journal;
        }

        public AmdCurveController Controller { get; }

        public FakeAmdHardware Hardware { get; }

        public FakePciLock Lock { get; }

        public FakeJournal Journal { get; }

        public TimeSpan Now { get; set; }

        public static Rig Create(
            string skuName,
            string? product = null,
            uint fuse1 = 0x00C0_0000,
            byte[]? masks = null,
            ProcessorTopologySnapshot? windows = null,
            string? brand = null)
        {
            var sku = AmdCurveCatalog.FindSku(skuName)!;
            product ??= sku.Platform == AmdCurvePlatform.FireRange ? "CANGLONG Series" : "JIAOLONG Series";
            var machine = new MachineIdentity(
                "MECHREVO",
                product,
                string.Empty,
                $"AMD Ryzen {sku.Tier} {sku.Name}",
                "N.1.00",
                sku.PhysicalCores,
                sku.PhysicalCores * 2,
                new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", sku.ExpectedFamily, sku.ExpectedModel, 2, 9,
                    sku.Platform == AmdCurvePlatform.DragonRange ? 1 : 0, brand));
            var pciLock = new FakePciLock();
            var hardware = new FakeAmdHardware(pciLock, sku.Platform)
            {
                CodeName = AmdCurveProtocol.ExpectedCodeName(sku.Platform),
                Fuse1 = fuse1
            };
            if (masks is not null) masks.CopyTo(hardware.DisableMasks, 0);
            windows ??= new ProcessorTopologySnapshot(sku.PhysicalCores, sku.ExpectedCoresPerCcd);
            var journal = new FakeJournal();
            Rig? rig = null;
            var controller = new AmdCurveController(
                machine,
                hardware,
                pciLock,
                () => windows,
                journal,
                Guid.NewGuid(),
                () => rig!.Now,
                delay => rig!.Now += delay);
            rig = new Rig(controller, hardware, pciLock, journal);
            return rig;
        }

        public void AssertNoPerCoreWrite() =>
            Assert.DoesNotContain(Hardware.RawCalls, call => call.Opcode == 0x06);

        /// <summary>Checked after every test: only 0x07 and 0xD5, the fixed shapes, and every call under the lock.</summary>
        public void AssertCleanCalls()
        {
            foreach (var call in Hardware.RawCalls)
            {
                Assert.True(call.LockHeld, $"{call.Function} {call.Opcode:X} called without the PCI lock");
                switch (call.Function)
                {
                    case AmdCurveProtocol.SendFunction:
                        Assert.True(call.Opcode is AmdCurveProtocol.SetAllCoreCommand or AmdCurveProtocol.ReadCoreCommand,
                            $"unexpected SMU command 0x{call.Opcode:X}");
                        Assert.Equal(AmdCurveProtocol.SendInputLength, call.InputCount);
                        Assert.Equal(AmdCurveProtocol.SendOutputLength, call.OutputLength);
                        Assert.True(call.TrailingArgumentsZero, "Arg1…Arg5 must be zero");
                        break;
                    case AmdCurveProtocol.ReadSmnFunction:
                        Assert.False(call.Smu);
                        Assert.Equal(1, call.InputCount);
                        Assert.Equal(1, call.OutputLength);
                        break;
                    case AmdCurveProtocol.CodeNameFunction:
                    case AmdCurveProtocol.SmuVersionFunction:
                        Assert.True(call.Smu);
                        Assert.Equal(0, call.InputCount);
                        Assert.Equal(1, call.OutputLength);
                        break;
                    default:
                        Assert.Fail($"unexpected module function {call.Function}");
                        break;
                }
            }
            Assert.Empty(Lock.Violations);
        }
    }

    private sealed record RawCall(
        bool Smu,
        string Function,
        ulong? Opcode,
        int InputCount,
        int OutputLength,
        bool TrailingArgumentsZero,
        bool LockHeld,
        int Thread);

    private sealed class FakeAmdHardware(FakePciLock pciLock, AmdCurvePlatform platform) : IAmdCurveModules
    {
        private readonly object sync = new();
        private int readIndex;

        public int CodeName { get; set; }

        public ulong SmuVersion { get; set; } = 0x00544F00;

        public uint Fuse1 { get; set; }

        public uint Fuse2 { get; set; }

        public byte[] DisableMasks { get; } = new byte[2];

        public Dictionary<(int Ccd, int Slot), int> Steps { get; } = [];

        public List<string> Calls { get; } = [];

        public int SmuOpens { get; private set; }

        public int SmnOpens { get; private set; }

        public int Disposals { get; private set; }

        public bool SmuAvailable { get; set; } = true;

        public bool SmnAvailable { get; set; } = true;

        public SendBehavior Send { get; set; } = SendBehavior.Apply;

        public Func<uint, int, string?>? ReadFault { get; set; }

        public Action? DuringSend { get; set; }

        public ManualResetEventSlim? HoldSend { get; set; }

        public ManualResetEventSlim SendEntered { get; } = new(false);

        public int AllCoreSends => Sends.Count;

        public List<string> Sends
        {
            get
            {
                lock (sync) return Calls.Where(call => call.StartsWith("07:", StringComparison.Ordinal)).ToList();
            }
        }

        public List<uint> ReadSelectors()
        {
            lock (sync)
            {
                return Calls.Where(call => call.StartsWith("d5:", StringComparison.Ordinal))
                    .Select(call => Convert.ToUInt32(call[3..], 16))
                    .ToList();
            }
        }

        public void SetAll(int steps)
        {
            foreach (var core in ActiveCores()) Steps[core] = steps;
        }

        public IPawnIoModule OpenSmu()
        {
            SmuOpens++;
            return new FakeModule(this, true, SmuAvailable);
        }

        public IPawnIoModule OpenSmn()
        {
            SmnOpens++;
            return new FakeModule(this, false, SmnAvailable);
        }

        private IEnumerable<(int, int)> ActiveCores()
        {
            var present = (Fuse1 >> 22) & 0x3;
            var down = (Fuse1 >> 30) & 0x3;
            for (var ccd = 0; ccd < 2; ccd++)
            {
                if (((present & ~down) >> ccd & 1) == 0) continue;
                for (var slot = 0; slot < 8; slot++)
                    if (((DisableMasks[ccd] >> slot) & 1) == 0) yield return (ccd, slot);
            }
        }

        private void Log(string call)
        {
            lock (sync) Calls.Add(call);
        }

        public List<RawCall> RawCalls { get; } = [];

        public Action<int>? OnCodeName { get; set; }

        public bool CodeNameFails { get; set; }

        private int codeNameReads;

        public bool Execute(bool smu, string function, IReadOnlyList<ulong> input, int outputLength, out ulong[] output)
        {
            // Record the raw call before anything else; the rules are asserted after the test.
            lock (sync)
            {
                RawCalls.Add(new RawCall(
                    smu,
                    function,
                    function == AmdCurveProtocol.SendFunction && input.Count > 0 ? input[0] : null,
                    input.Count,
                    outputLength,
                    input.Skip(2).All(value => value == 0),
                    pciLock.Held,
                    Environment.CurrentManagedThreadId));
            }

            output = [];
            if (!smu)
            {
                if (function != AmdCurveProtocol.ReadSmnFunction || input.Count != 1 || outputLength != 1) return false;
                var address = (uint)input[0];
                Log($"smn:{address:X}");
                output = [ReadSmn(address)];
                return true;
            }

            switch (function)
            {
                case AmdCurveProtocol.CodeNameFunction:
                    var codeNameRead = ++codeNameReads;
                    OnCodeName?.Invoke(codeNameRead);
                    output = [unchecked((ulong)(long)CodeName)];
                    return !CodeNameFails && input.Count == 0 && outputLength == 1;
                case AmdCurveProtocol.SmuVersionFunction:
                    output = [SmuVersion];
                    return input.Count == 0 && outputLength == 1;
                case AmdCurveProtocol.SendFunction:
                    if (input.Count != AmdCurveProtocol.SendInputLength || outputLength != AmdCurveProtocol.SendOutputLength)
                        return false;
                    return input[0] switch
                    {
                        AmdCurveProtocol.ReadCoreCommand => ReadCore((uint)input[1], out output),
                        AmdCurveProtocol.SetAllCoreCommand => SetAllCore((uint)input[1], out output),
                        _ => Unknown(input[0])
                    };
                default:
                    Log($"unknown:{function}");
                    return false;
            }
        }

        private bool Unknown(ulong command)
        {
            Log($"{command:X2}:");
            return false;
        }

        private uint ReadSmn(uint address)
        {
            if (address == AmdCurveProtocol.CcdFuseWord1) return Fuse1;
            if (address == AmdCurveProtocol.CcdFuseWord2) return Fuse2;
            for (var ccd = 0; ccd < 2; ccd++)
                if (address == AmdCurveProtocol.CoreDisableAddress(platform, ccd)) return DisableMasks[ccd];
            return uint.MaxValue;
        }

        private bool ReadCore(uint selector, out ulong[] output)
        {
            Log($"d5:{selector:X8}");
            var index = readIndex++;
            var core = ((int)(selector >> 28), (int)((selector >> 20) & 0xF));
            var steps = Steps.GetValueOrDefault(core);
            output = new ulong[6];
            output[0] = steps == 0 ? 0UL : (uint)(steps & 0xFFFFF);
            switch (ReadFault?.Invoke(selector, index))
            {
                case "fail":
                    output = [];
                    return false;
                case "short":
                    output = new ulong[3];
                    return true;
                case "echo":
                    output[0] = selector;
                    break;
                case "ones":
                    output[0] = uint.MaxValue;
                    break;
                case "high":
                    output[0] |= 0x1_0000_0000UL;
                    break;
            }
            return true;
        }

        private bool SetAllCore(uint argument, out ulong[] output)
        {
            Log($"07:{argument:X8}");
            output = new ulong[6];
            SendEntered.Set();
            HoldSend?.Wait(TimeSpan.FromSeconds(10));
            DuringSend?.Invoke();
            var steps = argument == 0 ? 0 : (int)argument - 0x100000;
            switch (Send)
            {
                case SendBehavior.Apply:
                case SendBehavior.ApplyThenFail:
                    SetAll(steps);
                    break;
                case SendBehavior.FirstCcdOnly:
                    foreach (var core in ActiveCores().Where(core => core.Item1 == 0)) Steps[core] = steps;
                    break;
            }
            return Send switch
            {
                SendBehavior.ApplyThenFail or SendBehavior.Fail => false,
                SendBehavior.ShortReply => ShortReply(out output),
                SendBehavior.Throw => throw new IOException("device gone"),
                _ => true
            };
        }

        private static bool ShortReply(out ulong[] output)
        {
            output = new ulong[2];
            return true;
        }

        public void Disposed() => Disposals++;
    }

    private sealed class FakeModule(FakeAmdHardware hardware, bool smu, bool available) : IPawnIoModule
    {
        public bool IsAvailable => available;

        // A load failure message can name a local path; only the fixed code may reach a log.
        public string AvailabilityReason => available
            ? "loaded"
            : @"无法载入 LibreHardwareMonitorLib：C:\Users\TestUser\AppData\Local\RevoHelper\LibreHardwareMonitorLib.dll";

        public string AvailabilityCode => available ? "loaded" : "lhm-unavailable:FileLoadException:0x80131621";

        public bool TryExecute(string function, IReadOnlyList<ulong> input, int outputLength, out ulong[] output) =>
            hardware.Execute(smu, function, input, outputLength, out output);

        public void Dispose() => hardware.Disposed();
    }

    private sealed class FakePciLock : IPciBusLock
    {
        public Queue<PciBusLockFailure> Results { get; } = new();

        public int Enters { get; private set; }

        public int Releases { get; private set; }

        public bool Held { get; private set; }

        public List<int> Threads { get; } = [];

        public List<string> Violations { get; } = [];

        public PciBusLockFailure TryEnter(TimeSpan timeout, out IDisposable? holder)
        {
            if (timeout != AmdCurveController.LockTimeout) Violations.Add($"timeout {timeout}");
            Enters++;
            holder = null;
            var result = Results.Count > 0 ? Results.Dequeue() : PciBusLockFailure.None;
            if (result != PciBusLockFailure.None) return result;
            if (Held) Violations.Add("entered twice");
            Held = true;
            Threads.Add(Environment.CurrentManagedThreadId);
            holder = new Holder(this);
            return PciBusLockFailure.None;
        }

        private sealed class Holder(FakePciLock owner) : IDisposable
        {
            public void Dispose()
            {
                if (!owner.Held) owner.Violations.Add("released while not held");
                if (owner.Threads[^1] != Environment.CurrentManagedThreadId) owner.Violations.Add("released on another thread");
                owner.Held = false;
                owner.Releases++;
            }
        }
    }

    private sealed class FakeJournal : IAmdCurveJournal
    {
        public string State { get; private set; } = "previous";

        public List<string> Events { get; } = [];

        public bool FailPending { get; set; }

        public bool ThrowOnPending { get; set; }

        public bool FailOutcome { get; set; }

        public bool FailRevert { get; set; }

        public Action? OnPending { get; set; }

        public bool TryRecordPending(AmdCurveJournalEntry entry)
        {
            Assert.Equal(AmdCurveJournalEntry.FormatVersion, 1);
            if (ThrowOnPending) throw new IOException("disk full");
            Events.Add("pending");
            if (FailPending) return false;
            State = "pending";
            OnPending?.Invoke();
            return true;
        }

        public bool TryRevertPending(AmdCurveJournalEntry entry)
        {
            Events.Add("revert");
            if (FailRevert) return false;
            State = "previous";
            return true;
        }

        public bool TryRecordOutcome(AmdCurveJournalEntry entry, AmdCurveJournalState state, int matchedCores, int totalCores)
        {
            Events.Add($"outcome:{state}:{matchedCores}/{totalCores}");
            if (FailOutcome) return false;
            State = state.ToString();
            return true;
        }
    }
}
