using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RevoHelper.Core.Control;

namespace RevoHelper.App.Lifecycle;

public enum AmdCurveStartupNotice
{
    None,
    AbnormalExit,
    UnfinishedRecord,
    Unreadable
}

/// <summary>What the window asks of the local curve record.</summary>
public interface IAmdCurveSessionLog
{
    /// <summary>Whether to remind the user about the previous run on this processor. Archives an unreadable file.</summary>
    AmdCurveStartupNotice Inspect(string sku, string cpuSignature);

    /// <summary>A completed read after the reminder: the previous run's record no longer needs one.</summary>
    void MarkAcknowledged();

    /// <summary>A normal exit of this run.</summary>
    void MarkCleanExit();
}

/// <summary>
/// amd-co-session.json, the one local record of a curve request. It is written durably before a request is
/// sent and replaced with the outcome afterwards; a normal exit only sets a flag. It reminds the user after an
/// abnormal exit and is never used to restore, retry or prove that a curve belongs to this program.
/// </summary>
public sealed class AmdCurveSessionStore : IAmdCurveJournal, IAmdCurveSessionLog
{
    public const string FileName = "amd-co-session.json";
    public static readonly TimeSpan ReminderLifetime = TimeSpan.FromDays(30);
    private const int MaximumBytes = 16384;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private readonly string path;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly Lock sync = new();
    private byte[]? contentBeforePending;
    private Guid? pendingOperation;

    public AmdCurveSessionStore(string path, Guid processSessionId, Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
        ProcessSessionId = processSessionId;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public Guid ProcessSessionId { get; }

    public string FilePath => path;

    public bool TryRecordPending(AmdCurveJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (sync)
        {
            try
            {
                // The record that was there is kept in full so it can be put back. One that cannot be read in full
                // (over the size limit) is left alone, and the write does not start.
                var before = ReadBytesOrNull(out var tooLarge);
                if (tooLarge) return false;
                Write(Serialize(new Document(
                    AmdCurveJournalEntry.FormatVersion,
                    CleanExit: false,
                    Acknowledged: false,
                    Operation.From(entry, AmdCurveJournalState.Pending, 0, 0, utcNow()))));
                contentBeforePending = before;
                pendingOperation = entry.OperationId;
                return true;
            }
            catch (Exception exception) when (IsFileProblem(exception))
            {
                return false;
            }
        }
    }

    public bool TryRevertPending(AmdCurveJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (sync)
        {
            if (pendingOperation != entry.OperationId) return false;
            var before = contentBeforePending;
            pendingOperation = null;
            contentBeforePending = null;
            try
            {
                // Only this run's pending record of this operation is put back; anything else in the file stays.
                if (ReadBytesOrNull(out _) is not { } bytes ||
                    Parse(bytes) is not { } current ||
                    current.Operation.ProcessSessionId != ProcessSessionId ||
                    current.Operation.OperationId != entry.OperationId ||
                    current.Operation.State != AmdCurveJournalState.Pending)
                    return false;
                if (before is null) File.Delete(path);
                else Write(before);
                return true;
            }
            catch (Exception exception) when (IsFileProblem(exception))
            {
                // The pending record stays. It only causes an extra reminder.
                return false;
            }
        }
    }

    public bool TryRecordOutcome(AmdCurveJournalEntry entry, AmdCurveJournalState state, int matchedCores, int totalCores)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (sync)
        {
            pendingOperation = null;
            contentBeforePending = null;
            try
            {
                Write(Serialize(new Document(
                    AmdCurveJournalEntry.FormatVersion,
                    CleanExit: false,
                    Acknowledged: false,
                    Operation.From(entry, state, matchedCores, totalCores, utcNow()))));
                return true;
            }
            catch (Exception exception) when (IsFileProblem(exception))
            {
                return false;
            }
        }
    }

