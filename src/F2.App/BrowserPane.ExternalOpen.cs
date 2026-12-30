using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class BrowserPane
{
    private void AddOpenCommands(MenuFlyout menu, BrowserEntry entry)
    {
        if (entry.IsLink)
        {
            return;
        }
        if (entry.IsFolder)
        {
            // Pin is not an open action; the file menu puts it with
            // the outputs below the clipboard block.
            AddFolderOpenCommands(menu, entry.Path, includePin: false);
            return;
        }

        if (IsTextPreview(entry.Path))
        {
            // The editor pane (Markdown live preview) is no longer the
            // double-click path; this is its explicit entry point.
            menu.Items.Add(FileCommand("Open in editor", "\uE70F", "",
                () => OpenDocument?.Invoke(entry.Path)));
        }
        menu.Items.Add(FileCommand("Open with…", "\uE8E5", "",
            async () => await LaunchAsync(entry.Path, ShowAppPicker)));
        menu.Items.Add(FileCommand("Open in default app", "\uE8A7", "",
            async () => await LaunchAsync(entry.Path, OpenInShell)));
        menu.Items.Add(FileCommand("Open containing folder in F-2 terminal", "\uE756", "",
            () => OpenInF2Terminal(Path.GetDirectoryName(entry.Path)!)));
        menu.Items.Add(FileCommand("Open containing folder in Terminal", "\uE756", "",
            async () => await LaunchAsync(Path.GetDirectoryName(entry.Path)!, OpenTerminal)));
        AddGitBashCommand(menu, Path.GetDirectoryName(entry.Path)!, "Open containing folder in Git Bash");
    }

    private void AddFolderOpenCommands(MenuFlyout menu, string folder, bool includePin = true)
    {
        if (includePin) AddPinCommand(menu, folder, LoadPins());
        menu.Items.Add(FileCommand("Open in File Explorer", "\uE8DA", "",
            async () => await LaunchAsync(folder, OpenInShell)));
        menu.Items.Add(FileCommand("Open in F-2 terminal", "\uE756", "",
            () => OpenInF2Terminal(folder)));
        menu.Items.Add(FileCommand("Open in Terminal", "\uE756", "",
            async () => await LaunchAsync(folder, OpenTerminal)));
        AddGitBashCommand(menu, folder, "Open in Git Bash");
        AddGitFolderCommands(menu, folder);
    }

    private void AddGitBashCommand(MenuFlyout menu, string folder, string label)
    {
        string? bash = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "git-bash.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "git-bash.exe"),
        }.FirstOrDefault(File.Exists);
        menu.Items.Add(FileCommand(label, "\uE756", "", async () => await LaunchAsync(folder, directory =>
        {
            var start = new ProcessStartInfo(bash!) { WorkingDirectory = directory, UseShellExecute = false };
            start.ArgumentList.Add($"--cd={directory}");
            using var process = Process.Start(start);
        }), bash is not null));
    }

    internal Task OpenDefaultAsync(string path) => LaunchAsync(path, OpenInShell);

    private async Task LaunchAsync(string path, Action<string> launch)
    {
        try
        {
            string localPath = await Task.Run(() =>
            {
                string fullPath = LocalPaths.Normalize(path);
                LocalPaths.RequireOrdinaryPath(fullPath);
                return fullPath;
            });

            if (!stopped)
            {
                launch(localPath);
            }
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            // Windows reports that the user canceled the launch.
        }
        catch (Exception error) when (IsFileError(error) || error is Win32Exception or COMException or InvalidOperationException)
        {
            ShowNotice($"Could not open “{FolderName(path)}”. {error.Message}");
        }
    }

    private void ShowAppPicker(string file)
    {
        const uint openSelectedFile = 0x4;
        const int canceled = unchecked((int)0x800704C7);
        const int aborted = unchecked((int)0x80004004);

        var options = new OpenAsInfo { File = file, Flags = openSelectedFile };
        int result = SHOpenWithDialog(ShellOwner, in options);
        if (result != canceled && result != aborted)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    private void OpenInShell(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1155 && File.Exists(path))
        {
            ShowAppPicker(path);
        }
    }

    private static void OpenTerminal(string folder)
    {
        string terminal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");
        var start = new ProcessStartInfo(terminal) { WorkingDirectory = folder, UseShellExecute = false };

        // Use the process working directory so folder names never become Terminal command arguments.
        start.ArgumentList.Add("-d");
        start.ArgumentList.Add(".");
        try
        {
            using var process = Process.Start(start);
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3 or 1920)
        {
            string powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            using var process = Process.Start(new ProcessStartInfo(powerShell)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
            });
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        public string File;
        public string? ClassName;
        public uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHOpenWithDialog(nint owner, in OpenAsInfo options);
}
