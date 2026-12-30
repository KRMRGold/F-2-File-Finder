using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using VirtualKey = Windows.System.VirtualKey;

namespace F2.App;

/// <summary>
/// Piped terminal panel: real Git Bash / PowerShell processes with redirected
/// stdin/stdout, built dev-server-first. Hiding the panel keeps sessions (and
/// a running <c>npm run dev</c>) alive; Stop kills the command's process tree
/// so the port frees, and Restart re-runs the last command. A prompt sentinel
/// printed by the shell after each command tells us when it is idle again.
/// </summary>
public sealed partial class BrowserPane
{
    private static readonly string TerminalShellSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "terminal-shell.txt");
    private static readonly string TerminalTabsSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "terminal-tabs.json");

    private readonly List<TerminalSession> terminalSessions = [];
    private TerminalSession? activeTerminal;
    private int terminalCounter;
    private int terminalTickCount;
    private TerminalShellKind preferredTerminalShell = TerminalShellKind.GitBash;
    private DispatcherQueueTimer? terminalTimer;
    // Pop-out: the same TerminalPanel element is reparented into its own
    // Window, so sessions, log, and input keep working untouched.
    private Window? terminalWindow;
    private int terminalPanelChildIndex;
    private double dockedTerminalHeight = 248;
    private bool terminalDockHiddenOnClose;
    private bool terminalWindowForShutdown;

    private bool TerminalPoppedOut => terminalWindow is not null;

    internal bool HasRunningTerminalSessions =>
        terminalSessions.Any(session => session.Running || session.HasChildren);

    internal string RunningTerminalSummary => string.Join(", ", terminalSessions
        .Where(session => session.Running || session.HasChildren)
        .Select(session => session.LastCommand ?? TerminalShells.Label(session.Kind)));

    private static bool IsWithin(object source, DependencyObject ancestor)
    {
        for (var current = source as DependencyObject; current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    internal void InitTerminal()
    {
        try
        {
            preferredTerminalShell = File.Exists(TerminalShellSetting) &&
                File.ReadAllText(TerminalShellSetting).Trim() == "powershell"
                ? TerminalShellKind.PowerShell
                : TerminalShellKind.GitBash;
        }
        catch (Exception error) when (IsFileError(error))
        {
            preferredTerminalShell = TerminalShellKind.GitBash;
        }
        if (preferredTerminalShell == TerminalShellKind.GitBash &&
            ShellExecutable(TerminalShellKind.GitBash) is null &&
            ShellExecutable(TerminalShellKind.PowerShell) is not null)
        {
            preferredTerminalShell = TerminalShellKind.PowerShell;
        }

        LoadTerminalTabs();

        terminalTimer = DispatcherQueue.CreateTimer();
        terminalTimer.Interval = TimeSpan.FromMilliseconds(120);
        terminalTimer.Tick += (_, _) => TerminalTick();
    }

    private static string? ShellExecutable(TerminalShellKind kind) => TerminalShells.Candidates(kind,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.SystemDirectory)
        .FirstOrDefault(File.Exists);

    private void ToggleTerminal(object sender, RoutedEventArgs args)
    {
        if (TerminalPoppedOut)
        {
            // The panel lives in its own window; the toggle just brings it
            // forward and stays checked while it is out.
            TerminalToggle.IsChecked = true;
            terminalWindow!.Activate();
            TerminalInput.Focus(FocusState.Programmatic);
            return;
        }
        SetTerminalPanelVisible(TerminalToggle.IsChecked == true);
    }

    private void CloseTerminalPanel(object sender, RoutedEventArgs args)
    {
        if (TerminalPoppedOut)
        {
            // x while popped out docks the panel back, hidden.
            terminalDockHiddenOnClose = true;
            terminalWindow!.Close();
            return;
        }
        TerminalToggle.IsChecked = false;
        SetTerminalPanelVisible(false);
        TerminalToggle.Focus(FocusState.Programmatic);
    }

    private void ToggleTerminalPopOut(object sender, RoutedEventArgs args)
    {
        if (TerminalPoppedOut)
        {
            terminalWindow!.Close(); // Closed handler docks it back, visible.
        }
        else
        {
            PopOutTerminal();
        }
    }

    private void PopOutTerminal()
    {
        if (TerminalPoppedOut || stopped)
        {
            return;
        }
        if (terminalSessions.Count == 0)
        {
            CreateTerminalSession();
        }
        else
        {
            EnsureActiveTerminalStarted();
        }
        dockedTerminalHeight = TerminalPanel.Height;
        terminalPanelChildIndex = BrowserLayout.Children.IndexOf(TerminalPanel);
        BrowserLayout.Children.Remove(TerminalPanel);
        TerminalPanel.Margin = new Thickness(0);
        TerminalPanel.Height = double.NaN;
        TerminalPanel.Visibility = Visibility.Visible;
        TerminalResizeThumb.Visibility = Visibility.Collapsed;
        var host = new Grid { Padding = new Thickness(8) };
        host.Children.Add(TerminalPanel);
        var window = new Window { Title = "Terminal \u2014 F-2", Content = host };
        // Remembered pop-out size, independent of the docked height.
        ApplyAndTrackPopOutSize(window, TerminalPopOutSetting,
            defaultWidth: 900, defaultHeight: 420, minWidth: 420, minHeight: 260);
        try
        {
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "F-2.ico"));
        }
        catch (Exception error) when (IsFileError(error))
        {
            // The default icon is fine.
        }
        terminalWindow = window;
        window.Closed += (_, _) => DockTerminal(window);
        TerminalToggle.IsChecked = true;
        UpdateTerminalControls();
        window.Activate();
        TerminalInput.Focus(FocusState.Programmatic);
    }

    private void DockTerminal(Window window)
    {
        if (terminalWindow != window)
        {
            return;
        }
        terminalWindow = null;
        if (window.Content is Grid host)
        {
            host.Children.Remove(TerminalPanel);
            window.Content = null;
        }
        if (terminalWindowForShutdown || stopped)
        {
            return;
        }
        bool hidden = terminalDockHiddenOnClose;
        terminalDockHiddenOnClose = false;
        TerminalPanel.Margin = new Thickness(0, 4, 0, 0);
        TerminalPanel.Height = dockedTerminalHeight;
        Grid.SetRow(TerminalPanel, 4);
        // Back at the original child index so the resize thumb stays
        // above the panel edge instead of being covered by it.
        BrowserLayout.Children.Insert(
            Math.Clamp(terminalPanelChildIndex, 0, BrowserLayout.Children.Count),
            TerminalPanel);
        TerminalToggle.IsChecked = !hidden;
        SetTerminalPanelVisible(!hidden);
        if (hidden)
        {
            TerminalToggle.Focus(FocusState.Programmatic);
        }
        UpdateTerminalControls();
    }

    /// <summary>Main window is closing for real: take the pop-out with it.</summary>
    internal void CloseTerminalWindowForShutdown()
    {
        if (terminalWindow is { } window)
        {
            terminalWindowForShutdown = true;
            window.Close();
        }
    }

    private void ShowTerminalNotice(string message)
    {
        // Notices render in the main window's status row, which is not
        // visible from the pop-out; use the panel's own status line there.
        if (TerminalPoppedOut)
        {
            TerminalStatus.Text = message;
            ToolTipService.SetToolTip(TerminalStatus, message);
        }
        else
        {
            ShowNotice(message);
        }
    }

    private void SetTerminalPanelVisible(bool visible)
    {
        TerminalPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        TerminalResizeThumb.Visibility = visible && !TerminalPoppedOut
            ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        if (terminalSessions.Count == 0)
        {
            CreateTerminalSession();
        }
        else
        {
            EnsureActiveTerminalStarted();
            FlushTerminalLog(force: true);
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!stopped && TerminalPanel.Visibility == Visibility.Visible)
            {
                TerminalInput.Focus(FocusState.Programmatic);
            }
        });
    }

    private void ResizeTerminalPanel(object sender, DragDeltaEventArgs args) =>
        TerminalPanel.Height = ResizePanelHeight(TerminalPanel, args.VerticalChange, 150);

    private string ActiveFolderOrProfile()
    {
        string? active = navigation.Active?.Path;
        if (active is not null && Directory.Exists(active)) return active;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(profile) ? profile : Path.GetPathRoot(Environment.SystemDirectory) ?? profile;
    }

    private void NewTerminalSession(object sender, RoutedEventArgs args)
    {
        CreateTerminalSession();
        TerminalInput.Focus(FocusState.Programmatic);
    }

    private void NewTerminalGitBashTab(object sender, RoutedEventArgs args) =>
        NewTerminalSessionIn(TerminalShellKind.GitBash);

    private void NewTerminalPowerShellTab(object sender, RoutedEventArgs args) =>
        NewTerminalSessionIn(TerminalShellKind.PowerShell);

    private void NewTerminalSessionIn(TerminalShellKind kind)
    {
        // Choosing a shell for a new tab also makes it the preferred shell,
        // so the next plain + uses it too. Works while another session is
        // busy running a server; the running session is untouched.
        RememberPreferredShell(kind);
        CreateTerminalSession(kind);
        TerminalInput.Focus(FocusState.Programmatic);
    }

    /// <summary>Right-click "Open in F-2 terminal": always a new tab
    /// in that folder, panel shown (pop-out brought forward). A tab
    /// running a command is never reused or disturbed.</summary>
    private void OpenInF2Terminal(string folder)
    {
        if (stopped)
        {
            return;
        }
        if (!Directory.Exists(folder))
        {
            ShowNotice($"That folder is no longer there: {folder}");
            return;
        }
        CreateTerminalSession(folder: folder);
        if (TerminalPoppedOut)
        {
            TerminalToggle.IsChecked = true;
            terminalWindow!.Activate();
            TerminalInput.Focus(FocusState.Programmatic);
        }
        else
        {
            TerminalToggle.IsChecked = true;
            SetTerminalPanelVisible(true);
        }
    }

    private void CreateTerminalSession(TerminalShellKind? kind = null, string? folder = null)
    {
        if (activeTerminal is { } previous)
        {
            previous.InputDraft = TerminalInput.Text;
        }
        var session = new TerminalSession(++terminalCounter, kind ?? preferredTerminalShell,
            folder is not null && Directory.Exists(folder) ? folder : ActiveFolderOrProfile());
        terminalSessions.Add(session);
        activeTerminal = session;
        RebuildTerminalTabs();
        StartShell(session, session.Folder);
        ShowActiveTerminalSession();
        SaveTerminalTabs();
    }

    private void ActivateTerminalSession(TerminalSession session)
    {
        if (activeTerminal is { } previous && previous != session)
        {
            previous.InputDraft = TerminalInput.Text;
        }
        activeTerminal = session;
        EnsureActiveTerminalStarted();
        ShowActiveTerminalSession();
        SaveTerminalTabs();
        TerminalInput.Focus(FocusState.Programmatic);
    }

    /// <summary>Restored tabs exist without a shell until first shown, so
    /// launching F-2 never spawns shells (or re-runs commands) unasked.</summary>
    private void EnsureActiveTerminalStarted()
    {
        if (activeTerminal is { Started: false } session)
        {
            StartShell(session, session.Folder);
        }
    }

    private void ShowActiveTerminalSession()
    {
        if (activeTerminal is { } session)
        {
            TerminalInput.Text = session.InputDraft;
            TerminalInput.SelectionStart = TerminalInput.Text.Length;
            FlushTerminalLog(force: true);
        }
        else
        {
            TerminalLogText.Text = "";
            TerminalInput.Text = "";
            TerminalStatus.Text = "No session — press + for a new one.";
        }
        UpdateTerminalControls();
    }

    private void RebuildTerminalTabs()
    {
        TerminalTabs.Children.Clear();
        foreach (TerminalSession session in terminalSessions)
        {
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var dot = new Ellipse
            {
                Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
                Fill = (Brush)Resources["DropTargetBrush"],
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            content.Children.Add(label);
            content.Children.Add(dot);
            var tab = new ToggleButton
            {
                Content = content, Height = 27, MinHeight = 0, Padding = new Thickness(7, 0, 7, 0),
                FontSize = 12, Tag = session,
            };
            AutomationProperties.SetName(tab, $"Terminal session {session.Number}");
            tab.ContextFlyout = TerminalTabMenu(session);
            tab.Click += (_, _) => ActivateTerminalSession(session);
            tab.AddHandler(PointerPressedEvent, new PointerEventHandler(async (_, args) =>
            {
                if (args.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed)
                {
                    args.Handled = true;
                    await CloseTerminalSessionAsync(session);
                }
            }), handledEventsToo: true);
            var close = new Button
            {
                Style = (Style)Resources["ToolbarIcon"], Tag = session,
                Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
            };
            AutomationProperties.SetName(close, $"Close terminal session {session.Number}");
            ToolTipService.SetToolTip(close, "Close session");
            close.Click += async (_, _) => await CloseTerminalSessionAsync(session);
            session.Tab = tab;
            session.TabLabel = label;
            session.TabDot = dot;
            TerminalTabs.Children.Add(tab);
            TerminalTabs.Children.Add(close);
        }
        UpdateTerminalControls();
    }

    private MenuFlyout TerminalTabMenu(TerminalSession session)
    {
        var menu = new MenuFlyout();
        var close = new MenuFlyoutItem { Text = "Close" };
        close.Click += async (_, _) => await CloseTerminalSessionAsync(session);
        menu.Items.Add(close);
        var closeOthers = new MenuFlyoutItem
        {
            Text = "Close others", IsEnabled = terminalSessions.Count > 1,
        };
        closeOthers.Click += async (_, _) =>
        {
            foreach (TerminalSession other in terminalSessions
                         .Where(item => item != session).ToArray())
            {
                await CloseTerminalSessionAsync(other);
            }
            if (terminalSessions.Contains(session))
            {
                ActivateTerminalSession(session);
            }
        };
        menu.Items.Add(closeOthers);
        menu.Items.Add(new MenuFlyoutSeparator());
        var restart = new MenuFlyoutItem
        {
            Text = "Restart", IsEnabled = session.LastCommand is not null,
        };
        restart.Click += (_, _) =>
        {
            ActivateTerminalSession(session);
            RestartTerminalSession(session);
        };
        menu.Items.Add(restart);
        return menu;
    }

    private async Task CloseTerminalSessionAsync(TerminalSession session)
    {
        if (session.Running || session.HasChildren)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = TerminalPanel.XamlRoot ?? XamlRoot,
                Title = "Stop and close this session?",
                Content = $"\"{session.LastCommand ?? "A command"}\" is still running in session {session.Number}. " +
                          "Closing stops it and anything it started.",
                PrimaryButtonText = "Stop and close",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || stopped)
            {
                return;
            }
        }

        session.Closed = true;
        KillShellTree(session, announce: false);
        terminalSessions.Remove(session);
        if (activeTerminal == session)
        {
            activeTerminal = terminalSessions.LastOrDefault();
            if (activeTerminal is { } next)
            {
                TerminalInput.Text = next.InputDraft;
            }
        }
        RebuildTerminalTabs();
        ShowActiveTerminalSession();
        SaveTerminalTabs();
        if (terminalSessions.Count == 0)
        {
            terminalTimer?.Stop();
        }
    }

    private void StartShell(TerminalSession session, string folder)
    {
        session.Started = true;
        KillShellTree(session, announce: false);
        session.Folder = Directory.Exists(folder) ? folder : ActiveFolderOrProfile();
        session.Ready = false;
        session.Running = false;
        session.HasChildren = false;
        session.StopRequestedAt = null;
        session.LocalhostUrl = null;
        session.UrlTail = "";

        string? executable = ShellExecutable(session.Kind);
        if (executable is null && session.Kind == TerminalShellKind.GitBash)
        {
            AppendTerminalSystem(session, "Git Bash not found — using PowerShell.");
            session.Kind = TerminalShellKind.PowerShell;
            executable = ShellExecutable(session.Kind);
        }
        if (executable is null)
        {
            AppendTerminalSystem(session, $"{TerminalShells.Label(session.Kind)} not found on this machine.");
            session.ShellAlive = false;
            UpdateTerminalControls();
            SaveTerminalTabs();
            return;
        }

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = session.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = System.Text.Encoding.UTF8,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.ArgumentList.Add(session.Kind == TerminalShellKind.GitBash ? "--login" : "-NoLogo");
        if (session.Kind == TerminalShellKind.GitBash)
        {
            start.ArgumentList.Add("-i");
        }
        // Plain logs: no colors or cursor tricks from npm/Vite over a pipe.
        start.Environment["TERM"] = "dumb";
        start.Environment["NO_COLOR"] = "1";
        start.Environment["FORCE_COLOR"] = "0";
        start.Environment["npm_config_color"] = "false";

        lock (session.Log)
        {
            session.LogMark = session.Log.Length;
        }
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("The shell did not start.");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            AppendTerminalSystem(session, $"Could not start {TerminalShells.Label(session.Kind)}: {error.Message}");
            session.ShellAlive = false;
            UpdateTerminalControls();
            return;
        }

        session.Process = process;
        session.ShellAlive = true;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => DispatcherQueue.TryEnqueue(() => TerminalShellExited(session, process));
        _ = ReadTerminalOutputAsync(session, process, process.StandardOutput);
        _ = ReadTerminalOutputAsync(session, process, process.StandardError);
        WriteToShell(session, ShellSetupCommand(session));
        if (session.Kind == TerminalShellKind.PowerShell)
        {
            // PowerShell may not call its prompt function over a pipe, so each
            // command is followed by an explicit sentinel line (see Send).
            WriteToShell(session, PowerShellSentinelCommand(session));
        }
        terminalTimer?.Start();
        RebuildTerminalTabs();
        UpdateTerminalControls();
        SaveTerminalTabs();
    }

    // The sentinel is marker + cwd + marker, matching TerminalLog's parsing
    // and its checks: the full marker must appear on both sides of the cwd.
    private string ShellSetupCommand(TerminalSession session) => session.Kind == TerminalShellKind.GitBash
        ? $"PS1=''; PROMPT_COMMAND='printf \"\\037F2PROMPT-{session.MarkerId}\\037%s\\037F2PROMPT-{session.MarkerId}\\037\\n\" \"$(cygpath -w \"$PWD\")\"'"
        // No prompt function: PowerShell may or may not call it over a pipe,
        // and a second sentinel could mark a just-started command idle.
        // The explicit sentinel after each command is the single source.
        : "[Console]::InputEncoding=[System.Text.Encoding]::UTF8; " +
          "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8";

    private static string PowerShellSentinelCommand(TerminalSession session) =>
        "[Console]::WriteLine([char]31+'F2PROMPT-" + session.MarkerId + "'+[char]31+$PWD.Path+" +
        "[char]31+'F2PROMPT-" + session.MarkerId + "'+[char]31)";

    private async Task ReadTerminalOutputAsync(TerminalSession session, Process process, StreamReader reader)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                string chunk = new(buffer, 0, read);
                IReadOnlyList<string> prompts;
                lock (session.Log)
                {
                    prompts = session.Log.Append(chunk);
                }
                session.Dirty = true;

                string? url;
                lock (session.Log)
                {
                    session.UrlTail += TerminalText.StripAnsi(chunk);
                    if (session.UrlTail.Length > 1024)
                    {
                        session.UrlTail = session.UrlTail[^1024..];
                    }
                    url = TerminalText.FindLocalhostUrl(session.UrlTail);
                }
                if (url is not null && url != session.LocalhostUrl)
                {
                    session.LocalhostUrl = url;
                    DispatcherQueue.TryEnqueue(UpdateTerminalControls);
                }

                if (prompts.Count > 0)
                {
                    string cwd = prompts[^1];
                    DispatcherQueue.TryEnqueue(() => TerminalPromptSeen(session, process, cwd));
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The shell was stopped or closed; its exit is handled separately.
        }
    }

    private void TerminalPromptSeen(TerminalSession session, Process process, string cwd)
    {
        if (stopped || session.Closed || session.Process != process) return;
        if (Directory.Exists(cwd) && session.Folder != cwd)
        {
            session.Folder = cwd;
            SaveTerminalTabs();
        }
        if (!session.Ready)
        {
            // Drop the shell's own startup prompt/profile noise; the log
            // starts clean at the first real prompt.
            lock (session.Log)
            {
                session.Log.TruncateTo(session.LogMark);
            }
            AppendTerminalSystem(session, $"{TerminalShells.Label(session.Kind)} · {session.Folder}");
            session.Dirty = true;
            FlushTerminalLog();
        }
        session.Ready = true;
        session.Running = false;
        session.StopRequestedAt = null;
        session.LocalhostUrl = null;
        session.UrlTail = "";
        if (session.PendingRestart)
        {
            session.PendingRestart = false;
            if (session.LastCommand is { } command) SendTerminalCommand(session, command);
        }
        else if (session.PendingCommand is { } pending)
        {
            session.PendingCommand = null;
            SendTerminalCommand(session, pending);
        }
        UpdateTerminalControls();
    }

    private void TerminalShellExited(TerminalSession session, Process process)
    {
        if (session.Closed || session.Process != process) return;
        session.Process = null;
        session.ShellAlive = false;
        session.Ready = false;
        session.Running = false;
        session.HasChildren = false;
        session.StopRequestedAt = null;
        session.LocalhostUrl = null;
        AppendTerminalSystem(session, "Shell exited. Restart runs the last command in a new shell.");
        if (session.PendingRestart)
        {
            session.PendingRestart = false;
            session.PendingCommand = session.LastCommand;
            StartShell(session, session.Folder);
        }
        UpdateTerminalControls();
    }

    private bool WriteToShell(TerminalSession session, string line)
    {
        if (session.Process is not { } process || !session.ShellAlive) return false;
        try
        {
            process.StandardInput.WriteLine(line);
            process.StandardInput.Flush();
            return true;
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    private void SendTerminalCommand(TerminalSession session, string command,
        string? echo = null, bool trackLast = true)
    {
        command = command.TrimEnd();
        if (command.Length == 0) return;
        lock (session.Log)
        {
            session.Log.Append($"> {echo ?? command}\n");
        }
        session.Dirty = true;
        session.Running = true;
        session.StopRequestedAt = null;
        session.LocalhostUrl = null;
        session.UrlTail = "";
        if (trackLast)
        {
            session.LastCommand = command;
            if (session.History.LastOrDefault() != command)
            {
                session.History.Add(command);
            }
            session.HistoryIndex = session.History.Count;
        }
        if (!WriteToShell(session, command) ||
            session.Kind == TerminalShellKind.PowerShell &&
            !WriteToShell(session, PowerShellSentinelCommand(session)))
        {
            session.Running = false;
            AppendTerminalSystem(session, "The shell is not accepting input. Restart to start a new shell.");
        }
        FlushTerminalLog();
        UpdateTerminalControls();
        if (trackLast)
        {
            SaveTerminalTabs();
        }
    }

    private void TerminalInputKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (activeTerminal is not { } session) return;

        if (args.Key == VirtualKey.C && ModifierDown(VirtualKey.Control))
        {
            args.Handled = true;
            if (session.Running || session.HasChildren)
            {
                StopTerminal(session);
            }
            else
            {
                TerminalInput.Text = "";
            }
            return;
        }

        switch (args.Key)
        {
            case VirtualKey.Enter:
            {
                args.Handled = true;
                string command = TerminalInput.Text.Trim();
                TerminalInput.Text = "";
                session.InputDraft = "";
                if (command.Length == 0) return;
                if (!session.ShellAlive)
                {
                    session.PendingCommand = command;
                    StartShell(session, session.Folder);
                }
                else if (!session.Ready)
                {
                    session.PendingCommand = command;
                }
                else
                {
                    SendTerminalCommand(session, command);
                }
                break;
            }
            case VirtualKey.Up when session.History.Count > 0:
                args.Handled = true;
                if (session.HistoryIndex == session.History.Count)
                {
                    session.InputDraft = TerminalInput.Text;
                }
                session.HistoryIndex = Math.Max(0, session.HistoryIndex - 1);
                TerminalInput.Text = session.History[session.HistoryIndex];
                TerminalInput.SelectionStart = TerminalInput.Text.Length;
                break;
            case VirtualKey.Down when session.History.Count > 0:
                args.Handled = true;
                session.HistoryIndex = Math.Min(session.History.Count, session.HistoryIndex + 1);
                TerminalInput.Text = session.HistoryIndex == session.History.Count
                    ? session.InputDraft
                    : session.History[session.HistoryIndex];
                TerminalInput.SelectionStart = TerminalInput.Text.Length;
                break;
        }
    }

    private void StopTerminalCommand(object sender, RoutedEventArgs args)
    {
        if (activeTerminal is { } session) StopTerminal(session);
    }

    /// <summary>
    /// Stops the foreground command by killing the shell's descendant tree
    /// (npm → node/Vite), leaving the shell usable. Pressing Stop again, or a
    /// command that ignores it for two seconds, kills the whole shell;
    /// Restart then starts a fresh shell in the same folder.
    /// </summary>
    private void StopTerminal(TerminalSession session)
    {
        if (!session.Running && !session.HasChildren) return;
        if (session.StopRequestedAt is not null)
        {
            bool restart = session.PendingRestart;
            session.PendingRestart = false;
            KillShellTree(session, announce: true);
            if (restart)
            {
                session.PendingCommand = session.LastCommand;
                StartShell(session, session.Folder);
            }
            UpdateTerminalControls();
            return;
        }

        session.StopRequestedAt = DateTimeOffset.UtcNow;
        if (session.Process is { } process)
        {
            KillDescendants(process.Id);
        }
        UpdateTerminalControls();
    }

    private void RestartTerminalCommand(object sender, RoutedEventArgs args)
    {
        if (activeTerminal is { } session) RestartTerminalSession(session);
    }

    private void RestartTerminalSession(TerminalSession session)
    {
        if (session.LastCommand is not { } command) return;
        if (session.Running || session.HasChildren)
        {
            session.PendingRestart = true;
            StopTerminal(session);
        }
        else if (session.ShellAlive && session.Ready)
        {
            SendTerminalCommand(session, command);
        }
        else
        {
            session.PendingCommand = command;
            StartShell(session, session.Folder);
        }
        TerminalInput.Focus(FocusState.Programmatic);
    }

    /// <summary>Restores the remembered tabs (shell, folder, last command,
    /// active tab) without starting any shell; each starts lazily when the
    /// terminal is first opened or the tab is first selected. Last commands
    /// are remembered for Restart only and never re-run automatically.</summary>
    private void LoadTerminalTabs()
    {
        try
        {
            TerminalTabState state = TerminalTabStore.Deserialize(
                File.ReadAllText(TerminalTabsSetting));
            foreach (TerminalTabEntry entry in state.Tabs)
            {
                var session = new TerminalSession(++terminalCounter, entry.Kind, entry.Folder)
                {
                    LastCommand = entry.LastCommand,
                };
                if (entry.LastCommand is { } command)
                {
                    session.History.Add(command);
                    session.HistoryIndex = session.History.Count;
                }
                terminalSessions.Add(session);
            }
            activeTerminal = state.ActiveIndex >= 0 && state.ActiveIndex < terminalSessions.Count
                ? terminalSessions[state.ActiveIndex]
                : terminalSessions.FirstOrDefault();
            RebuildTerminalTabs();
            ShowActiveTerminalSession();
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Missing or unreadable setting: no remembered tabs.
        }
    }

    private void SaveTerminalTabs()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TerminalTabsSetting)!);
            var entries = terminalSessions
                .Select(session => new TerminalTabEntry(session.Kind, session.Folder, session.LastCommand))
                .ToList();
            int active = activeTerminal is null ? -1 : terminalSessions.IndexOf(activeTerminal);
            File.WriteAllText(TerminalTabsSetting, TerminalTabStore.Serialize(entries, active));
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowTerminalNotice("Could not remember the terminal tabs. They apply to this session only.");
        }
    }

    private void RememberPreferredShell(TerminalShellKind kind)
    {
        preferredTerminalShell = kind;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TerminalShellSetting)!);
            File.WriteAllText(TerminalShellSetting, kind == TerminalShellKind.PowerShell ? "powershell" : "git-bash");
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowTerminalNotice("Could not remember the shell choice. It applies to this session only.");
        }
    }

    private void TerminalCdToActiveFolder(object sender, RoutedEventArgs args)
    {
        if (activeTerminal is not { } session || navigation.Active is not { } active) return;
        if (!session.ShellAlive || !session.Ready || session.Running)
        {
            ShowTerminalNotice("Wait for the shell to be idle before changing folder.");
            return;
        }
        string folder = active.Path;
        string command = session.Kind == TerminalShellKind.GitBash
            ? $"cd -- '{folder.Replace('\\', '/').Replace("'", "'\\''")}'"
            : $"Set-Location -LiteralPath '{folder.Replace("'", "''")}'";
        SendTerminalCommand(session, command, echo: $"cd {folder}", trackLast: false);
        TerminalInput.Focus(FocusState.Programmatic);
    }

    private void OpenTerminalLocalhost(object sender, RoutedEventArgs args)
    {
        if (activeTerminal?.LocalhostUrl is not { } url) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowTerminalNotice($"Could not open {url}. {error.Message}");
        }
    }

    private void ClearTerminalLog(object sender, RoutedEventArgs args)
    {
        if (activeTerminal is not { } session) return;
        lock (session.Log)
        {
            session.Log.Clear();
        }
        session.Dirty = true;
        FlushTerminalLog(force: true);
        TerminalInput.Focus(FocusState.Programmatic);
    }

    private void AppendTerminalSystem(TerminalSession session, string text)
    {
        lock (session.Log)
        {
            session.Log.Append($"[{text}]\n");
        }
        session.Dirty = true;
    }

    private void FlushTerminalLog(bool force = false)
    {
        if (activeTerminal is not { } session || (!force && !session.Dirty)) return;
        bool atBottom = force ||
            TerminalScroll.VerticalOffset >= TerminalScroll.ScrollableHeight - 24;
        string text;
        lock (session.Log)
        {
            text = session.Log.Text;
        }
        session.Dirty = false;
        if (TerminalLogText.Text != text)
        {
            TerminalLogText.Text = text;
        }
        if (atBottom)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                TerminalScroll.ChangeView(null, TerminalScroll.ScrollableHeight, null, disableAnimation: true));
        }
    }

    private void TerminalTick()
    {
        if (stopped) return;
        FlushTerminalLog();

        // Poll for child processes about once a second: the running indicator,
        // Stop, and close confirmations key off this as well as the sentinel,
        // so a backgrounded server (npm run dev &) is still accounted for.
        if (++terminalTickCount % 8 != 0) return;
        Dictionary<int, int>? parents = null;
        bool changed = false;
        foreach (TerminalSession session in terminalSessions)
        {
            if (session.ShellAlive && session.Process is { } process)
            {
                parents ??= ProcessParents();
                bool hasChildren = HasDescendant(parents, process.Id);
                if (hasChildren != session.HasChildren)
                {
                    session.HasChildren = hasChildren;
                    changed = true;
                }
            }

            if (session.StopRequestedAt is { } requested &&
                DateTimeOffset.UtcNow - requested > TimeSpan.FromSeconds(2) &&
                (session.Running || session.HasChildren) && session.ShellAlive)
            {
                bool restart = session.PendingRestart;
                session.PendingRestart = false;
                KillShellTree(session, announce: true);
                if (restart)
                {
                    session.PendingCommand = session.LastCommand;
                    StartShell(session, session.Folder);
                }
                changed = true;
            }
        }
        if (changed)
        {
            UpdateTerminalControls();
        }
    }

    private void UpdateTerminalControls()
    {
        bool anyRunning = HasRunningTerminalSessions;
        TerminalRunningDot.Opacity = anyRunning ? 1 : 0;
        ToolTipService.SetToolTip(TerminalToggle, TerminalPoppedOut
            ? "Terminal (popped out \u2014 click to bring forward)"
            : anyRunning ? "Terminal (a command is running)" : "Terminal");
        ToolTipService.SetToolTip(TerminalPopOut,
            TerminalPoppedOut ? "Dock terminal" : "Pop out terminal");
        AutomationProperties.SetName(TerminalPopOut,
            TerminalPoppedOut ? "Dock terminal" : "Pop out terminal");

        foreach (TerminalSession session in terminalSessions)
        {
            if (session.Tab is { } tab)
            {
                tab.IsChecked = session == activeTerminal;
            }
            if (session.TabLabel is { } label)
            {
                label.Text = $"{session.Number} · {TerminalShells.Label(session.Kind)}";
            }
            if (session.TabDot is { } dot)
            {
                dot.Opacity = session.Running || session.HasChildren ? 1 : 0;
            }
        }

        TerminalSession? active = activeTerminal;
        TerminalStop.IsEnabled = active is not null && (active.Running || active.HasChildren);
        TerminalRestart.IsEnabled = active?.LastCommand is not null;
        TerminalClear.IsEnabled = active is not null;
        TerminalOpenLocalhost.Visibility = active?.LocalhostUrl is not null
            ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(TerminalOpenLocalhost, active?.LocalhostUrl);
        TerminalGoToFolder.IsEnabled = active is { ShellAlive: true, Ready: true, Running: false } &&
                                       navigation.Active is not null;
        TerminalInput.IsEnabled = active is not null;
        TerminalInput.PlaceholderText = active switch
        {
            null => "Type a command and press Enter",
            { Started: false } => "Restored tab — type a command or press Restart",
            { ShellAlive: false } => "Shell stopped — type a command or press Restart",
            { Ready: false } => "Starting shell…",
            _ => "Type a command and press Enter",
        };
        if (active is not null)
        {
            string state = active.Running || active.HasChildren
                ? active.StopRequestedAt is not null ? " · stopping…" : " · running"
                : !active.Started ? " · restored"
                : active.ShellAlive ? "" : " · stopped";
            TerminalStatus.Text = $"{TerminalShells.Label(active.Kind)} · {active.Folder}{state}";
            ToolTipService.SetToolTip(TerminalStatus, TerminalStatus.Text);
        }
    }

    private void KillShellTree(TerminalSession session, bool announce)
    {
        if (session.Process is { } process)
        {
            session.Process = null;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Already exited.
            }
        }
        bool wasAlive = session.ShellAlive;
        session.ShellAlive = false;
        session.Ready = false;
        session.Running = false;
        session.HasChildren = false;
        session.StopRequestedAt = null;
        session.LocalhostUrl = null;
        if (announce && wasAlive)
        {
            AppendTerminalSystem(session, "Stopped. Restart runs the last command in a new shell.");
        }
    }

    internal void StopTerminalSessions()
    {
        SaveTerminalTabs();
        terminalTimer?.Stop();
        foreach (TerminalSession session in terminalSessions)
        {
            session.Closed = true;
            KillShellTree(session, announce: false);
        }
    }

    // Descendant lookup via a Toolhelp snapshot; no extra dependency needed.
    private static Dictionary<int, int> ProcessParents()
    {
        var parents = new Dictionary<int, int>();
        nint snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot == -1) return parents;
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                } while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return parents;
    }

    private static bool HasDescendant(Dictionary<int, int> parents, int root)
    {
        foreach (int pid in parents.Keys)
        {
            int current = pid;
            for (int depth = 0; depth < 64 && parents.TryGetValue(current, out int parent); depth++)
            {
                if (parent == root) return true;
                if (parent == current || parent == 0) break;
                current = parent;
            }
        }
        return false;
    }

    private static int KillDescendants(int root)
    {
        Dictionary<int, int> parents = ProcessParents();
        var descendants = new List<int>();
        var frontier = new Queue<int>([root]);
        while (frontier.Count > 0)
        {
            int parent = frontier.Dequeue();
            foreach ((int pid, int pidParent) in parents)
            {
                if (pidParent == parent && !descendants.Contains(pid))
                {
                    descendants.Add(pid);
                    frontier.Enqueue(pid);
                }
            }
        }

        int killed = 0;
        // Children first, so nothing respawns a sibling on the way down.
        for (int i = descendants.Count - 1; i >= 0; i--)
        {
            try
            {
                using Process child = Process.GetProcessById(descendants[i]);
                child.Kill(entireProcessTree: false);
                killed++;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // Already exited.
            }
        }
        return killed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public ProcessEntry32() => ExeFile = "";

        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    private sealed class TerminalSession
    {
        public TerminalSession(int number, TerminalShellKind kind, string folder)
        {
            Number = number;
            Kind = kind;
            Folder = folder;
            MarkerId = Guid.NewGuid().ToString("N")[..8];
            Log = new TerminalLog($"\u001fF2PROMPT-{MarkerId}\u001f");
        }

        public int Number { get; }
        public string MarkerId { get; }
        public TerminalLog Log { get; }
        public TerminalShellKind Kind { get; set; }
        public string Folder { get; set; }
        public Process? Process { get; set; }
        public bool Started { get; set; }
        public bool ShellAlive { get; set; }
        public bool Ready { get; set; }
        public bool Running { get; set; }
        public bool HasChildren { get; set; }
        public bool Closed { get; set; }
        public bool Dirty { get; set; }
        public bool PendingRestart { get; set; }
        public string? PendingCommand { get; set; }
        public string? LastCommand { get; set; }
        public string? LocalhostUrl { get; set; }
        public string UrlTail { get; set; } = "";
        public int LogMark { get; set; }
        public DateTimeOffset? StopRequestedAt { get; set; }
        public List<string> History { get; } = [];
        public int HistoryIndex { get; set; }
        public string InputDraft { get; set; } = "";
        public ToggleButton? Tab { get; set; }
        public TextBlock? TabLabel { get; set; }
        public Ellipse? TabDot { get; set; }
    }
}
