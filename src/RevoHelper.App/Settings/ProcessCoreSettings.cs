using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RevoHelper.Core.Control.ProcessCores;
using RevoHelper.Hardware.Windows;

namespace RevoHelper.App.Settings;

/// <summary>A program, by its file name, and the logical processors it may use.</summary>
/// <param name="DisplayName">What it calls itself, kept with <paramref name="Path"/> to show it while it is not running.</param>
public sealed record ProcessCoreAssignment(string Program, int[] Processors, string? DisplayName = null, string? Path = null)
{
    [JsonIgnore]
    public ulong Cores => CoreSet.Of(Processors ?? []);
}

public sealed record ProcessCoreSettings(bool Enabled = true, ProcessCoreAssignment[]? Assignments = null)
{
    public ProcessCoreSettings Normalize() => this with
    {
        Assignments = [.. (Assignments ?? [])
            .Where(assignment => assignment is not null && IsProgramName(assignment.Program) && assignment.Cores != 0)
            .DistinctBy(assignment => assignment.Program, StringComparer.OrdinalIgnoreCase)
            .Select(assignment => assignment with { Processors = CoreSet.Members(assignment.Cores) })]
    };

    /// <summary>A plain file name: an assignment never names a folder.</summary>
    public static bool IsProgramName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}

public sealed class ProcessCoreSettingsStore(string path)
{
    /// <summary>Room for some 50,000 assignments. It only keeps a huge file that is not ours from being read.</summary>
    private const long MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private string BackupPath => path + ".bak";

    public ProcessCoreSettings Load() => (TryRead(path) ?? TryRead(BackupPath) ?? new()).Normalize();

    public void Save(ProcessCoreSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, settings.Normalize(), Options);
            stream.Flush(flushToDisk: true); // On disk before it replaces the good file.
        }
        // A power cut can leave a file unreadable; the one before it then still loads.
        if (TryRead(path) is not null)
        {
            try { File.Copy(path, BackupPath, overwrite: true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        SettingsFile.Replace(temporary, path);
    }

    private static ProcessCoreSettings? TryRead(string file)
    {
        try
        {
            return !File.Exists(file) || new FileInfo(file).Length > MaximumBytes ? null
                : JsonSerializer.Deserialize<ProcessCoreSettings>(File.ReadAllText(file), Options);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
