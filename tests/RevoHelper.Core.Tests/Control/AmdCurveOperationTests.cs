using RevoHelper.Core.Control;

namespace RevoHelper.Core.Tests.Control;

public sealed class AmdCurveOperationTests
{
    private static readonly (int Ccd, int Slot)[] FourCores = [(0, 0), (0, 1), (1, 0), (1, 1)];

    [Theory]
    [InlineData(-30, true)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(-31, false)]
    [InlineData(1, false)]
    public void IsValidSteps_AcceptsMinus30ToZero(int steps, bool valid)
    {
        Assert.Equal(valid, AmdCurveRules.IsValidSteps(steps));
    }

    [Fact]
    public void Combine_TwoIdenticalCompleteRoundsGiveAUniformValue()
    {
        var summary = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -5, -5), Round(-5, -5, -5, -5).AsEnumerable().Reverse().ToList());

        Assert.True(summary.IsComplete);
        Assert.Equal(-5, summary.UniformSteps);
        Assert.Equal(4, summary.CountMatching(-5));
        Assert.False(summary.IsPerCoreDifferent);
    }

    [Fact]
    public void Combine_PerCoreValuesAreCompleteButNotUniform()
    {
        var summary = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -10, -10), Round(-5, -5, -10, -10));

        Assert.True(summary.IsComplete);
        Assert.Null(summary.UniformSteps);
        Assert.True(summary.IsPerCoreDifferent);
        Assert.Equal(2, summary.CountMatching(-5));
    }

    [Fact]
    public void Combine_ARoundThatDisagreesOrMissesACoreIsIncomplete()
    {
        var changed = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -5, -5), Round(-5, -5, -5, 0));
        var missing = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -5, -5), Round(-5, -5, -5, -5).Take(3).ToList());
        var noSecond = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -5, -5), null);
        var invalid = AmdCurveReadSummary.Combine(FourCores, Round(-5, -5, -5, -5),
            [.. Round(-5, -5, -5).Take(3), new AmdCurveCoreValue(1, 1, null, "回显")]);

        Assert.False(changed.IsComplete);
        Assert.Equal(3, changed.CountMatching(-5));
        Assert.Contains("两轮不同", changed.ProblemSummary(), StringComparison.Ordinal);
        Assert.False(missing.IsComplete);
        Assert.Equal(3, missing.ConsistentCores);
        Assert.False(noSecond.IsComplete);
        Assert.Equal(0, noSecond.ConsistentCores);
        Assert.False(invalid.IsComplete);
        Assert.Contains("C1.1=回显", invalid.ProblemSummary(), StringComparison.Ordinal);
    }

    [Fact]
    public void Combine_DuplicateOrUnexpectedPositionsAreNeverComplete()
    {
        var duplicate = AmdCurveReadSummary.Combine(FourCores, [.. Round(0, 0, 0, 0), new AmdCurveCoreValue(0, 0, 0)], Round(0, 0, 0, 0));
        var unexpected = AmdCurveReadSummary.Combine(FourCores, [.. Round(0, 0, 0, 0), new AmdCurveCoreValue(1, 7, 0)], Round(0, 0, 0, 0));

        Assert.False(duplicate.IsComplete);
        Assert.Equal(0, duplicate.CountMatching(0));
        Assert.False(unexpected.IsComplete);
    }

    [Fact]
    public void DecideApply_FirstTakeoverNeedsAllZero()
    {
        var zero = Summary(0, 0, 0, 0);

        Assert.Equal(AmdCurveApplyVerdict.Proceed, AmdCurveRules.DecideApply(zero, -5, AmdCurveOwnership.None).Verdict);
        Assert.Equal(AmdCurveApplyVerdict.AlreadyAtTarget, AmdCurveRules.DecideApply(zero, 0, AmdCurveOwnership.None).Verdict);
        Assert.Equal(AmdCurveApplyVerdict.ExternalCurve, AmdCurveRules.DecideApply(Summary(-10, -10, -10, -10), -5, AmdCurveOwnership.None).Verdict);
        Assert.Equal(AmdCurveApplyVerdict.ExternalCurve, AmdCurveRules.DecideApply(Summary(3, 3, 3, 3), 0, AmdCurveOwnership.None).Verdict);
        Assert.Equal(AmdCurveApplyVerdict.PerCoreCurve, AmdCurveRules.DecideApply(Summary(0, 0, -5, -5), -5, AmdCurveOwnership.None).Verdict);
        var unreadable = AmdCurveReadSummary.Combine(FourCores, Round(0, 0, 0, 0), Round(0, 0, 0));
        Assert.Equal(AmdCurveApplyVerdict.BaselineUnreadable, AmdCurveRules.DecideApply(unreadable, -5, AmdCurveOwnership.None).Verdict);
    }

    [Fact]
    public void DecideApply_AlreadyAtTargetNeverAddsOwnership()
    {
        var decision = AmdCurveRules.DecideApply(Summary(-5, -5, -5, -5), -5, AmdCurveOwnership.None);

        Assert.Equal(AmdCurveApplyVerdict.AlreadyAtTarget, decision.Verdict);
        Assert.Equal(AmdCurveOwnership.None, decision.Ownership);
    }

    [Fact]
    public void DecideApply_LaterChangesNeedTheOwnedValueOrZero()
    {
        var owned = new AmdCurveOwnership(-5, null);

        Assert.Equal(AmdCurveApplyVerdict.Proceed, AmdCurveRules.DecideApply(Summary(-5, -5, -5, -5), -10, owned).Verdict);
        Assert.Equal(AmdCurveApplyVerdict.Proceed, AmdCurveRules.DecideApply(Summary(-5, -5, -5, -5), 0, owned).Verdict);
        var reset = AmdCurveRules.DecideApply(Summary(0, 0, 0, 0), -10, owned);
        Assert.Equal(AmdCurveApplyVerdict.Proceed, reset.Verdict);
        Assert.Null(reset.Ownership.VerifiedSteps);

        var external = AmdCurveRules.DecideApply(Summary(-8, -8, -8, -8), -10, owned);
        Assert.Equal(AmdCurveApplyVerdict.ExternalChange, external.Verdict);
        Assert.Equal(AmdCurveOwnership.None, external.Ownership);

        var perCore = AmdCurveRules.DecideApply(Summary(-5, -5, -8, -8), 0, owned);
        Assert.Equal(AmdCurveApplyVerdict.PerCoreCurve, perCore.Verdict);
        Assert.Null(perCore.Ownership.VerifiedSteps);
    }

    [Fact]
    public void DecideApply_AnUnconfirmedRequestIsSettledByTheBaselineButNothingIsSent()
    {
        var pending = new AmdCurveOwnership(null, -10);
        var incomplete = AmdCurveReadSummary.Combine(FourCores, Round(0, 0, 0, 0), Round(0, 0, 0));

        var unread = AmdCurveRules.DecideApply(incomplete, -5, pending);
        var didNotTake = AmdCurveRules.DecideApply(Summary(0, 0, 0, 0), 0, pending);
        var took = AmdCurveRules.DecideApply(Summary(-10, -10, -10, -10), 0, pending);
        var other = AmdCurveRules.DecideApply(Summary(-12, -12, -12, -12), 0, pending);
        var mixed = AmdCurveRules.DecideApply(Summary(-10, -10, 0, 0), -4, pending);

        Assert.All(new[] { unread, didNotTake, took, other, mixed },
            decision => Assert.Equal(AmdCurveApplyVerdict.PendingUnresolved, decision.Verdict));
        Assert.Equal(pending, unread.Ownership);
        Assert.Equal(AmdCurveOwnership.None, didNotTake.Ownership);
        Assert.Equal(new AmdCurveOwnership(-10, null), took.Ownership);
        Assert.Equal("上一次请求已按当前读数核对，本次未发送。请再点一次“应用”。", took.Reason);
        // A third value or cores that differ: given up for good, and still nothing is sent on this click.
        Assert.Equal(AmdCurveOwnership.None, other.Ownership);
        Assert.Equal(AmdCurveOwnership.None, mixed.Ownership);
        Assert.Equal("曲线读数与上一次请求不符，已停止接管，未发送。", other.Reason);
    }

    [Fact]
    public void Contradicts_OnlyACompleteReadingThatIsNeitherTheRequestNorTheValueBefore()
    {
        var incomplete = AmdCurveReadSummary.Combine(FourCores, Round(-7, -7, -7, -7), Round(-7, -7, -7));

        Assert.False(AmdCurveRules.Contradicts(Summary(-10, -10, -10, -10), -10, 0));
        Assert.False(AmdCurveRules.Contradicts(Summary(0, 0, 0, 0), -10, 0));
        Assert.False(AmdCurveRules.Contradicts(incomplete, -10, 0));
        Assert.True(AmdCurveRules.Contradicts(Summary(-7, -7, -7, -7), -10, 0));
        Assert.True(AmdCurveRules.Contradicts(Summary(-10, -10, 0, 0), -10, 0));
    }

    [Fact]
    public void AfterRead_SettlesAPendingRequestOnlyFromACompleteUniformReading()
    {
        var pending = new AmdCurveOwnership(-5, -10);

        Assert.Equal(new AmdCurveOwnership(-10, null), AmdCurveRules.AfterRead(Summary(-10, -10, -10, -10), pending));
        Assert.Equal(new AmdCurveOwnership(-5, null), AmdCurveRules.AfterRead(Summary(-5, -5, -5, -5), pending));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(0, 0, 0, 0), pending));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(-7, -7, -7, -7), pending));
        // A complete read with per-core values contradicts the claim: it is given up, not kept pending.
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(-10, -10, -5, -5), pending));
        var incomplete = AmdCurveReadSummary.Combine(FourCores, Round(-10, -10, -10, -10), Round(-10, -10, -10));
        Assert.Equal(pending, AmdCurveRules.AfterRead(incomplete, pending));
    }

    [Fact]
    public void AfterRead_WithoutPendingDropsOwnershipWhenTheValueChanged()
    {
        var owned = new AmdCurveOwnership(-5, null);

        Assert.Equal(owned, AmdCurveRules.AfterRead(Summary(-5, -5, -5, -5), owned));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(-9, -9, -9, -9), owned));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(0, 0, 0, 0), owned));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterRead(Summary(-5, -5, -9, -9), owned));
    }

    [Fact]
    public void ClassifyApply_VerifiedNeedsEveryCoreInBothRounds()
    {
        Assert.Equal(AmdCurveOutcomeKind.Verified, AmdCurveRules.ClassifyApply(-5, true, Summary(-5, -5, -5, -5)));
        Assert.Equal(AmdCurveOutcomeKind.Verified, AmdCurveRules.ClassifyApply(-5, false, Summary(-5, -5, -5, -5)));
        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, AmdCurveRules.ClassifyApply(-5, true, Summary(-5, -5, 0, 0)));
        Assert.Equal(AmdCurveOutcomeKind.SendUncertain, AmdCurveRules.ClassifyApply(-5, false, Summary(0, 0, 0, 0)));
        Assert.Equal(AmdCurveOutcomeKind.AcceptedUnverified, AmdCurveRules.ClassifyApply(-5, true, null));
        Assert.Equal(AmdCurveOutcomeKind.Verified, AmdCurveRules.ClassifyApply(0, true, Summary(0, 0, 0, 0)));
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, AmdCurveRules.ClassifyApply(0, true, Summary(-5, -5, -5, -5)));
        Assert.Equal(AmdCurveOutcomeKind.RestoreUnconfirmed, AmdCurveRules.ClassifyApply(0, false, null));
    }

    [Fact]
    public void AfterApply_VerifiedConfirms_AContradictingReadbackGivesUp_AnythingElseStaysPending()
    {
        var owned = new AmdCurveOwnership(-5, null);
        var incomplete = AmdCurveReadSummary.Combine(FourCores, Round(-10, -10, -10, -10), Round(-10, -10, -10));

        Assert.Equal(new AmdCurveOwnership(-10, null),
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.Verified, -10, -5, Summary(-10, -10, -10, -10), owned));
        Assert.Equal(AmdCurveOwnership.None, AmdCurveRules.AfterApply(AmdCurveOutcomeKind.Verified, 0, -5, Summary(0, 0, 0, 0), owned));
        // Every core still at the value before, a readback that is not complete, or none: not known yet.
        Assert.Equal(new AmdCurveOwnership(-5, -10),
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.SendUncertain, -10, -5, Summary(-5, -5, -5, -5), owned));
        Assert.Equal(new AmdCurveOwnership(-5, -10), AmdCurveRules.AfterApply(AmdCurveOutcomeKind.AcceptedUnverified, -10, -5, incomplete, owned));
        Assert.Equal(new AmdCurveOwnership(-5, -10), AmdCurveRules.AfterApply(AmdCurveOutcomeKind.SendUncertain, -10, -5, null, owned));
        Assert.Equal(new AmdCurveOwnership(-5, 0),
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.RestoreUnconfirmed, 0, -5, Summary(-5, -5, -5, -5), owned));
        // Cores that differ, or a third value: the claim is given up for good.
        Assert.Equal(AmdCurveOwnership.None,
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.AcceptedUnverified, -10, -5, Summary(-10, -10, -5, -5), owned));
        Assert.Equal(AmdCurveOwnership.None,
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.AcceptedUnverified, -10, -5, Summary(-12, -12, -12, -12), owned));
        Assert.Equal(AmdCurveOwnership.None,
            AmdCurveRules.AfterApply(AmdCurveOutcomeKind.RestoreUnconfirmed, 0, -5, Summary(0, 0, -5, -5), owned));
    }

    private static List<AmdCurveCoreValue> Round(params int[] steps) =>
        steps.Select((value, index) => new AmdCurveCoreValue(FourCores[index].Ccd, FourCores[index].Slot, value)).ToList();

    private static AmdCurveReadSummary Summary(params int[] steps) =>
        AmdCurveReadSummary.Combine(FourCores, Round(steps), Round(steps).AsEnumerable().Reverse().ToList());
}
