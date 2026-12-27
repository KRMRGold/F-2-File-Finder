using System.Text.Json;

namespace F2.Core;

/// <summary>Where the caret and scroll sat in one text file in the viewer.</summary>
public sealed record ViewerTextPosition(string Path, int Caret, double Scroll);

/// <summary>Open viewer tabs in order, plus which one is active
/// (-1 when there are no tabs).</summary>
public sealed record ViewerTabState(IReadOnlyList<string> Paths, int ActiveIndex);

/// <summary>
/// Pure viewer-tab logic: tolerant JSON round-trip for the open tab paths
/// and active index (order kept, duplicates dropped on read), and for
/// per-file text positions (most-recent first, capped). The pre-0.41
/// format was a bare array of pinned paths; it still reads, as tabs with
/// the first one active. File IO stays in the app layer.
/// </summary>
public static class ViewerTabs
{
    public const int MaximumPositions = 200;

    public static string SerializeTabs(IReadOnlyList<string> paths, int activeIndex) =>
        JsonSerializer.Serialize(new { Paths = paths.ToArray(), ActiveIndex = activeIndex });

    /// <summary>Never throws: corrupt or unexpected JSON yields no tabs.
    /// Accepts the current object format and the old bare-array format.
    /// Duplicates are dropped (first wins) and the active index follows
    /// its path through the dedupe.</summary>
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
            string? activePath = activeIndex >= 0 && activeIndex < raw.Count
                ? raw[activeIndex] : null;
            var paths = new List<string>();
            foreach (string path in raw)
            {
                if (!paths.Any(existing => LocalPaths.Comparer.Equals(existing, path)))
                {
                    paths.Add(path);
                }
            }
            int active = activePath is null
                ? Math.Clamp(activeIndex, -1, paths.Count - 1)
                : paths.FindIndex(path => LocalPaths.Comparer.Equals(path, activePath));
            if (paths.Count > 0 && active < 0)
            {
                active = 0;
            }
            return new ViewerTabState(paths, active);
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