    public AmdCurveStartupNotice Inspect(string sku, string cpuSignature)
    {
        lock (sync)
        {
            Document? document;
            try
            {
                var bytes = ReadBytesOrNull(out var tooLarge);
                if (bytes is null && !tooLarge) return AmdCurveStartupNotice.None;
                document = bytes is null ? null : Parse(bytes);
            }
            catch (Exception exception) when (IsFileProblem(exception))
            {
                return AmdCurveStartupNotice.None;
            }

            if (document is null)
            {
                ArchiveUnreadable();
                return AmdCurveStartupNotice.Unreadable;
            }

            var operation = document.Operation;
            // A record of this run, another processor, an acknowledged or an old one needs no reminder.
            if (operation.ProcessSessionId == ProcessSessionId ||
                document.Acknowledged ||
                !string.Equals(operation.Sku, sku, StringComparison.Ordinal) ||
                !string.Equals(operation.CpuSignature, cpuSignature, StringComparison.Ordinal) ||
                utcNow() - operation.UpdatedUtc > ReminderLifetime)
                return AmdCurveStartupNotice.None;
            if (!document.CleanExit) return AmdCurveStartupNotice.AbnormalExit;
            return operation.State == AmdCurveJournalState.Pending
                ? AmdCurveStartupNotice.UnfinishedRecord
                : AmdCurveStartupNotice.None;
        }
    }

    public void MarkAcknowledged() =>
        Update(document => document.Operation.ProcessSessionId != ProcessSessionId && !document.Acknowledged
            ? document with { Acknowledged = true }
            : null);

    public void MarkCleanExit() =>
        Update(document => document.Operation.ProcessSessionId == ProcessSessionId && !document.CleanExit
            ? document with { CleanExit = true }
            : null);

    private void Update(Func<Document, Document?> change)
    {
        lock (sync)
        {
            try
            {
                if (ReadBytesOrNull(out _) is not { } bytes || Parse(bytes) is not { } document) return;
                if (change(document) is { } changed) Write(Serialize(changed));
            }
            catch (Exception exception) when (IsFileProblem(exception))
            {
                // Best effort: a missing flag only causes an extra reminder.
            }
        }
    }

    /// <summary>The whole file, or null when there is none. A file over the limit is never read: tooLarge says so.</summary>
    private byte[]? ReadBytesOrNull(out bool tooLarge)
    {
        tooLarge = false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes)
            {
                tooLarge = true;
                return null;
            }
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static Document? Parse(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) return null;
        try
        {
            var document = JsonSerializer.Deserialize<Document>(bytes, Options);
            return document is not null && IsValid(document) ? document : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsValid(Document document) =>
        document.FormatVersion == AmdCurveJournalEntry.FormatVersion &&
        document.Operation is { } operation &&
        operation.ProcessSessionId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(operation.Sku) &&
        operation.CpuSignature is not null &&
        AmdCurveRules.IsValidSteps(operation.TargetSteps) &&
        operation.BaselineSteps is >= -100 and <= 100 &&
        Enum.IsDefined(operation.State) &&
        operation.TotalCores is >= 0 and <= 32 &&
        operation.MatchedCores >= 0 && operation.MatchedCores <= operation.TotalCores;

    private static byte[] Serialize(Document document) => JsonSerializer.SerializeToUtf8Bytes(document, Options);

    private void Write(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path)) File.Replace(temporaryPath, path, null);
            else File.Move(temporaryPath, path);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private void ArchiveUnreadable()
    {
        try
        {
            File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
        }
        catch (Exception exception) when (IsFileProblem(exception))
        {
            // Left in place: the reminder shows again next time.
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsFileProblem(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;

    private sealed record Document(
        int FormatVersion,
        bool CleanExit,
        bool Acknowledged,
        Operation Operation);

    private sealed record Operation(
        Guid OperationId,
        Guid ProcessSessionId,
        string Sku,
        string Platform,
        string CpuSignature,
        string SmuVersion,
        string BiosVersion,
        string CoreMap,
        bool BaselineAllZero,
        int BaselineSteps,
        int TargetSteps,
        DateTimeOffset CreatedUtc,
        AmdCurveJournalState State,
        int MatchedCores,
        int TotalCores,
        DateTimeOffset UpdatedUtc)
    {
        public static Operation From(AmdCurveJournalEntry entry, AmdCurveJournalState state, int matched, int total, DateTimeOffset now) =>
            new(entry.OperationId, entry.ProcessSessionId, entry.Sku, entry.Platform, entry.CpuSignature, entry.SmuVersion,
                entry.BiosVersion, entry.CoreMap, entry.BaselineAllZero, entry.BaselineSteps, entry.TargetSteps,
                entry.CreatedUtc, state, matched, total, now);
    }
}
