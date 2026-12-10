using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string GitTrustFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "git-repositories");

    private static string GitTrustPath(string root) => Path.Combine(GitTrustFolder,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant()))) + ".json");

    private static bool IsGitEnabled(string root)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<RememberedGitRepository>(File.ReadAllText(GitTrustPath(root)));
            return saved is not null && LocalPaths.Comparer.Equals(saved.Root, root) &&
                saved.Marker == LocalFileIdentity.Read(Path.Combine(root, ".git"));
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            return false;
        }
    }

    private static void RememberGitRepository(string root)
    {
        var saved = new RememberedGitRepository(root, LocalFileIdentity.Read(Path.Combine(root, ".git")));
        Directory.CreateDirectory(GitTrustFolder);
        string path = GitTrustPath(root);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static string[] RememberedRepositories()
    {
        try
        {
            var roots = new List<string>();
            foreach (var file in Directory.EnumerateFiles(GitTrustFolder, "*.json"))
            {
                try
                {
                    var saved = JsonSerializer.Deserialize<RememberedGitRepository>(File.ReadAllText(file));
                    if (saved is not null && Path.IsPathFullyQualified(saved.Root))
                    {
                        roots.Add(saved.Root);
                    }
                }
                catch (Exception error) when (IsFileError(error) || error is JsonException) { }
            }
            return roots.ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            return [];
        }
    }

    private async void ChooseGitRepository(object sender, RoutedEventArgs args)
    {
        string[] pins = LoadPins();
        var roots = await Task.Run(() =>
        {
            var candidates = RememberedRepositories().ToList();
            foreach (string pin in pins)
            {
                try
                {
                    if (GitRepository.FindWorkingTreeRoot(LocalPaths.Normalize(pin)) is { } root)
                    {
                        candidates.Add(root);
                    }
                }
                catch (Exception error) when (IsFileError(error)) { }
            }
            return candidates;
        });
        if (stopped || gitWriting || IsTransferring || GitPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        var menu = new MenuFlyout();
        menu.Items.Add(FileCommand("Follow active column", "\uE8B7", "", () => SelectGitRepository(null)));
        menu.Items.Add(FileCommand("Browse for a repository…", "\uE838", "", async () =>
        {
            try
            {
                var folder = await new FolderPicker(OwnerId).PickSingleFolderAsync();
                if (folder is null || stopped) return;
                string? root = await Task.Run(() => GitRepository.FindWorkingTreeRoot(LocalPaths.Normalize(folder.Path)));
                if (root is null)
                {
                    GitFeedback.Text = "This folder is outside a Git repository.";
                    return;
                }
                SelectGitRepository(root);
            }
            catch (Exception error) when (IsFileError(error))
            {
                GitFeedback.Text = error.Message;
            }
        }));
        foreach (string root in roots.Distinct(LocalPaths.Comparer).OrderBy(FolderName))
        {
            var item = FileCommand(FolderName(root), "\uE8B7", "", () => SelectGitRepository(root));
            ToolTipService.SetToolTip(item, root);
            menu.Items.Add(item);
        }
        if (gitRepository?.Root is { } current)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(FileCommand("Forget this repository", "\uE711", "", () =>
            {
                try
                {
                    File.Delete(GitTrustPath(current));
                    UpdateGitFolder(GitLocation, force: true);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    GitFeedback.Text = error.Message;
                }
            }));
        }
        menu.ShowAt(GitRepositoryMenu);
    }

    private void SelectGitRepository(string? root, bool refresh = true)
    {
        if (gitWriting || IsTransferring) return;
        gitOverviewMode = false;
        GitOverview.Visibility = Visibility.Collapsed;
        GitDetails.Visibility = Visibility.Visible;
        selectedGitRoot = root;
        UpdateGitFolder(GitLocation, force: refresh);
    }

    private sealed record RememberedGitRepository(string Root, LocalFileIdentity Marker);
}
