using System.Text.Json;

namespace F2.Core;

/// <summary>One remembered terminal tab: its shell, the folder it was in,
/// and its last command (for Restart; never re-run automatically).</summary>
public sealed record TerminalTabEntry(TerminalShellKind Kind, string Folder, string? LastCommand);

/// <summary>Remembered terminal tabs in order, plus which one is active
/// (-1 when there are no tabs).</summary>
public sealed record TerminalTabState(IReadOnlyList<TerminalTabEntry> Tabs, int ActiveIndex);

/// <summary>
/// Pure terminal-tab logic: tolerant JSON round-trip for the open tabs
/// (shell kind, folder, last command) and the active index, mirroring
/// <see cref="ViewerTabs"/>. Order and duplicates are kept: two tabs may
/// sit in the same folder. File IO stays in the app layer.
/// </summary>
public static class TerminalTabStore
{
    public const int MaximumTabs = 20;
    public const int MaximumCommandLength = 2000;

    public static string Serialize(IReadOnlyList<TerminalTabEntry> tabs, int activeIndex) =>
        JsonSerializer.Serialize(new
        {
            Tabs = tabs.Take(MaximumTabs).Select(tab => new
            {
                Kind = tab.Kind == TerminalShellKind.PowerShell ? "powershell" : "git-bash",
                tab.Folder,
                LastCommand = CleanCommand(tab.LastCommand),
            }).ToArray(),
            ActiveIndex = activeIndex,
        });

    /// <summary>Never throws: corrupt or unexpected JSON yields no tabs.
    /// Entries without a folder are skipped, unknown shells fall back to
    /// Git Bash, and the active index is clamped into range.</summary>
    public static TerminalTabState Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new TerminalTabState([], -1);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Tabs", out JsonElement tabsElement) ||
                tabsElement.ValueKind != JsonValueKind.Array)
            {
                return new TerminalTabState([], -1);
            }

            int activeIndex = 0;
            if (root.TryGetProperty("ActiveIndex", out JsonElement activeElement) &&
                activeElement.ValueKind == JsonValueKind.Number &&
                activeElement.TryGetInt32(out int parsed))
            {
                activeIndex = parsed;
            }

            var tabs = new List<TerminalTabEntry>();
            foreach (JsonElement element in tabsElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object ||
                    !element.TryGetProperty("Folder", out JsonElement folderElement) ||
                    folderElement.ValueKind != JsonValueKind.String ||
                    folderElement.GetString() is not { Length: > 0 } folder)
                {
                    continue;
                }
                TerminalShellKind kind =
                    element.TryGetProperty("Kind", out JsonElement kindElement) &&
                    kindElement.ValueKind == JsonValueKind.String &&
                    kindElement.GetString() == "powershell"
                        ? TerminalShellKind.PowerShell
                        : TerminalShellKind.GitBash;
                string? lastCommand =
                    element.TryGetProperty("LastCommand", out JsonElement commandElement) &&
                    commandElement.ValueKind == JsonValueKind.String
                        ? CleanCommand(commandElement.GetString())
                        : null;
                tabs.Add(new TerminalTabEntry(kind, folder, lastCommand));
                if (tabs.Count >= MaximumTabs)
                {
                    break;
                }
            }
            int active = Math.Clamp(activeIndex, -1, tabs.Count - 1);
            if (tabs.Count > 0 && active < 0)
            {
                active = 0;
            }
            return new TerminalTabState(tabs, active);
        }
        catch (JsonException)
        {
            return new TerminalTabState([], -1);
        }
    }

    private static string? CleanCommand(string? command)
    {
        string? cleaned = command?.Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return null;
        }
        return cleaned.Length <= MaximumCommandLength
            ? cleaned
            : cleaned[..MaximumCommandLength];
    }
}
