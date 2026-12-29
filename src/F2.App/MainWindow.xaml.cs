using F2.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace F2.App;

public sealed partial class MainWindow : Window
{
    private readonly DocumentWorkspace workspace = new();
    private readonly Dictionary<TabViewItem, BufferView> views = [];
    private bool busy;
    private bool canClose;
    private bool editorOpen;
    private double editorWidth = 450;
    private string? editorMessage;

    public MainWindow()
    {
        InitializeComponent();
        Browser.PlaceToolbar(ToolbarHost);
        Browser.ShowEditorRequested += ShowEditor;
        AppWindow.Resize(new SizeInt32(1150, 730));
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "F-2.ico"));
        AppWindow.Closing += WindowClosing;
        Closed += (_, _) =>
        {
            Browser.Stop();
            StopMarkdownPreview();
        };
        markdownTimer = DispatcherQueue.CreateTimer();
        markdownTimer.IsRepeating = false;
        markdownTimer.Interval = TimeSpan.FromMilliseconds(180);
        markdownTimer.Tick += RenderMarkdownPreview;
        Browser.OwnerId = AppWindow.Id;
        Browser.ShellOwner = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                Browser.RefreshClipboard();            }
        };
        Browser.HasOpenDocuments = sources => workspace.Buffers.Any(buffer =>
            sources.Any(source => LocalPaths.Chain(source, buffer.Path).Count > 0)) ||
            Browser.HasDirtyInlineBufferIn(sources);
        Browser.IsOpenInEditorTab = path => workspace.Buffers.Any(buffer =>
            LocalPaths.Comparer.Equals(buffer.Path, path));
        Browser.OpenDocument += OpenDocument;
        Browser.OpenConflictDocument += OpenConflictDocument;
        Browser.GitStatusChanged += UpdateConflictPanel;
        Browser.GitPreviewChanged += UpdateGitPreview;
        Browser.IsEditorBusy = () => busy;
        Browser.HasUnsavedDocuments = () => workspace.Buffers.Any(buffer => buffer.IsDirty) ||
            Browser.HasDirtyInlineBuffers;
        Browser.ItemMoved += (source, destination) =>
        {
            workspace.ApplyMove(source, destination);
            UpdateEditorStatus();
        };
        Root.SizeChanged += (_, _) => UpdateEditorLayout();

        var save = new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control };
        save.Invoked += async (_, args) =>
        {
            args.Handled = true;
            // Ctrl+S saves the inline page when it has focus, otherwise the
            // active editor tab as before.
            if (Browser.InlinePageFocused)
            {
                await Browser.SaveInlinePageAsync();
            }
            else
            {
                await SaveActiveAsync();
            }
        };
        Root.KeyboardAccelerators.Add(save);

        Root.Loaded += OpenStartingFolder;
    }

    private async void OpenStartingFolder(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OpenStartingFolder;
        await Browser.OpenInitialFolderAsync(Environment.GetCommandLineArgs().ElementAtOrDefault(1));
    }

    private async void OpenDocument(string path) => await OpenDocumentAsync(path, resolve: Browser.HasGitConflict(path));

    private async void OpenConflictDocument(string path) => await OpenDocumentAsync(path, resolve: true);

    private async Task OpenDocumentAsync(string path, bool resolve)
    {
        if (busy || Browser.IsTransferring)
        {
            return;
        }

        if (Browser.HasDirtyInlineBuffer(path))
        {
            // One buffer per file: opening a tab now would create a second,
            // diverging copy of the unsaved inline edits.
            Browser.ShowNotice(
                $"Save the unsaved inline edits to {System.IO.Path.GetFileName(path)} before opening it in an editor tab.",
                actionable: true);
            return;
        }

        if (diffOpen)
        {
            Browser.DismissGitPreview();
        }
        busy = true;
        try
        {
            TextDocument? existing = workspace.Buffers.FirstOrDefault(buffer => LocalPaths.Comparer.Equals(buffer.Path, path));
            BufferView? previous = views.Values.FirstOrDefault(view => view.Document == existing);
            if (previous is not null)
            {
                previous.Editor.IsReadOnly = true;
            }
            TextDocument document;
            try
            {
                document = await workspace.OpenAsync(path, reloadClean: resolve);
            }
            finally
            {
                if (previous is not null)
                {
                    previous.Editor.IsReadOnly = false;
                }
            }

            BufferView view = previous ?? AddTab(document);
            if (previous is not null && resolve && !document.IsDirty)
            {
                view.Editor.Text = ToEditorText(document.Text);
            }
            view.ConflictRequested |= resolve;
            if (resolve)
            {
                view.ConflictIndex = 0;
            }
            editorMessage = null;
            Tabs.SelectedItem = view.Tab;
            SetEditorOpen(true);
            Browser.RefreshTextPreview();
            view.Editor.Focus(FocusState.Programmatic);
            if (resolve)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ActiveView == view)
                    {
                        SelectConflict(view);
                    }
                });
            }
        }
        catch (InvalidDataException) when (!resolve)
        {
            await Browser.OpenDefaultAsync(path);
        }
        catch (Exception error) when (BrowserPane.IsFileError(error) || error is InvalidDataException)
        {
            string message = $"Could not open file: {error.Message}";
            if (editorOpen)
            {
                editorMessage = message;
            }
            else
            {
                Browser.ShowNotice(message);
            }
        }
        finally
        {
            busy = false;
            UpdateEditorStatus();
        }
    }

    private BufferView AddTab(TextDocument document)
    {
        var editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Text = ToEditorText(document.Text),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top, PlaceholderText = "Empty file"
        };
        ScrollViewer.SetHorizontalScrollMode(editor, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor, $"Edit {document.Name}");
        var header = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        // Middle-click on the tab header closes the tab through the same
        // flow as the x (dirty prompt included). The handler sits on the
        // header element only, so middle-clicking in the editor text
        // itself never closes anything.
        var headerHost = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        headerHost.Children.Add(header);
        var tab = new TabViewItem { Header = headerHost, Content = editor };
        headerHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(async (_, args) =>
        {
            if (args.GetCurrentPoint(headerHost).Properties.IsMiddleButtonPressed)
            {
                args.Handled = true;
                await CloseEditorTabAsync(tab);
            }
        }), handledEventsToo: true);
        var tabMenu = new MenuFlyout();
        var closeItem = new MenuFlyoutItem { Text = "Close" };
        closeItem.Click += async (_, _) => await CloseEditorTabAsync(tab);
        tabMenu.Items.Add(closeItem);
        var closeOthersItem = new MenuFlyoutItem { Text = "Close others" };
        closeOthersItem.Click += async (_, _) =>
        {
            foreach (object item in Tabs.TabItems.ToArray())
            {
                if (item is TabViewItem other && other != tab)
                {
                    await CloseEditorTabAsync(other);
                }
            }
            if (views.ContainsKey(tab))
            {
                Tabs.SelectedItem = tab;
            }
        };
        tabMenu.Items.Add(closeOthersItem);
        tabMenu.Opening += (_, _) =>
            closeOthersItem.IsEnabled = Tabs.TabItems.Count > 1;
        headerHost.ContextFlyout = tabMenu;
        var view = new BufferView(document, tab, editor, header);
        views.Add(tab, view);
        UpdateTab(view);
        editor.TextChanged += (_, _) =>
        {
            document.Edit(editor.Text);
            UpdateTab(view);
            editorMessage = null;
            UpdateEditorStatus();
        };
        Tabs.TabItems.Add(tab);
        return view;
    }

    private void TabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Tabs.SelectedItem is TabViewItem tab && views.TryGetValue(tab, out var view))
        {
            workspace.Activate(view.Document);
            editorMessage = null;
            UpdateEditorStatus();
        }
    }

    private async void SaveClicked(object sender, RoutedEventArgs args) => await SaveActiveAsync();

    private async Task SaveActiveAsync()
    {
        if (busy || diffOpen || Browser.IsTransferring || workspace.Active is not { IsDirty: true } document)
        {
            return;
        }

        busy = true;
        try
        {
            await SaveAsync(document);
        }
        finally
        {
            busy = false;
            UpdateEditorStatus();
        }
    }

    private async Task<bool> SaveAsync(TextDocument document)
    {
        BufferView view = views.Values.First(view => view.Document == document);
        view.Editor.IsReadOnly = true;
        editorMessage = "Saving…";
        UpdateEditorStatus();
        try
        {
            await Task.Run(document.SaveAsync);
            editorMessage = $"Saved {document.Name}";
            Browser.RefreshAfterFileChange();
            Browser.RefreshTextPreview(document.Path);
            UpdateTab(view);
            return true;
        }
        catch (Exception error) when (BrowserPane.IsFileError(error) || error is InvalidDataException)
        {
            editorMessage = $"Could not save: {error.Message}";
            return false;
        }
        finally
        {
            view.Editor.IsReadOnly = false;
            UpdateEditorStatus();
        }
    }

    private async void CloseActiveEditorTab(object sender, RoutedEventArgs args)
    {
        if (ActiveView is { } view) await CloseEditorTabAsync(view.Tab);
    }

    private async void CloseTabRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab is TabViewItem tab) await CloseEditorTabAsync(tab);
    }

    private async Task CloseEditorTabAsync(TabViewItem tab)
    {
        if (busy || Browser.IsTransferring || !views.TryGetValue(tab, out var view))
        {
            return;
        }

        busy = true;
        UpdateEditorStatus();
        try
        {
            if (await ConfirmCloseAsync(view.Document))
            {
                workspace.Close(view.Document);
                ReleaseMarkdownPreview(view.Document);
                views.Remove(tab);
                Tabs.TabItems.Remove(tab);
                if (workspace.Active is { } active)
                {
                    Tabs.SelectedItem = views.Values.First(view => view.Document == active).Tab;
                }
                else
                {
                    SetEditorOpen(false);
                }
                editorMessage = null;
                Browser.RefreshTextPreview();
            }
        }
        finally
        {
            busy = false;
            UpdateEditorStatus();
        }
    }

    private async void WindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (Browser.IsTransferring)
        {
            args.Cancel = true;
            return;
        }

        if (canClose || (!busy && !workspace.Buffers.Any(buffer => buffer.IsDirty) &&
                         !Browser.HasDirtyInlineBuffers && !Browser.HasRunningTerminalSessions))
        {
            Browser.CloseTerminalWindowForShutdown();
            Browser.ClosePreviewWindowForShutdown();
            return;
        }

        args.Cancel = true;
        if (busy)
        {
            return;
        }

        busy = true;
        try
        {
            if (workspace.Buffers.Any(buffer => buffer.IsDirty))
            {
                SetEditorOpen(true);
                foreach (TextDocument document in workspace.Buffers.Where(buffer => buffer.IsDirty))
                {
                    Tabs.SelectedItem = views.Values.First(view => view.Document == document).Tab;
                    if (!await ConfirmCloseAsync(document))
                    {
                        return;
                    }
                }
            }

            foreach (TextDocument document in Browser.DirtyInlineBuffers)
            {
                if (!await ConfirmCloseInlineAsync(document))
                {
                    return;
                }
            }

            if (Browser.HasRunningTerminalSessions)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot,
                    Title = "Stop terminal sessions and close?",
                    Content = $"Still running: {Browser.RunningTerminalSummary}. " +
                              "Closing F-2 stops terminal sessions and anything they started.",
                    PrimaryButtonText = "Stop and close",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }
            }

            canClose = true;
            Browser.CloseTerminalWindowForShutdown();
            Browser.ClosePreviewWindowForShutdown();
            Close();
        }
        finally
        {
            busy = false;
            if (!canClose)
            {
                UpdateEditorStatus();
            }
        }
    }

    private async Task<bool> ConfirmCloseAsync(TextDocument document)
    {
        if (!document.IsDirty)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = $"Save changes to {document.Name}?",
            Content = document.Path,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Discard",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => await SaveAsync(document),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private async Task<bool> ConfirmCloseInlineAsync(TextDocument document)
    {
        if (!document.IsDirty)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = $"Save changes to {document.Name}?",
            Content = document.Path,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Discard",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => await Browser.SaveInlineBufferAsync(document),
            ContentDialogResult.Secondary => DiscardInline(document),
            _ => false,
        };

        bool DiscardInline(TextDocument buffer)
        {
            Browser.DiscardInlineBuffer(buffer);
            return true;
        }
    }

    private static void UpdateTab(BufferView view)
    {
        string title = view.Document.IsDirty ? $"{view.Document.Name} •" : view.Document.Name;
        view.Header.Text = title;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(view.Tab, title);
    }

    private void UpdateEditorStatus()
    {
        TextDocument? active = workspace.Active;
        foreach (BufferView view in views.Values)
        {
            view.Header.FontWeight = view.Document == active
                ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }

        SaveButton.IsEnabled = !busy && active?.IsDirty == true;
        DocumentPath.Text = active?.Path ?? "";
        ToolTipService.SetToolTip(DocumentPath, active?.Path);
        EditorStatus.Text = editorMessage ?? (active?.IsDirty == true ? "Unsaved changes" : "");
        EditorStatus.Visibility = EditorStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateConflictPanel();
        UpdateEditorLayout();
    }

    private void ShowEditor()
    {
        Browser.DismissGitPreview();
        SetEditorOpen(true);
    }
    private void HideEditor(object sender, RoutedEventArgs args) => SetEditorOpen(false);

    private void SetEditorOpen(bool open)
    {
        editorOpen = open;
        UpdateEditorLayout();
    }

    private void UpdateEditorLayout()
    {
        Browser.SetShowEditorVisible((!editorOpen || diffOpen) && workspace.Buffers.Count > 0);
        bool showEditor = editorOpen && !diffOpen;
        if (!showEditor)
        {
            EditorPanel.Visibility = Visibility.Collapsed;
            DiffPanel.Visibility = diffOpen ? Visibility.Visible : Visibility.Collapsed;
            EditorSplitter.Visibility = DiffPanel.Visibility;
            EditorColumn.Width = new GridLength(diffOpen ? Math.Min(editorWidth, AvailableEditorWidth()) : 0);
            StopMarkdownMedia();
            CancelMarkdownPreview();
            return;
        }

        bool canPreviewMarkdown = IsMarkdownDocument(workspace.Active);
        MarkdownPreviewButton.Visibility = canPreviewMarkdown ? Visibility.Visible : Visibility.Collapsed;
        MarkdownPreviewButton.IsChecked = markdownPreviewEnabled;
        bool showMarkdown = canPreviewMarkdown && markdownPreviewEnabled;
        MarkdownPane.Visibility = showMarkdown ? Visibility.Visible : Visibility.Collapsed;
        MarkdownColumn.Width = showMarkdown ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        double width = showMarkdown ? markdownEditorWidth : editorWidth;
        EditorColumn.Width = new GridLength(Math.Min(width, AvailableEditorWidth()));
        DiffPanel.Visibility = Visibility.Collapsed;
        EditorPanel.Visibility = EditorSplitter.Visibility = Visibility.Visible;
        ScheduleMarkdownPreview();
    }

    private double AvailableEditorWidth()
    {
        double width = Root.ActualWidth - Root.Padding.Left - Root.Padding.Right - EditorSplitter.Width;
        return Math.Max(0, width - Math.Min(400, width * 0.35));
    }

    private void ResizeEditor(object sender, DragDeltaEventArgs args)
    {
        double available = AvailableEditorWidth();
        double width = Math.Clamp(EditorColumn.Width.Value - args.HorizontalChange, Math.Min(200, available), available);
        if (!diffOpen && MarkdownPane.Visibility == Visibility.Visible)
        {
            markdownEditorWidth = width;
        }
        else
        {
            editorWidth = width;
        }
        UpdateEditorLayout();
    }

    private sealed record BufferView(TextDocument Document, TabViewItem Tab, TextBox Editor, TextBlock Header)
    {
        public bool ConflictRequested { get; set; }
        public int ConflictIndex { get; set; }
        public string? AnalyzedText { get; set; }
        public MergeConflicts? Conflicts { get; set; }
    }
}
