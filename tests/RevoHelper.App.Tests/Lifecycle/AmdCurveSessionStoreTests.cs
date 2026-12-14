using System.IO;
using RevoHelper.App.Lifecycle;
using RevoHelper.Core.Control;

namespace RevoHelper.App.Tests.Lifecycle;

// amd-co-session.json only reminds the user after an abnormal exit. It never proves ownership or retries.
public sealed class AmdCurveSessionStoreTests : IDisposable
{
    private const string Sku = "9955HX";
    private const string Signature = "1Ah/44h/0 pkg0";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "revohelper-amd-co-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset now = new(2026, 12, 13, 6, 0, 0, TimeSpan.Zero);

    private string FilePath => Path.Combine(directory, AmdCurveSessionStore.FileName);

    public void Dispose()
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void NoRecord_NeedsNoReminder()
    {
        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(Sku, Signature));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void PendingRecord_IsOnDiskBeforeTheWriteMayStart()
    {
        var session = Guid.NewGuid();

        Assert.True(Store(session).TryRecordPending(Entry(session)));

        var text = File.ReadAllText(FilePath);
        Assert.Contains("\"state\": \"Pending\"", text, StringComparison.Ordinal);
        Assert.Contains("\"cleanExit\": false", text, StringComparison.Ordinal);
        Assert.Contains(session.ToString(), text, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void AbnormalExitAfterAnOutcome_RemindsTheNextRun()
    {
        var first = Guid.NewGuid();
        var store = Store(first);
        var entry = Entry(first);
        Assert.True(store.TryRecordPending(entry));
        Assert.True(store.TryRecordOutcome(entry, AmdCurveJournalState.Verified, 16, 16));

        Assert.Equal(AmdCurveStartupNotice.AbnormalExit, Store(Guid.NewGuid()).Inspect(Sku, Signature));
        // The run that wrote it is not reminded of itself.
        Assert.Equal(AmdCurveStartupNotice.None, store.Inspect(Sku, Signature));
    }

    [Fact]
    public void CleanExitAfterAnOutcome_NeedsNoReminder()
    {
        var first = Guid.NewGuid();
        var store = Store(first);
        var entry = Entry(first);
        store.TryRecordPending(entry);
        store.TryRecordOutcome(entry, AmdCurveJournalState.Unverified, 8, 16);

        store.MarkCleanExit();

        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Fact]
    public void CleanExitWhileTheRecordIsStillPending_RemindsAboutAnUnfinishedRecord()
    {
        var first = Guid.NewGuid();
        var store = Store(first);
        store.TryRecordPending(Entry(first));

        store.MarkCleanExit();

        Assert.Equal(AmdCurveStartupNotice.UnfinishedRecord, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Fact]
    public void MarkCleanExit_LeavesAnotherRunsRecordAlone()
    {
        var crashed = Guid.NewGuid();
        var store = Store(crashed);
        var entry = Entry(crashed);
        store.TryRecordPending(entry);
        store.TryRecordOutcome(entry, AmdCurveJournalState.Verified, 16, 16);

        Store(Guid.NewGuid()).MarkCleanExit();

        Assert.Equal(AmdCurveStartupNotice.AbnormalExit, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Fact]
    public void RevertPending_RestoresThePreviousRecord_OrRemovesTheFile()
    {
        var first = Guid.NewGuid();
        var store = Store(first);
        var entry = Entry(first);
        store.TryRecordPending(entry);
        Assert.True(store.TryRevertPending(entry));
        Assert.False(File.Exists(FilePath));

        store.TryRecordPending(entry);
        store.TryRecordOutcome(entry, AmdCurveJournalState.Verified, 16, 16);
        var before = File.ReadAllBytes(FilePath);
        var second = Entry(first, target: -8);
        store.TryRecordPending(second);
        Assert.NotEqual(before, File.ReadAllBytes(FilePath));

        Assert.True(store.TryRevertPending(second));

        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void TryRevertPending_OnlyPutsBackThisRunsPendingRecordOfThatOperation()
    {
        var first = Guid.NewGuid();
        var store = Store(first);
        var entry = Entry(first);
        Assert.True(store.TryRecordPending(entry));

        // Another operation is not this one's to revert; the pending record stays.
        Assert.False(store.TryRevertPending(Entry(first)));
        Assert.True(File.Exists(FilePath));

        // The file now holds something else: it is left as it is and the revert says so.
        var other = Guid.NewGuid();
        Assert.True(Store(other).TryRecordPending(Entry(other)));
        var replaced = File.ReadAllBytes(FilePath);
        Assert.False(store.TryRevertPending(entry));
        Assert.Equal(replaced, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void TryRecordPending_RefusesWhenTheOldRecordCannotBeKeptWhole()
    {
        Directory.CreateDirectory(directory);
        var oversized = Enumerable.Repeat((byte)'x', 16385).ToArray();
        File.WriteAllBytes(FilePath, oversized);
        var session = Guid.NewGuid();
        var store = Store(session);

        Assert.False(store.TryRecordPending(Entry(session)));
        Assert.False(store.TryRevertPending(Entry(session)));
        Assert.Equal(oversized, File.ReadAllBytes(FilePath));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));

        // At the next start it is archived as unreadable, never cut short or zeroed.
        Assert.Equal(AmdCurveStartupNotice.Unreadable, Store(Guid.NewGuid()).Inspect(Sku, Signature));
        Assert.False(File.Exists(FilePath));
        Assert.Equal(oversized, File.ReadAllBytes(Assert.Single(Directory.GetFiles(directory, "*.corrupt-*"))));
    }

    [Fact]
    public void AnAcknowledgedRecord_NeedsNoReminder_ButOnlyAnotherRunsRecordIsAcknowledged()
    {
        var crashed = Guid.NewGuid();
        var old = Store(crashed);
        var entry = Entry(crashed);
        old.TryRecordPending(entry);
        old.TryRecordOutcome(entry, AmdCurveJournalState.Verified, 16, 16);

        // A run's own record is never acknowledged: a crash after it must still be reminded.
        old.MarkAcknowledged();
        Assert.Equal(AmdCurveStartupNotice.AbnormalExit, Store(Guid.NewGuid()).Inspect(Sku, Signature));

        Store(Guid.NewGuid()).MarkAcknowledged();
        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Theory]
    [InlineData("7945HX", Signature)]
    [InlineData(Sku, "19h/61h/2 pkg1")]
    public void ARecordOfAnotherProcessor_NeedsNoReminder(string sku, string signature)
    {
        var crashed = Guid.NewGuid();
        var store = Store(crashed);
        var entry = Entry(crashed);
        store.TryRecordPending(entry);

        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(sku, signature));
    }

    [Fact]
    public void ARecordOlderThanThirtyDays_NeedsNoReminder()
    {
        var crashed = Guid.NewGuid();
        var store = Store(crashed);
        store.TryRecordPending(Entry(crashed));
        now += AmdCurveSessionStore.ReminderLifetime + TimeSpan.FromMinutes(1);

        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"formatVersion\": 1, \"cleanExit\": false, \"acknowledged\": false}")]
    [InlineData("\0\0\0\0")]
    public void AnUnreadableRecord_IsArchivedAndRemindedOnce(string content)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, content);

        Assert.Equal(AmdCurveStartupNotice.Unreadable, Store(Guid.NewGuid()).Inspect(Sku, Signature));

        Assert.False(File.Exists(FilePath));
        Assert.Single(Directory.GetFiles(directory, AmdCurveSessionStore.FileName + ".corrupt-*"));
        Assert.Equal(AmdCurveStartupNotice.None, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Fact]
    public void ARecordWithAnInvalidTarget_IsTreatedAsUnreadable()
    {
        var crashed = Guid.NewGuid();
        Store(crashed).TryRecordPending(Entry(crashed));
        File.WriteAllText(FilePath, File.ReadAllText(FilePath).Replace("\"targetSteps\": -5", "\"targetSteps\": -50", StringComparison.Ordinal));

        Assert.Equal(AmdCurveStartupNotice.Unreadable, Store(Guid.NewGuid()).Inspect(Sku, Signature));
    }

    [Fact]
    public void TryRecordPending_IsFalseWhenTheRecordCannotBeWritten()
    {
        // A folder where the file should be: nothing can be read or replaced there.
        Directory.CreateDirectory(FilePath);
        var session = Guid.NewGuid();
        var store = Store(session);

        Assert.False(store.TryRecordPending(Entry(session)));
        Assert.False(store.TryRecordOutcome(Entry(session), AmdCurveJournalState.Verified, 16, 16));
        Assert.False(store.TryRevertPending(Entry(session)));
        store.MarkCleanExit();
        Assert.Equal(AmdCurveStartupNotice.None, store.Inspect(Sku, Signature));
    }

    private AmdCurveSessionStore Store(Guid session) => new(FilePath, session, () => now);

    private static AmdCurveJournalEntry Entry(Guid session, int target = -5) => new(
        Guid.NewGuid(),
        session,
        Sku,
        "FireRange",
        Signature,
        "84.79.0",
        "N.1.07",
        "CCD0=0x00,CCD1=0x00",
        BaselineAllZero: true,
        BaselineSteps: 0,
        TargetSteps: target,
        CreatedUtc: new DateTimeOffset(2026, 12, 13, 6, 0, 0, TimeSpan.Zero));
}
