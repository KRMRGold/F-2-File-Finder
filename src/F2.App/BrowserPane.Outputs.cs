using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class BrowserPane
{
    private void AddOutputCommands(MenuFlyout menu, BrowserEntry[] selection, bool enabled)
    {
        if (!enabled) return;
        string[] paths = selection.Select(entry => entry.Path).ToArray();
        menu.Items.Add(new MenuFlyoutSeparator());
        if (paths.Length == 1)
        {
            string path = paths[0];
            if (!selection[0].IsFolder && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                menu.Items.Add(FileCommand("Extract to folder", "\uE8B7", "",
                    async () => await CreateOutputAsync("Extract", () => FileOutputs.Extract(path))));
            menu.Items.Add(FileCommand("Create shortcut", "\uE71B", "",
                async () => await CreateOutputAsync("Create shortcut", () => FileOutputs.Shortcut(path))));
        }
        menu.Items.Add(FileCommand("Compress to ZIP", "\uE8F1", "",
            async () => await CreateOutputAsync("Compress", () => FileOutputs.Compress(paths))));
        if (selection is [{ IsFolder: true, IsLink: false } folder])
        {
            AddPinCommand(menu, folder.Path, LoadPins());
        }
    }

    private void AddProperties(MenuFlyout menu, string path)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(FileCommand("Properties", "\uE946", "", async () => await LaunchAsync(path, target =>
        {
            const uint filePath = 2;
            if (!SHObjectProperties(ShellOwner, filePath, target, null))
                throw new IOException("Windows couldn't show properties for this item.");
        })));
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SHObjectProperties(nint owner, uint type, string path, string? page);

    private async Task CreateOutputAsync(string action, Func<string> create)
    {
        if (stopped || IsTransferring || navigationRequests.Count > 0) return;
        IsTransferring = true;
        ShowNotice($"{action}…", progress: true);
        try
        {
            string path = await Task.Run(create);
            await RecordCreatedFilesAsync(action, [path]);
            InvalidateChangedListings([], Path.GetDirectoryName(path));
            navigation.UpdateSelection([path], navigation.Selected.ToArray());
            navigation.Focus(path);
            notice = $"Created “{Path.GetFileName(path)}”.";
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException or COMException
            or InvalidOperationException or System.Reflection.TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            notice = $"{action} failed. {error.Message}";
        }
        finally
        {
            IsTransferring = false;
            if (!stopped) Render();
        }
    }
}
