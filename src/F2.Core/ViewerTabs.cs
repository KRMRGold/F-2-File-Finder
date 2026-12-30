using System.Text.Json;

namespace F2.Core;

/// <summary>Where the caret and scroll sat in one text file in the viewer.</summary>
public sealed record ViewerTextPosition(string Path, int Caret, double Scroll);

/// <summary>Open viewer tabs in order, plus which one is active
/// (-1 when there are no tabs).</summary>
public sealed record ViewerTabState(IReadOnlyList<string> Paths, int ActiveIndex);

/// <summary>Back/forward history for one viewer tab: the files that tab
/// has shown, in order. Wheel browsing, arrow-key selection and Play
/// next replace a tab's file in place; this is how Alt+Left/Right gets
/// back to what the tab showed before. Session-only, capped, and a new
/// entry after going back drops the forward entries, like a browser.</summary>
public sealed class ViewerTabHistory
{
    public const int MaximumEntries = 50;

    private readonly List<string> entries = [];
    private int index = -1;

    public ViewerTabHistory()
    {
    }

    public ViewerTabHistory(string path) => Push(path);

    public string? Current => index >= 0 && index < entries.Count ? entries[index] : null;
    public bool CanBack => index > 0;
    public bool CanForward => index >= 0 && index < entries.Count - 1;

    public void Push(string path)
    {
        if (LocalPaths.Comparer.Equals(Current, path))
        {
            return;
        }
        entries.RemoveRange(index + 1, entries.Count - index - 1);
        entries.Add(path);
        index = entries.Count - 1;
        while (entries.Count > MaximumEntries)
        {
            entries.RemoveAt(0);
            index--;
        }
    }

    /// <summary>Move back (-1) or forward (+1); returns the file to show,
    /// or null when there is nowhere to go.</summary>
    public string? Move(int delta)
    {
        int next = index + delta;
        if (next < 0 || next >= entries.Count)
        {
            return null;
        }
        index = next;
        return entries[index];
    }

    /// <summary>Follow a rename/move: every entry under the moved path
    /// rebases onto its new location.</summary>
    public void Rebase(string from, string to)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            entries[i] = LocalPaths.RebaseMovedPath(entries[i], from, to);
        }
    }
}

/// <summary>
/// Pure viewer-tab logic: tolerant JSON round-trip for the open tab paths
/// and active index (order and duplicates kept: an explicitly made empty
/// tab may be filled with a file another tab already holds), and for
/// per-file text positions (most-recent first, capped). The pre-0.41
/// format was a bare array of pinned paths; it still reads, as tabs with
/// the first one active. File IO stays in the app layer.
/// </summary>
public static class ViewerTabs
{
    public const int MaximumPositions = 200;

    /// <summary>First tab already holding this file, or -1. Clicking a
    /// file jumps to its tab instead of opening a duplicate; empty
    /// (null) tabs never match.</summary>
    public static int FindTabIndex(IReadOnlyList<string?> tabs, string path)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            if (LocalPaths.Comparer.Equals(tabs[i], path))
            {
                return i;
            }
        }
        return -1;
    }

    public static string SerializeTabs(IReadOnlyList<string> paths, int activeIndex) =>
        JsonSerializer.Serialize(new { Paths = paths.ToArray(), ActiveIndex = activeIndex });

    /// <summary>Never throws: corrupt or unexpected JSON yields no tabs.
    /// Accepts the current object format and the old bare-array format.
    /// Duplicates are preserved; the active index is clamped into range.</summary>
    public static ViewerTabState DeserializeTabs(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ViewerTabState([], -1);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            JsonElement pathsElement;
            int activeIndex = 0;
            if (root.ValueKind == JsonValueKind.Array)
            {
                // Old pinned-tabs format: just the paths.
                pathsElement = root;
            }
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("Paths", out pathsElement) &&
                     pathsElement.ValueKind == JsonValueKind.Array)
            {
                if (root.TryGetProperty("ActiveIndex", out JsonElement activeElement) &&
                    activeElement.ValueKind == JsonValueKind.Number &&
                    activeElement.TryGetInt32(out int parsed))
                {
                    activeIndex = parsed;
                }
            }
            else
            {
                return new ViewerTabState([], -1);
            }

            var raw = new List<string>();
            foreach (JsonElement element in pathsElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String &&
                    element.GetString() is { Length: > 0 } path)
                {
                    raw.Add(path);
                }
            }
            int active = Math.Clamp(activeIndex, -1, raw.Count - 1);
            if (raw.Count > 0 && active < 0)
            {
                active = 0;
            }
            return new ViewerTabState(raw, active);
        }
        catch (JsonException)
        {
            return new ViewerTabState([], -1);
        }
    }

    public static string SerializePositions(IReadOnlyList<ViewerTextPosition> positions) =>
        JsonSerializer.Serialize(positions.Select(position => new
        {
            position.Path,
            position.Caret,
            position.Scroll,
        }).ToArray());

    /// <summary>Never throws: corrupt entries are skipped, first (newest) wins.</summary>
    public static IReadOnlyList<ViewerTextPosition> DeserializePositions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var positions = new List<ViewerTextPosition>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object ||
                    !element.TryGetProperty("Path", out JsonElement pathElement) ||
                    pathElement.ValueKind != JsonValueKind.String ||
                    pathElement.GetString() is not { Length: > 0 } path ||
                    positions.Any(existing => LocalPaths.Comparer.Equals(existing.Path, path)))
                {
                    continue;
                }

                int caret = element.TryGetProperty("Caret", out JsonElement caretElement) &&
                            caretElement.ValueKind == JsonValueKind.Number &&
                            caretElement.TryGetInt32(out int parsedCaret)
                    ? Math.Max(0, parsedCaret)
                    : 0;
                double scroll = element.TryGetProperty("Scroll", out JsonElement scrollElement) &&
                                scrollElement.ValueKind == JsonValueKind.Number &&
                                scrollElement.TryGetDouble(out double parsedScroll) &&
                                double.IsFinite(parsedScroll)
                    ? Math.Max(0, parsedScroll)
                    : 0;
                positions.Add(new ViewerTextPosition(path, caret, scroll));
                if (positions.Count >= MaximumPositions)
                {
                    break;
                }
            }
            return positions;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Moves a position to the front (most recent), capped.</summary>
    public static IReadOnlyList<ViewerTextPosition> UpsertPosition(
        IReadOnlyList<ViewerTextPosition> positions, ViewerTextPosition position)
    {
        var next = new List<ViewerTextPosition> { position };
        next.AddRange(positions
            .Where(existing => !LocalPaths.Comparer.Equals(existing.Path, position.Path))
            .Take(MaximumPositions - 1));
        return next;
    }
}
