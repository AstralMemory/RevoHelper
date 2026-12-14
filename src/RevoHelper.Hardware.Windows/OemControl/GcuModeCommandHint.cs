using System.Text.Json;

namespace RevoHelper.Hardware.Windows.OemControl;

/// <summary>
/// A mode or Turbo strategy command seen on Fan/Control, from the official console, its tray or this app, and
/// what a fresh status shows once it took effect. Only the actions the official home page is known to send
/// count (docs/research/gcu-platform-mode-contract.md); a status request or any other action is no hint.
/// </summary>
/// <param name="ProfileIndex">The profile the command names, as the status reports it: the stock index for Office,
/// Balanced and Turbo, the 0-based slot for Custom. Null when the command names none, as a strategy command never does.</param>
public sealed record GcuModeCommandHint(string Action, int OperatingMode, int? ProfileIndex)
{
    public static GcuModeCommandHint? Parse(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Action", out var actionElement) ||
                actionElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var action = actionElement.GetString()!;
            return action switch
            {
                "OPERATING_OFFICE_MODE" => new(action, 0, ReadProfileIndex(root)),
                "OPERATING_GAMING_MODE" => new(action, 1, ReadProfileIndex(root)),
                "OPERATING_TURBO_MODE" => new(action, 2, ReadProfileIndex(root)),
                "OPERATING_CUSTOM_MODE" => new(action, 3, ReadProfileIndex(root)),
                // A Turbo strategy only takes effect in Turbo, so that is what it waits to see.
                "SET_CPU_CORE_OFFSET_SILENT" or "SET_CPU_CORE_OFFSET_EXTREME" => new(action, 2, null),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when this one status shows the target by the rules the mode switch confirms its own commands with
    /// (GcuPlatformModeController.ModeMatches and TurboStrategyMatches): the mode with the profile the command named, a
    /// Custom slot the home page can show, or Turbo with this strategy's flag and not the other one. A status that
    /// shows only part of that confirms nothing, so the reads go on. Pass the status as received, never one merged
    /// with fields kept from an earlier one.
    /// </summary>
    public bool IsConfirmedBy(GcuCpuPolicyStatus status) => status.OperatingMode == OperatingMode && Action switch
    {
        "OPERATING_OFFICE_MODE" => StockProfileMatches(status.OfficeProfileIndex),
        "OPERATING_GAMING_MODE" => StockProfileMatches(status.GamingProfileIndex),
        "OPERATING_TURBO_MODE" => StockProfileMatches(status.TurboProfileIndex),
        "OPERATING_CUSTOM_MODE" => status.CustomProfileIndex is >= 0 and <= 4 &&
            (ProfileIndex is not { } slot || status.CustomProfileIndex == slot),
        "SET_CPU_CORE_OFFSET_SILENT" => status.SupportsTurboStrategies && status.Silent == 1 && status.Extreme != 1,
        "SET_CPU_CORE_OFFSET_EXTREME" => status.SupportsTurboStrategies && status.Extreme == 1 && status.Silent != 1,
        _ => false
    };

    // As in the mode switch: firmware may omit the index of its sole stock profile.
    private bool StockProfileMatches(int? reported) =>
        ProfileIndex is not { } requested || reported == requested || (reported is null && requested == 0);

    private static int? ReadProfileIndex(JsonElement root)
    {
        if (!root.TryGetProperty("ProfileIndex", out var index)) return null;
        return index.ValueKind switch
        {
            JsonValueKind.Number when index.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(index.GetString(), out var text) => text,
            _ => null
        };
    }
}
