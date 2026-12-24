using System.Text.Json;

namespace F2.Core;

/// <summary>One saved column: its folder and sort order.</summary>
public sealed record WorkspaceColumn(string Path, FolderSort Sort);

/// <summary>
/// A named column layout. Workspaces cover columns only; editor tabs,
/// terminal sessions, and panels are not part of a workspace.
/// </summary>
public sealed record Workspace(string Name, IReadOnlyList<WorkspaceColumn> Columns, int ActiveIndex);

/// <summary>
/// Pure workspace logic: tolerant JSON round-trip, upsert/delete by name, and
/// resolving a saved layout against folders that still exist.
/// </summary>
public static class Workspaces
{
    public static string Serialize(IReadOnlyList<Workspace> workspaces) =>
        JsonSerializer.Serialize(workspaces.Select(workspace => new
        {
            workspace.Name,
            Columns = workspace.Columns.Select(column => new
            {
                column.Path,
                Sort = column.Sort.ToString(),
            }).ToArray(),
            workspace.ActiveIndex,
        }).ToArray());

    /// <summary>Never throws: corrupt or unexpected JSON yields no workspaces.</summary>
    public static IReadOnlyList<Workspace> Deserialize(string? json)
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

            var workspaces = new List<Workspace>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object ||
                    !element.TryGetProperty("Name", out JsonElement nameElement) ||
                    nameElement.ValueKind != JsonValueKind.String ||
                    nameElement.GetString() is not { Length: > 0 } name ||
                    !element.TryGetProperty("Columns", out JsonElement columnsElement) ||
                    columnsElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var columns = new List<WorkspaceColumn>();
                foreach (JsonElement columnElement in columnsElement.EnumerateArray())
                {
                    if (columnElement.ValueKind == JsonValueKind.Object &&
                        columnElement.TryGetProperty("Path", out JsonElement pathElement) &&
                        pathElement.ValueKind == JsonValueKind.String &&
                        pathElement.GetString() is { Length: > 0 } path)
                    {
                        columns.Add(new WorkspaceColumn(path, ReadSort(columnElement)));
                    }
                }
                if (columns.Count == 0)
                {
                    continue;
                }

                int activeIndex = element.TryGetProperty("ActiveIndex", out JsonElement activeElement) &&
                                  activeElement.ValueKind == JsonValueKind.Number &&
                                  activeElement.TryGetInt32(out int parsed)
                    ? parsed
                    : 0;
                // Saving under an existing name updates it, so a file with
                // duplicate names keeps the last one.
                workspaces.RemoveAll(existing =>
                    string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));
                workspaces.Add(new Workspace(name, columns, activeIndex));
            }
            return workspaces;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static FolderSort ReadSort(JsonElement column)
    {
        if (!column.TryGetProperty("Sort", out JsonElement sort))
        {
            return FolderSort.Newest;
        }
        if (sort.ValueKind == JsonValueKind.String &&
            Enum.TryParse(sort.GetString(), ignoreCase: true, out FolderSort named) &&
            Enum.IsDefined(named))
        {
            return named;
        }
        if (sort.ValueKind == JsonValueKind.Number && sort.TryGetInt32(out int number) &&
            Enum.IsDefined((FolderSort)number))
        {
            return (FolderSort)number;
        }
        return FolderSort.Newest;
    }

    /// <summary>Adds a workspace, replacing any existing one with the same name.</summary>
    public static IReadOnlyList<Workspace> Upsert(IReadOnlyList<Workspace> workspaces, Workspace workspace)
    {
        var next = workspaces
            .Where(existing => !string.Equals(existing.Name, workspace.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        next.Add(workspace);
        return next;
    }

    public static IReadOnlyList<Workspace> Remove(IReadOnlyList<Workspace> workspaces, string name) =>
        workspaces
            .Where(existing => !string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    /// <summary>
    /// Drops columns whose folder no longer exists and clamps the active
    /// index onto the surviving columns, preferring the saved active column
    /// or the nearest survivor before it. Empty when nothing survives.
    /// </summary>
    public static (IReadOnlyList<WorkspaceColumn> Columns, int ActiveIndex) Resolve(
        Workspace workspace, Func<string, bool> folderExists)
    {
        var columns = new List<WorkspaceColumn>();
        int activeIndex = 0;
        for (int i = 0; i < workspace.Columns.Count; i++)
        {
            if (!folderExists(workspace.Columns[i].Path))
            {
                continue;
            }
            if (i <= workspace.ActiveIndex)
            {
                activeIndex = columns.Count;
            }
            columns.Add(workspace.Columns[i]);
        }
        return (columns, columns.Count == 0 ? 0 : Math.Clamp(activeIndex, 0, columns.Count - 1));
    }

    /// <summary>True when a live layout still matches the saved workspace exactly.</summary>
    public static bool Matches(Workspace workspace, IReadOnlyList<WorkspaceColumn> columns, int activeIndex) =>
        workspace.ActiveIndex == activeIndex &&
        workspace.Columns.Count == columns.Count &&
        workspace.Columns.Zip(columns).All(pair =>
            LocalPaths.Comparer.Equals(pair.First.Path, pair.Second.Path) &&
            pair.First.Sort == pair.Second.Sort);
}
