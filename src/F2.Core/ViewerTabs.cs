using System.Text.Json;

namespace F2.Core;

/// <summary>Where the caret and scroll sat in one text file in the viewer.</summary>
public sealed record ViewerTextPosition(string Path, int Caret, double Scroll);

/// <summary>
/// Pure viewer-tab logic: tolerant JSON round-trip for the pinned tab paths
/// (order kept, duplicates dropped) and for per-file text positions
/// (most-recent first, capped). File IO stays in the app layer.
/// </summary>
public static class ViewerTabs
{
    public const int MaximumPositions = 200;

    public static string SerializeTabs(IReadOnlyList<string> paths) =>
        JsonSerializer.Serialize(paths.ToArray());

    /// <summary>Never throws: corrupt or unexpected JSON yields no tabs.</summary>
    public static IReadOnlyList<string> DeserializeTabs(string? json)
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

            var paths = new List<string>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String &&
                    element.GetString() is { Length: > 0 } path &&
                    !paths.Any(existing => LocalPaths.Comparer.Equals(existing, path)))
                {
                    paths.Add(path);
                }
            }
            return paths;
        }
        catch (JsonException)
        {
            return [];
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
