using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static string HiddenGitRepositoriesPath =>
        Path.Combine(Path.GetDirectoryName(GitTrustFolder)!, "hidden-git-repositories.json");

    private HashSet<string> hiddenOverviewRoots = new(LocalPaths.Comparer);
    private bool hiddenOverviewChanging;

    private void LoadHiddenGitRepositories()
    {
        try
        {
            hiddenOverviewRoots = ReadHiddenGitRepositories();
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            overviewNote = $"Could not read hidden repositories. {error.Message}";
        }
    }

    private static HashSet<string> ReadHiddenGitRepositories()
    {
        try
        {
            using var file = new FileStream(HiddenGitRepositoriesPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return (JsonSerializer.Deserialize<string[]>(file) ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .ToHashSet(LocalPaths.Comparer);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(LocalPaths.Comparer);
        }
    }

    private static HashSet<string> SaveGitRepositoryVisibility(string root, bool hidden)
    {
        using var gate = new Mutex(false, @"Local\F-2.HiddenRepositories");
        bool entered;
        try { entered = gate.WaitOne(TimeSpan.FromSeconds(1)); }
        catch (AbandonedMutexException) { entered = true; }
        if (!entered)
        {
            throw new IOException("Hidden repositories are being updated. Try again.");
        }

        try
        {
            var roots = ReadHiddenGitRepositories();
            bool changed = hidden ? roots.Add(root) : roots.Remove(root);
            if (!changed) return roots;

            string path = HiddenGitRepositoriesPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string pending = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(roots.Order(LocalPaths.Comparer)));
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
            return roots;
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private async void HideGitRepository(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: GitRepositoryRow row })
        {
            await SetGitRepositoryHiddenAsync(row.Root, hidden: true);
        }
    }

    private void ShowHiddenGitRepositories(object sender, RoutedEventArgs args)
    {
        if (!CanUseOverview || confirmingOverviewSync) return;
        // Constrain the presenter before WinUI chooses which side has room.
        var presenter = new Style(typeof(MenuFlyoutPresenter));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty,
            Math.Clamp(GitOverviewList.ActualHeight - 8, 64, 360)));
        var menu = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            MenuFlyoutPresenterStyle = presenter,
        };
        var names = hiddenOverviewRoots.ToLookup(FolderName, LocalPaths.Comparer);
        foreach (string root in hiddenOverviewRoots.OrderBy(FolderName, LocalPaths.Comparer)
                     .ThenBy(path => path, LocalPaths.Comparer))
        {
            string name = FolderName(root);
            string label = names[name].Skip(1).Any() ? root : name;
            var item = new MenuFlyoutItem { Text = $"Show {label}" };
            ToolTipService.SetToolTip(item, root);
            item.Click += async (_, _) => await SetGitRepositoryHiddenAsync(root, hidden: false);
            menu.Items.Add(item);
        }
        menu.ShowAt(GitHiddenButton);
    }

    private async Task SetGitRepositoryHiddenAsync(string root, bool hidden)
    {
        if (!CanUseOverview || confirmingOverviewSync) return;
        hiddenOverviewChanging = true;
        UpdateGitOverviewButtons();
        try
        {
            hiddenOverviewRoots = await Task.Run(() => SaveGitRepositoryVisibility(root, hidden));
            overviewNote = hidden ? $"{FolderName(root)} hidden." : $"{FolderName(root)} shown.";
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            overviewNote = $"Could not update hidden repositories. {error.Message}";
        }
        finally
        {
            hiddenOverviewChanging = false;
            if (!stopped && gitOverviewMode && GitPanel.Visibility == Visibility.Visible)
            {
                RenderGitOverview();
            }
        }
    }
}
