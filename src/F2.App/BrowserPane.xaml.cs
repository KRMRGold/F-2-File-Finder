using F2.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using VirtualKey = Windows.System.VirtualKey;

namespace F2.App;

public sealed partial class BrowserPane : UserControl
{
    private readonly NavigationState navigation = new();
    private readonly Dictionary<string, FolderListing> listings = new(LocalPaths.Comparer);
    private readonly Dictionary<ColumnNavigation, FolderColumn> panes = [];
    private readonly List<FolderRequest> navigationRequests = [];
    private readonly DispatcherQueueTimer renderTimer;
    private DispatcherQueueTimer? noticeTimer;
    private string? noticeText;
    private bool noticeActionable;
    private bool selectPathOnClick = true;

    private string? notice
    {
        get => noticeText;
        set => SetNotice(value);
    }

    private void SetNotice(string? message, bool actionable = false, bool progress = false)
    {
        noticeTimer?.Stop();
        noticeTimer = null;
        noticeText = message;
        noticeActionable = actionable;
        if (message is null || stopped || actionable || progress) return;

        var timer = DispatcherQueue.CreateTimer();
        noticeTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(4);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (stopped || noticeTimer != timer) return;
            notice = null;
            Render();
        };
        timer.Start();
    }

    private void DismissNotice(object sender, RoutedEventArgs args)
    {
        notice = null;
        Render();
    }

    private void SelectAddress(object sender, PointerRoutedEventArgs args)
    {
        if (!selectPathOnClick || args.GetCurrentPoint(PathBox).Properties.IsRightButtonPressed) return;
        selectPathOnClick = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!stopped && PathBox.FocusState != FocusState.Unfocused && !selectPathOnClick)
                PathBox.SelectAll();
        });
    }
    private bool renderQueued;
    private bool updating;
    private bool stopped;

    public WindowId OwnerId { get; set; }
    public event Action<string>? OpenDocument;
    internal event Action? ShowEditorRequested;

    internal void PlaceToolbar(Panel host)
    {
        BrowserLayout.Children.Remove(BrowserToolbar);
        host.Children.Add(BrowserToolbar);
        BrowserToolbar.AddHandler(KeyDownEvent, new KeyEventHandler(FileKeyDown), handledEventsToo: true);
    }

    internal void SetShowEditorVisible(bool visible) =>
        ShowEditorButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowEditorClicked(object sender, RoutedEventArgs args) => ShowEditorRequested?.Invoke();

    public BrowserPane()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, new KeyEventHandler(FileKeyDown), handledEventsToo: true);
        PreviewAutoplay.IsChecked = File.Exists(AutoplaySetting);
        PreviewLoop.IsChecked = File.Exists(LoopSetting);
        LoadPreviewPlayNext();
        LoadPreviewVolume();
        InitPreview();
        InitTerminal();
        WireFileDrag();
        WireGitSelectionDrag();
        PathBox.AddHandler(PointerReleasedEvent, new PointerEventHandler(SelectAddress), handledEventsToo: true);
        PathBox.LostFocus += (_, _) => selectPathOnClick = true;
        PathBox.KeyDown += (_, _) => selectPathOnClick = false;
        renderTimer = DispatcherQueue.CreateTimer();
        renderTimer.Interval = TimeSpan.FromMilliseconds(32);
        renderTimer.IsRepeating = false;
        renderTimer.Tick += (_, _) => Render();
        watchTimer = DispatcherQueue.CreateTimer();
        watchTimer.Interval = TimeSpan.FromMilliseconds(300);
        watchTimer.IsRepeating = false;
        watchTimer.Tick += (_, _) => RefreshChangedFolders();
        previewPlaybackTimer = DispatcherQueue.CreateTimer();
        // 100ms keeps loop-region jumps close to the end handle.
        previewPlaybackTimer.Interval = TimeSpan.FromMilliseconds(100);
        previewPlaybackTimer.Tick += (_, _) => UpdatePreviewPlayback();
    }

    public async Task OpenInitialFolderAsync(string? path)
    {
        if (path is not null)
        {
            await OpenPathAsync(path, null);
            return;
        }

        restoreColumns = true;
        if (await RestoreColumnsAsync())
        {
            return;
        }

        string?[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.GetPathRoot(Environment.SystemDirectory),
        ];
        foreach (string? folder in folders.Distinct(LocalPaths.Comparer))
        {
            if (stopped || navigation.Active is not null || navigationRequests.Count > 0)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(folder))
            {
                await OpenPathAsync(folder, null);
            }
        }
    }

    public void Stop()
    {
        SaveColumns();
        stopped = true;
        noticeTimer?.Stop();
        searchWork?.Cancel();
        StopFolderWatching();
        previewWork?.Cancel();
        ReleasePdfPreview();
        StopPreviewMedia();
        CloseTerminalWindowForShutdown();
        ClosePreviewWindowForShutdown();
        StopTerminalSessions();
        gitRead?.Cancel();
        overviewRead?.Cancel();
        gitDiffRead?.Cancel();
        renderTimer.Stop();
        foreach (FolderColumn column in panes.Values)
        {
            column.CancelExpansions();
        }
        foreach (FolderRequest request in navigationRequests)
        {
            request.Work.Cancel();
        }
        foreach (FolderListing listing in listings.Values)
        {
            listing.Dispose();
        }
    }

    private async void ChooseFolder(object sender, RoutedEventArgs args) =>
        await PickFolderAsync(FolderOpenMode.Current);

    private async void ChooseFolderInNewColumn(object sender, RoutedEventArgs args) =>
        await PickFolderAsync(FolderOpenMode.NewColumn);

    private async Task PickFolderAsync(FolderOpenMode mode)
    {
        if (IsTransferring)
        {
            return;
        }

        ColumnNavigation? column = navigation.Active;
        try
        {
            var result = await new FolderPicker(OwnerId).PickSingleFolderAsync();
            if (result is not null)
            {
                await OpenPathAsync(result.Path, column, mode);
            }
        }
        catch (Exception error)
        {
            ShowNotice($"Could not open the folder picker: {error.Message}");
        }
    }

    private async void PathKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await OpenPathAsync(PathBox.Text.Trim(), navigation.Active);
        }
    }

    private async Task OpenPathAsync(string path, ColumnNavigation? column, FolderOpenMode mode = FolderOpenMode.Current)
    {
        try
        {
            string fullPath = await Task.Run(() => LocalPaths.Normalize(path));
            await NavigateAsync(column, fullPath, mode: mode);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice(error.Message);
        }
    }

    private async void GoBack(object sender, RoutedEventArgs args)
    {
        if (navigation.Active is { Back: { } path } column)
        {
            await NavigateAsync(column, path, HistoryMove.Back);
        }
    }

    private async void GoForward(object sender, RoutedEventArgs args)
    {
        if (navigation.Active is { Forward: { } path } column)
        {
            await NavigateAsync(column, path, HistoryMove.Forward);
        }
    }

    private void Refresh(object sender, RoutedEventArgs args)
    {
        if (IsTransferring || navigation.Active is not { } active || HasRequest(active))
        {
            return;
        }

        RefreshAfterFileChange();
        _ = SearchAsync(clearResults: false);
        var displayedFolders = panes[active].Rows.Where(row => row.IsExpanded)
            .Select(row => row.Entry.Path).Append(active.Path);
        foreach (string path in displayedFolders)
        {
            if (!navigationRequests.Any(request => LocalPaths.Comparer.Equals(request.Path, path)))
            {
                InvalidateListing(path);
            }
        }
        notice = null;
        Render();
    }

    private async Task NavigateAsync(ColumnNavigation? anchor, string path,
        HistoryMove move = HistoryMove.Navigate, FolderOpenMode mode = FolderOpenMode.Current)
    {
        if (stopped || IsTransferring || (anchor is not null && !navigation.Columns.Contains(anchor)))
        {
            return;
        }

        FolderRequest? previous = navigationRequests.Find(request => request.Anchor == anchor);
        if (previous is not null)
        {
            if (LocalPaths.Comparer.Equals(previous.Path, path) && previous.Mode == mode)
            {
                return;
            }
            navigationRequests.Remove(previous);
            previous.Work.Cancel();
        }

        if (mode == FolderOpenMode.Current && move == HistoryMove.Navigate && anchor is not null && LocalPaths.Comparer.Equals(anchor.Path, path))
        {
            UpdateAddress();
            Render();
            return;
        }

        using var work = new CancellationTokenSource();
        var request = new FolderRequest(anchor, path, mode, work);
        navigationRequests.Add(request);
        notice = null;
        FolderColumn? reveal = null;
        try
        {
            bool alreadyListed = listings.TryGetValue(path, out var existing) &&
                existing.Ready.IsCompletedSuccessfully && existing.Ready.Result;
            FolderListing listing = GetListing(path);
            Render();
            if (alreadyListed)
            {
                await Task.Run(() => LocalPaths.RequireOrdinaryPath(path), work.Token);
            }

            bool ready = await listing.Ready.WaitAsync(work.Token);
            if (work.IsCancellationRequested)
            {
                return;
            }
            if (!ready)
            {
                notice = listing.Error ?? "The folder could not be opened.";
                return;
            }

            bool wasActive = anchor is null || navigation.Active == anchor;
            if (anchor is null || mode != FolderOpenMode.Current)
            {
                ColumnNavigation opened = navigation.OpenColumn(path, anchor, activate: wasActive,
                    reuseAdjacent: mode != FolderOpenMode.NewColumn);
                if (wasActive)
                {
                    reveal = GetColumn(opened);
                }
            }
            else
            {
                anchor.Visit(path, move);
            }
            if (wasActive)
            {
                UpdateAddress();
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error))
        {
            if (!work.IsCancellationRequested)
            {
                notice = $"Could not open folder: {error.Message}";
                if (anchor is null || navigation.Active == anchor)
                {
                    UpdateAddress();
                }
            }
        }
        finally
        {
            if (navigationRequests.Remove(request))
            {
                Render();
            }
        }

        if (reveal is not null)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!stopped && navigation.Active == reveal.Navigation)
                {
                    reveal.Panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    if (mode != FolderOpenMode.Current)
                    {
                        reveal.Heading.Focus(FocusState.Programmatic);
                    }
                }
            });
        }
    }

    private bool HasRequest(ColumnNavigation column) => navigationRequests.Any(request => request.Anchor == column);

    private void SetActive(ColumnNavigation column, bool explicitSelection = false)
    {
        if (navigation.Active != column)
        {
            navigation.Activate(column);
            UpdateAddress();
            ScheduleRender(immediate: true);
        }
        if (explicitSelection && GitPanel.Visibility == Visibility.Visible && (gitOverviewMode || selectedGitRoot is not null))
        {
            SelectGitRepository(null, refresh: false);
        }
    }

    private void CloseColumn(FolderColumn column)
    {
        if (IsTransferring || !navigation.Close(column.Navigation))
        {
            return;
        }
        foreach (FolderRequest request in navigationRequests.Where(request => request.Anchor == column.Navigation).ToArray())
        {
            navigationRequests.Remove(request);
            request.Work.Cancel();
        }
        column.CancelExpansions();
        panes.Remove(column.Navigation);
        ColumnStrip.Children.Remove(column.Panel);
        UpdateAddress();
        Render();
    }

    private void UpdateAddress()
    {
        if (navigation.Active is { } column)
        {
            if (!StringComparer.Ordinal.Equals(PathBox.Text, column.Path))
            {
                PathBox.Text = column.Path;
                selectPathOnClick = true;
            }
        }
    }

    private FolderListing GetListing(string path)
    {
        if (!listings.TryGetValue(path, out FolderListing? listing))
        {
            listing = new FolderListing(path, (updated, immediate) =>
            {
                if (!stopped)
                {
                    if (!updated.IsLoading && updated.Error is null)
                    {
                        ReconcileSelection(path, updated.Entries);
                    }
                    ScheduleRender(immediate);
                }
            });
            listings.Add(path, listing);
        }
        return listing;
    }

    private void InvalidateListing(string path)
    {
        if (refreshingListings.Remove(path, out var refresh))
        {
            refresh.Dispose();
        }
        if (listings.Remove(path, out var listing))
        {
            listing.Dispose();
        }
    }

    private void ReconcileSelection(string parent, List<BrowserEntry> entries)
    {
        foreach (string path in navigation.Selected.Append(navigation.FocusedItem).OfType<string>().ToArray())
        {
            if (LocalPaths.Comparer.Equals(parent, Path.GetDirectoryName(path)) &&
                !entries.Exists(entry => LocalPaths.Comparer.Equals(entry.Path, path)))
            {
                navigation.ForgetEntry(path);
            }
        }
    }

    private void Render()
    {
        if (stopped)
        {
            return;
        }

        RefreshClipboard();
        updating = true;
        try
        {
            ColumnNavigation? active = navigation.Active;
            if (searchColumn is not null && (searchColumn != active || !LocalPaths.Comparer.Equals(searchRoot, active?.Path)))
            {
                CloseSearch();
            }
            bool hasColumn = active is not null;
            bool navigatingActive = navigationRequests.Any(request => request.Anchor == active);
            bool hasVisibleColumn = hasColumn || RecycleColumn.Visibility == Visibility.Visible;
            EmptyCard.Visibility = hasVisibleColumn ? Visibility.Collapsed : Visibility.Visible;
            ColumnScroll.Visibility = hasVisibleColumn ? Visibility.Visible : Visibility.Collapsed;
            UpdateRecycleControls();
            BackButton.IsEnabled = !IsTransferring && active?.Back is not null;
            ForwardButton.IsEnabled = !IsTransferring && active?.Forward is not null;
            UpdateHistoryButton(UndoButton, undo, "Undo", "Ctrl+Z");
            UpdateHistoryButton(RedoButton, redo, "Redo", "Ctrl+Y");
            RefreshButton.IsEnabled = !IsTransferring && hasColumn && !navigatingActive;
            NewItemButton.IsEnabled = !IsTransferring && hasColumn && navigationRequests.Count == 0;
            ChooseFolderButton.IsEnabled = !IsTransferring;
            NewColumnButton.IsEnabled = !IsTransferring;
            GitToggle.IsEnabled = !IsTransferring;
            UpdateTerminalControls();
            SearchButton.IsEnabled = hasColumn && !IsTransferring;
            UpdateGitFolder(active?.Path);
            var needed = navigationRequests.Select(request => request.Path).ToHashSet(LocalPaths.Comparer);
            foreach (ColumnNavigation column in navigation.Columns)
            {
                RenderColumn(GetColumn(column), needed);
            }

            foreach (string path in listings.Keys.Where(path => !needed.Contains(path)).ToArray())
            {
                InvalidateListing(path);
            }

            WatchFolders(needed);
            UpdateImagePreview(active);
            bool openingSlowly = navigationRequests.Any(request => listings[request.Path].ShowLoading);
            Status.Text = notice ?? (openingSlowly ? "Opening folder…" : "");
            StatusRow.Visibility = Status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            NoticeDismiss.Visibility = noticeActionable ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            updating = false;
        }
    }

    private void ScheduleRender(bool immediate = false)
    {
        if (stopped || renderQueued)
        {
            return;
        }

        if (immediate)
        {
            renderTimer.Stop();
            renderQueued = DispatcherQueue.TryEnqueue(() =>
            {
                renderQueued = false;
                Render();
            });
        }
        else if (!renderTimer.IsRunning)
        {
            renderTimer.Start();
        }
    }

    internal void ShowNotice(string message, bool actionable = false, bool progress = false)
    {
        SetNotice(message, actionable, progress);
        Render();
    }

    private static string FolderName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    internal static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private enum FolderOpenMode { Current, Adjacent, NewColumn }

    private sealed record FolderRequest(ColumnNavigation? Anchor, string Path, FolderOpenMode Mode, CancellationTokenSource Work);
}
