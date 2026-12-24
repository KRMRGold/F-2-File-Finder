using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

/// <summary>
/// Workspaces: named column layouts (folders, sorts, active column) saved to
/// LocalApplicationData. Editor tabs, terminal sessions, and panels are not
/// part of a workspace and are untouched by switching.
/// </summary>
public sealed partial class BrowserPane
{
    private static readonly string WorkspacesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "workspaces.json");

    private void ShowWorkspaces(object sender, RoutedEventArgs args)
    {
        IReadOnlyList<Workspace> workspaces = LoadWorkspaces();
        var menu = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        var current = CurrentLayout();
        foreach (Workspace workspace in workspaces)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = workspace.Name,
                IsChecked = current is { } layout &&
                            Workspaces.Matches(workspace, layout.Columns, layout.ActiveIndex),
            };
            ToolTipService.SetToolTip(item, string.Join("\n", workspace.Columns.Select(column => column.Path)));
            item.Click += (_, _) => SwitchWorkspace(workspace);
            menu.Items.Add(item);
        }
        if (workspaces.Count == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "No workspaces yet", IsEnabled = false });
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var save = new MenuFlyoutItem { Text = "Save current as…", IsEnabled = current is not null };
        save.Click += async (_, _) => await SaveWorkspaceAsync();
        menu.Items.Add(save);
        if (workspaces.Count > 0)
        {
            var delete = new MenuFlyoutSubItem { Text = "Delete a workspace" };
            foreach (Workspace workspace in workspaces)
            {
                var item = new MenuFlyoutItem { Text = workspace.Name };
                item.Click += (_, _) =>
                {
                    SaveWorkspaces(Workspaces.Remove(LoadWorkspaces(), workspace.Name));
                    ShowNotice($"Deleted workspace {workspace.Name}.");
                };
                delete.Items.Add(item);
            }
            menu.Items.Add(delete);
        }
        menu.ShowAt(WorkspacesButton);
    }

    private (List<WorkspaceColumn> Columns, int ActiveIndex)? CurrentLayout()
    {
        if (navigation.Columns.Count == 0)
        {
            return null;
        }
        var columns = navigation.Columns
            .Select(column => new WorkspaceColumn(column.Path, column.Sort)).ToList();
        int activeIndex = navigation.Active is { } active
            ? Math.Max(0, navigation.Columns.ToList().IndexOf(active))
            : 0;
        return (columns, activeIndex);
    }

    private async Task SaveWorkspaceAsync()
    {
        if (CurrentLayout() is not { } layout)
        {
            return;
        }
        var input = new TextBox { PlaceholderText = "Workspace name" };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Save workspace",
            Content = input,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || stopped)
        {
            return;
        }
        string name = input.Text.Trim();
        if (name.Length == 0)
        {
            ShowNotice("Give the workspace a name first.");
            return;
        }
        SaveWorkspaces(Workspaces.Upsert(LoadWorkspaces(),
            new Workspace(name, layout.Columns, layout.ActiveIndex)));
        ShowNotice($"Saved workspace {name}.");
    }

    private void SwitchWorkspace(Workspace workspace)
    {
        if (IsTransferring)
        {
            return;
        }
        var (columns, activeIndex) = Workspaces.Resolve(workspace, path =>
        {
            try
            {
                string normalized = LocalPaths.Normalize(path);
                LocalPaths.RequireOrdinaryPath(normalized);
                return Directory.Exists(normalized);
            }
            catch (Exception error) when (IsFileError(error))
            {
                return false;
            }
        });
        if (columns.Count == 0)
        {
            ShowNotice($"None of {workspace.Name}'s folders exist anymore. Columns unchanged.",
                actionable: true);
            return;
        }

        foreach (FolderRequest request in navigationRequests.ToArray())
        {
            request.Work.Cancel();
        }
        navigationRequests.Clear();
        foreach (FolderColumn column in panes.Values)
        {
            column.CancelExpansions();
            ColumnStrip.Children.Remove(column.Panel);
        }
        panes.Clear();
        CloseSearch();
        navigation.Replace(
            columns.Select(column => (column.Path, column.Sort)).ToArray(), activeIndex);
        UpdateAddress();
        Render();
        if (navigation.Active is { } active && panes.TryGetValue(active, out var pane))
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!stopped && navigation.Active == active)
                {
                    pane.Panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
            });
        }
    }

    private IReadOnlyList<Workspace> LoadWorkspaces()
    {
        try
        {
            return File.Exists(WorkspacesPath)
                ? Workspaces.Deserialize(File.ReadAllText(WorkspacesPath))
                : [];
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice($"Could not read workspaces. {error.Message}");
            return [];
        }
    }

    private void SaveWorkspaces(IReadOnlyList<Workspace> workspaces)
    {
        string pending = $"{WorkspacesPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(WorkspacesPath)!);
            try
            {
                File.WriteAllText(pending, Workspaces.Serialize(workspaces));
                File.Move(pending, WorkspacesPath, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice($"Could not save workspaces. {error.Message}");
        }
    }
}
