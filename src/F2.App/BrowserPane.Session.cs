using System.Text.Json;
using F2.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string ColumnSessionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "columns.json");
    private bool restoreColumns;

    private async Task<bool> RestoreColumnsAsync()
    {
        SavedColumns? session = await Task.Run(ReadColumns);
        if (stopped || navigation.Active is not null || navigationRequests.Count > 0)
        {
            return true;
        }
        if (session is null || session.Columns.Length == 0)
        {
            return false;
        }

        ColumnNavigation? active = null;
        foreach (var saved in session.Columns)
        {
            var column = navigation.OpenColumn(saved.Path, activate: false, reuseAdjacent: false);
            column.Sort = saved.Sort;
            if (saved.Active)
            {
                active = column;
            }
        }
        if (active is not null)
        {
            navigation.Activate(active);
        }
        UpdateAddress();
        Render();
        if (active is not null)
        {
            var column = panes[active];
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!stopped && navigation.Active == active)
                {
                    column.Panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
            });
        }
        return true;
    }

    private static SavedColumns? ReadColumns()
    {
        try
        {
            using var file = new FileStream(ColumnSessionPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            SavedColumns? session = JsonSerializer.Deserialize<SavedColumns>(file);
            var valid = new List<SavedColumn>();
            foreach (var column in session?.Columns ?? [])
            {
                if (column is null || string.IsNullOrWhiteSpace(column.Path))
                {
                    continue;
                }
                try
                {
                    string path = LocalPaths.Normalize(column.Path);
                    LocalPaths.RequireOrdinaryPath(path);
                    if (Directory.Exists(path))
                    {
                        valid.Add(new(path, Enum.IsDefined(column.Sort) ? column.Sort : FolderSort.Newest, column.Active));
                    }
                }
                catch (Exception error) when (IsFileError(error))
                {
                    // A folder may have moved or become unavailable since the last launch.
                }
            }
            return new SavedColumns(valid.ToArray());
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            return null;
        }
    }

    private void SaveColumns()
    {
        if (!restoreColumns || navigation.Columns.Count == 0)
        {
            return;
        }

        var session = new SavedColumns(navigation.Columns.Select(column =>
            new SavedColumn(column.Path, column.Sort, navigation.Active == column)).ToArray());
        string pending = $"{ColumnSessionPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ColumnSessionPath)!);
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(session));
                File.Move(pending, ColumnSessionPath, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            // A session write failure should not prevent the window from closing.
        }
    }

    private sealed record SavedColumns(SavedColumn[] Columns);
    private sealed record SavedColumn(string Path, FolderSort Sort, bool Active);
}
