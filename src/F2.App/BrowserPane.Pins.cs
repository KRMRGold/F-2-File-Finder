using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string PinsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "pinned-folders.json");

    private void ShowPinnedFolders(object sender, RoutedEventArgs args)
    {
        string[] pins = LoadPins();
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (navigation.Active is { } column)
        {
            AddPinCommand(menu, column.Path, pins);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        foreach (string path in pins)
        {
            menu.Items.Add(PinItem(path, pins, async () =>
                await OpenPathAsync(path, navigation.Active, FolderOpenMode.NewColumn)));
        }
        if (pins.Length > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var unpin = new MenuFlyoutSubItem { Text = "Unpin a folder" };
            foreach (string path in pins)
            {
                unpin.Items.Add(PinItem(path, pins, () => SetPin(path, pin: false)));
            }
            menu.Items.Add(unpin);
        }
        else
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "No pinned folders", IsEnabled = false });
        }
        menu.ShowAt(PinnedFoldersButton);
    }

    private static MenuFlyoutItem PinItem(string path, string[] pins, Action execute)
    {
        string name = FolderName(path);
        string label = pins.Count(pin => LocalPaths.Comparer.Equals(FolderName(pin), name)) > 1 ? path : name;
        var item = FileCommand(label, "\uE8B7", "", execute);
        ToolTipService.SetToolTip(item, path);
        return item;
    }

    private void AddPinCommand(MenuFlyout menu, string path, string[] pins)
    {
        bool pinned = pins.Contains(path, LocalPaths.Comparer);
        menu.Items.Add(FileCommand(pinned ? "Unpin this folder" : "Pin this folder",
            pinned ? "\uE77A" : "\uE718", "", () => SetPin(path, !pinned)));
    }

    private string[] LoadPins()
    {
        try
        {
            return ReadPins();
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            ShowNotice($"Could not read pinned folders. {error.Message}");
            return [];
        }
    }

    private static string[] ReadPins()
    {
        try
        {
            using var file = new FileStream(PinsPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return (JsonSerializer.Deserialize<string[]>(file) ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Distinct(LocalPaths.Comparer).ToArray();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private void SetPin(string path, bool pin)
    {
        try
        {
            using var gate = new Mutex(false, @"Local\F-2.PinnedFolders");
            bool entered;
            try { entered = gate.WaitOne(TimeSpan.FromSeconds(1)); }
            catch (AbandonedMutexException) { entered = true; }
            if (!entered)
            {
                throw new IOException("Pinned folders are being updated. Try again.");
            }

            try
            {
                string[] previous = ReadPins();
                string[] next = pin ? previous.Append(path).Distinct(LocalPaths.Comparer).ToArray()
                    : previous.Where(item => !LocalPaths.Comparer.Equals(item, path)).ToArray();
                if (!previous.SequenceEqual(next))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(PinsPath)!);
                    string pending = $"{PinsPath}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(pending, JsonSerializer.Serialize(next));
                        File.Move(pending, PinsPath, overwrite: true);
                    }
                    finally
                    {
                        File.Delete(pending);
                    }
                }
            }
            finally
            {
                gate.ReleaseMutex();
            }
            ShowNotice($"{(pin ? "Pinned" : "Unpinned")} {FolderName(path)}.");
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            ShowNotice($"Could not update pinned folders. {error.Message}");
        }
    }
}
