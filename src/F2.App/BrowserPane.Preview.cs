using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string AutoplaySetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "autoplay.enabled");
    private static readonly string LoopSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "loop.enabled");
    // Play next defaults ON (Alex asked for the feature; autoplay advance
    // used to ride on Autoplay), so unlike the .enabled flags above this
    // file records "on"/"off" explicitly: absent means on.
    private static readonly string PlayNextSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "play-next.txt");

    private static readonly string VolumeSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "volume.txt");
    private static readonly string DockSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "preview-dock.txt");
    private static readonly string ViewerTabsSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "viewer-tabs.json");
    private static readonly string ViewerPositionsSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "viewer-positions.json");
    private bool previewVolumeChanged;

    private readonly DispatcherQueueTimer previewPlaybackTimer;
    private bool updatingPreviewSeek;

    // Per-tab media sessions (0.47): each viewer tab slot owns its
    // player, loop on/region and speed, so switching tabs keeps the
    // background tab playing with its settings intact. Volume, mute,
    // Autoplay and Play next stay global. Loop/speed are still opt-in
    // per file: loading a different file INTO a tab resets that tab's
    // loop and speed; merely switching tabs does not. Loop region
    // handles ride on the seek bar: null means the handle sits at that
    // end of the file, so both null is the whole file. Mute is
    // session-only and never touches the volume slider's level.
    private sealed class ViewerMediaSession(string path)
    {
        public string Path { get; set; } = path;
        public MediaPlayer? Player { get; set; }
        public StorageFile? DragFile { get; set; }
        public bool Audio { get; set; }
        public string Size { get; set; } = "";
        public bool LoopEnabled { get; set; }
        public double? LoopStart { get; set; }
        public double? LoopEnd { get; set; }
        public int SpeedIndex { get; set; }
        public double LastPosition { get; set; }
        public bool Opened { get; set; }
        public bool PlayWhenOpened { get; set; }
        public bool Disposed { get; set; }
        public bool IsPlaying => Player?.PlaybackSession.PlaybackState ==
            MediaPlaybackState.Playing;
        public bool LoopRegionActive => LoopStart is not null || LoopEnd is not null;
    }

    // Parallel to viewerTabs (same index = same slot); null for
    // text/image/PDF/empty tabs and media tabs not loaded yet.
    private readonly List<ViewerMediaSession?> viewerMediaSessions = [];
    // Loop default for a media session created for a tab that already
    // held the file (restored/first shown); loading a different file
    // into a tab resets loop off instead. Kept in the LoopSetting file.
    private bool previewLoopDefault;
    // Set when the active tab's content is being replaced with a
    // different file, so its next media session starts reset.
    private bool resetNextMediaSession;

    private ViewerMediaSession? ActiveMediaSession =>
        activeViewerTabIndex >= 0 && activeViewerTabIndex < viewerMediaSessions.Count
            ? viewerMediaSessions[activeViewerTabIndex] : null;
    private MediaPlayer? previewPlayer => ActiveMediaSession?.Player;
    private double? previewLoopStart
    {
        get => ActiveMediaSession?.LoopStart;
        set { if (ActiveMediaSession is { } session) session.LoopStart = value; }
    }
    private double? previewLoopEnd
    {
        get => ActiveMediaSession?.LoopEnd;
        set { if (ActiveMediaSession is { } session) session.LoopEnd = value; }
    }
    private string? previewLoopHandle;
    private double previewLastPosition
    {
        get => ActiveMediaSession?.LastPosition ?? 0;
        set { if (ActiveMediaSession is { } session) session.LastPosition = value; }
    }
    private static readonly double[] PreviewSpeeds = [1, 1.25, 1.5, 2, 0.5, 0.75];
    private int previewSpeedIndex
    {
        get => ActiveMediaSession?.SpeedIndex ?? 0;
        set { if (ActiveMediaSession is { } session) session.SpeedIndex = value; }
    }
    private bool previewMuted;
    private double PreviewRate => PreviewSpeeds[previewSpeedIndex];
    private bool PreviewLoopRegionActive =>
        ActiveMediaSession?.LoopRegionActive == true;

    private void EnsureViewerMediaSessions()
    {
        while (viewerMediaSessions.Count < viewerTabs.Count)
        {
            viewerMediaSessions.Add(null);
        }
    }

    private bool IsActiveMediaSession(ViewerMediaSession session) =>
        ReferenceEquals(ActiveMediaSession, session);

    /// <summary>Stop and dispose one tab's player. Closing a tab and
    /// replacing a tab's file do this; switching tabs and hiding the
    /// viewer never do.</summary>
    private void DisposeMediaSession(ViewerMediaSession? session)
    {
        if (session is null || session.Disposed)
        {
            return;
        }
        session.Disposed = true;
        if (session.Player is { } player)
        {
            session.Player = null;
            if (IsActiveMediaSession(session))
            {
                PreviewMedia.SetMediaPlayer(null);
            }
            var source = player.Source as MediaSource;
            player.Dispose();
            source?.Dispose();
        }
        UpdateMediaTimer();
        UpdateViewerToggle();
        RefreshViewerTabs();
    }

    private void UpdateMediaTimer()
    {
        if (viewerMediaSessions.Any(session => session?.IsPlaying == true))
        {
            previewPlaybackTimer.Start();
        }
        else
        {
            previewPlaybackTimer.Stop();
        }
    }
    private StorageFile? previewDragFile;
    private CancellationTokenSource? previewWork;
    private string? previewPath;
    // The viewer only closes via its x. Hiding records the dismissed path
    // so re-renders with the same selection do not immediately reopen it;
    // an explicit tap on that file (or selecting a different previewable
    // file) clears the dismissal. Right-click selection changes are
    // suppressed so they never switch or close the viewer.
    private string? previewDismissedPath;
    private bool previewRightClickSuppressed;
    // Hidden via the card x or the toolbar eye: the loaded tab stays
    // loaded (media keeps playing, dot on the eye), it just is not
    // shown. Play-next advance while hidden loads the next file into
    // the active tab without reopening the card; explicit clicks,
    // tab switches and the eye clear this and show it again.
    private bool viewerHidden;
    private bool previewContentLoaded;
    // Which tab slot the card content currently shows. Two tabs can
    // hold the same file with independent media sessions, so path
    // equality alone cannot decide whether a tab switch must reload.
    private int previewLoadedTabIndex = -1;
    private int previewWheelDelta;

    // Viewer tabs are normal tabs (0.52; slot tabs evicted the file a
    // tab was showing on every click, which lost sticky notes).
    // Clicking a previewable file opens it in a new tab beside the
    // active one, or jumps to the tab already holding it. The +
    // button adds a new empty tab (null); clicking a file while that
    // empty tab is active fills it instead, even if another tab holds
    // the file, so duplicates are still possible on purpose. Browsing
    // stays in-tab: wheel cycling, arrow-key selection changes and
    // Play next retitle the active tab instead of opening tabs.
    // Selection-driven updates only act when the selected previewable
    // file actually changes, so renders never yank the viewer off the
    // active tab back to the selection.
    private readonly List<string?> viewerTabs = [];
    // Parallel to viewerTabs: each tab's back/forward history of the
    // files it has shown (Alt+Left/Right). Session-only.
    private readonly List<ViewerTabHistory> viewerTabHistories = [];
    private int activeViewerTabIndex = -1;
    private string? lastSelectedPreviewPath;
    private string viewerTabsSignature = "";
    // A left press on a previewable row, waiting to see whether it
    // becomes a tap (explicit pick: new tab / jump) or a drag (not a
    // pick). Selection changes on press, before the tap, so the
    // selection-driven update defers to the tap for this path instead
    // of loading it into the active tab first.
    private string? explicitPickPath;
    private DateTimeOffset explicitPickAt;

    private void EnsureViewerTabHistories()
    {
        while (viewerTabHistories.Count < viewerTabs.Count)
        {
            string? path = viewerTabs[viewerTabHistories.Count];
            viewerTabHistories.Add(path is null
                ? new ViewerTabHistory() : new ViewerTabHistory(path));
        }
    }

    /// <summary>The press did not become a tap (dragged, canceled):
    /// forget the pick and record the selection as seen, so a later
    /// render does not load the dragged file into the active tab.</summary>
    private void ClearExplicitPick(string[]? draggedSources)
    {
        if (explicitPickPath is { } pick &&
            (draggedSources is null ||
             draggedSources.Any(source => LocalPaths.Comparer.Equals(source, pick))))
        {
            lastSelectedPreviewPath = pick;
            explicitPickPath = null;
        }
    }

    // Drag-to-reorder state for the tab strip. The model is only
    // reordered on release; during the drag the tab+close pair follows
    // the pointer and the other tabs shift to show the drop slot.
    private int dragViewerTabIndex = -1;
    private uint dragViewerTabPointerId;
    private double dragViewerTabStartX;
    private bool viewerTabDragging;
    private bool dragViewerTabEscapeCancelled;
    private bool suppressViewerTabClick;
    private int dragViewerTabInsertIndex = -1;
    private List<(FrameworkElement Tab, FrameworkElement Close, double Left, double Width)> dragViewerTabSlots = [];

    // Remembered caret/scroll per text file, most recent first.
    private IReadOnlyList<ViewerTextPosition> viewerPositions = [];
    private string? textPositionPath;
    private ScrollViewer? previewTextScroll;
    private DispatcherQueueTimer? positionSaveTimer;
    private bool restoringTextPosition;

    // The text page is the inline editor. Dirty buffers are kept per path so
    // wheeling or selecting away and back restores unsaved text; clean
    // documents are dropped and reloaded from disk on the next visit.
    private readonly Dictionary<string, TextDocument> inlineBuffers = new(LocalPaths.Comparer);
    private TextDocument? inlineDocument;
    private bool inlineReadOnly;
    private bool inlineSaving;
    private bool settingInlineText;
    private string? inlineNote;

    // The loaded PDF while it is selected; released when selection moves on.
    // Page flips render one page at a time under their own cancellation so
    // fast wheeling never shows a stale page.
    private PdfDocument? pdfDocument;
    private string pdfSize = "";
    private int pdfPageIndex;
    private int pdfPageCount;
    private double pdfPageAspect = 1;
    // Aspect (width/height) of the shown image, for wheel-zone geometry;
    // 0 when unknown (SVG without raster size, failed load, audio).
    private double previewImageAspect;
    private int pdfWheelDelta;
    private CancellationTokenSource? pdfRenderWork;
    private int pdfRenderGeneration;

    // Preview docking: one card element moved by grid position between the
    // bottom row and a left/right column beside the columns, so inline
    // buffers, media playback, PDF state and focus survive a dock change.
    // Git and terminal stay bottom in every dock.
    private enum PreviewDock { Bottom, Left, Right }
    private PreviewDock previewDock = PreviewDock.Bottom;

    // Viewer pop-out, like the terminal's: the same card element moves
    // into its own window, so tabs, inline buffer/caret, playback and
    // PDF state survive. Not remembered across restarts.
    private Window? previewWindow;
    private bool previewDockHiddenOnClose;
    private bool previewWindowForShutdown;
    private int previewCardChildIndex;
    private bool PreviewPoppedOut => previewWindow is not null;
    private double previewSideWidth = 340;
    private double previewBottomHeight = 248;
    // Media shown on the card: bottom/pop-out minimum height must
    // fit header + a sliver of media + both control rows.
    private bool previewMediaShown;
    private string previewSizeText = "";

    // Play next/previous (and autoplay advance) change the active tab
    // to the target and start it even when Autoplay is off; the path
    // ties the request to that file so switching away cancels it.
    private string? previewPlayWhenOpenedPath;

    /// <summary>Set by MainWindow: is this file open in an editor tab?</summary>
    internal Func<string, bool>? IsOpenInEditorTab { get; set; }

    internal bool HasDirtyInlineBuffers => inlineBuffers.Values.Any(buffer => buffer.IsDirty);

    internal IReadOnlyList<TextDocument> DirtyInlineBuffers =>
        inlineBuffers.Values.Where(buffer => buffer.IsDirty).ToArray();

    internal bool HasDirtyInlineBuffer(string path) =>
        inlineBuffers.TryGetValue(path, out TextDocument? buffer) && buffer.IsDirty;

    internal bool HasDirtyInlineBufferIn(string[] sources) => inlineBuffers.Values.Any(buffer =>
        buffer.IsDirty && sources.Any(source => LocalPaths.Chain(source, buffer.Path).Count > 0));

    internal bool InlinePageFocused =>
        inlineDocument is not null && PreviewText.FocusState != FocusState.Unfocused;

    internal void DiscardInlineBuffer(TextDocument document)
    {
        inlineBuffers.Remove(document.Path);
        if (inlineDocument == document)
        {
            // Reload from disk so the discarded text cannot be saved back.
            inlineDocument = null;
            inlineNote = null;
            if (previewPath is { } path && LocalPaths.Comparer.Equals(path, document.Path))
            {
                LoadImagePreview(path);
            }
            else
            {
                UpdateInlineStatus();
            }
        }
    }

    /// <summary>Reload the text page (e.g. after an editor tab opens/closes
    /// for the shown file, which changes whether the page may edit it).</summary>
    internal void RefreshTextPreview(string? onlyPath = null)
    {
        if (previewPath is { } path && IsTextPreview(path) &&
            (onlyPath is null || LocalPaths.Comparer.Equals(path, onlyPath)))
        {
            LoadImagePreview(path);
        }
    }

    // Media and text share one preview sequence, in folder list order.
    private static bool IsPreviewable(BrowserEntry entry) =>
        !entry.IsFolder && !entry.IsLink && PreviewFiles.IsPreviewable(entry.Name);

    private static bool IsTextPreview(string path) =>
        PreviewFiles.Classify(Path.GetFileName(path)) == PreviewKind.Text;

    /// <summary>Put the caret in the inline editor page for the shown file,
    /// reopening it first if it was hidden with the x (double-click/Enter
    /// is an explicit request to see it).</summary>
    internal void FocusInlinePage(string path)
    {
        // Double-click/Enter is an explicit pick: new tab or jump to
        // the tab holding it (reopening the viewer after the x too),
        // then put the caret in.
        explicitPickPath = null;
        viewerHidden = false;
        previewDismissedPath = null;
        lastSelectedPreviewPath = path;
        OpenViewerTabForPick(path);
        // Explicit double-click/Enter: bring the pop-out forward so the
        // caret lands where Alex is looking. Plain clicks never do this.
        previewWindow?.Activate();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (LocalPaths.Comparer.Equals(previewPath, path) &&
                PreviewTextFrame.Visibility == Visibility.Visible)
            {
                PreviewText.Focus(FocusState.Programmatic);
            }
        });
    }

    /// <summary>An explicit left tap on a previewable file always shows it,
    /// even if it is the file just hidden with the x and selection never
    /// changed (so no selection-driven update would fire).</summary>
    internal void ShowPreviewForTap(string path)
    {
        previewRightClickSuppressed = false;
        explicitPickPath = null;
        viewerHidden = false;
        previewDismissedPath = null;
        lastSelectedPreviewPath = path;
        OpenViewerTabForPick(path);
    }

    /// <summary>An explicit pick (click, double-click, Enter): fill the
    /// active tab when it is an empty + tab, jump to the tab already
    /// holding the file, otherwise open a new tab beside the active
    /// one. Browsing (wheel, arrows, Play next) never lands here; it
    /// changes the file inside the active tab.</summary>
    private void OpenViewerTabForPick(string path)
    {
        EnsureViewerMediaSessions();
        EnsureViewerTabHistories();
        bool activeEmpty = activeViewerTabIndex >= 0 &&
            activeViewerTabIndex < viewerTabs.Count &&
            viewerTabs[activeViewerTabIndex] is null;
        if (activeEmpty || viewerTabs.Count == 0)
        {
            ChangeActiveViewerTab(path);
            return;
        }
        if (activeViewerTabIndex >= 0 && activeViewerTabIndex < viewerTabs.Count &&
            LocalPaths.Comparer.Equals(viewerTabs[activeViewerTabIndex], path))
        {
            // Already showing it (possibly in a duplicate tab): stay.
            ActivateViewerTab(activeViewerTabIndex);
            return;
        }
        int existing = ViewerTabs.FindTabIndex(viewerTabs, path);
        if (existing >= 0)
        {
            ActivateViewerTab(existing);
            return;
        }
        int insert = activeViewerTabIndex >= 0 &&
            activeViewerTabIndex < viewerTabs.Count
            ? activeViewerTabIndex + 1 : viewerTabs.Count;
        viewerTabs.Insert(insert, path);
        viewerMediaSessions.Insert(insert, null);
        viewerTabHistories.Insert(insert, new ViewerTabHistory(path));
        activeViewerTabIndex = insert;
        // A new tab loading a file resets loop/speed, like replacing
        // a tab's file; only restored tabs inherit the Loop default.
        resetNextMediaSession = true;
        previewDismissedPath = null;
        lastSelectedPreviewPath = path;
        previewPath = path;
        LoadImagePreview(path);
        SaveViewerTabs();
        RefreshViewerTabs();
    }

    /// <summary>Alt+Left/Right: walk the active tab's own history of
    /// files it has shown (wheel/arrow/Play-next replacements).
    /// Returns false when there is nowhere to go, so the key can fall
    /// through. File undo (Ctrl+Z) is separate and untouched.</summary>
    private bool NavigateViewerHistory(int delta)
    {
        if (activeViewerTabIndex < 0 || activeViewerTabIndex >= viewerTabs.Count ||
            viewerTabs[activeViewerTabIndex] is null)
        {
            return false;
        }
        EnsureViewerTabHistories();
        if (viewerTabHistories[activeViewerTabIndex].Move(delta) is not { } target)
        {
            return false;
        }
        viewerHidden = false;
        previewDismissedPath = null;
        // Record before syncing selection, so the render that
        // selection triggers sees no fresh pick.
        lastSelectedPreviewPath = target;
        foreach (FolderColumn column in panes.Values)
        {
            BrowserRow? row = column.Rows.FirstOrDefault(candidate =>
                LocalPaths.Comparer.Equals(candidate.Entry.Path, target) &&
                IsPreviewable(candidate.Entry));
            if (row is not null)
            {
                SetActive(column.Navigation);
                SelectOnly(column, row);
                navigation.Focus(target);
                column.List.ScrollIntoView(row);
                break;
            }
        }
        ChangeActiveViewerTab(target, recordHistory: false);
        ScheduleRender();
        return true;
    }

    /// <summary>The + button, like the terminal's: a new empty tab,
    /// activated, ready for the next file clicked. Pressing it while the
    /// active tab is already empty does nothing, so empty tabs do not
    /// pile up.</summary>
    private void NewViewerTab(object sender, RoutedEventArgs args)
    {
        if (activeViewerTabIndex >= 0 && activeViewerTabIndex < viewerTabs.Count &&
            viewerTabs[activeViewerTabIndex] is null)
        {
            return;
        }
        viewerTabs.Add(null);
        viewerMediaSessions.Add(null);
        viewerTabHistories.Add(new ViewerTabHistory());
        ActivateViewerTab(viewerTabs.Count - 1);
    }

    private void ActivateViewerTab(int index)
    {
        if (index < 0 || index >= viewerTabs.Count)
        {
            return;
        }
        viewerHidden = false;
        previewDismissedPath = null;
        activeViewerTabIndex = index;
        string? path = viewerTabs[index];
        if (!LocalPaths.Comparer.Equals(previewPath, path) || !previewContentLoaded ||
            previewLoadedTabIndex != index)
        {
            previewPath = path;
            LoadImagePreview(path, emptyTab: path is null);
        }
        else if (PreviewCard.Visibility != Visibility.Visible && !PreviewPoppedOut)
        {
            // Same tab still loaded from before the hide: show it as-is
            // so playing media and caret/scroll carry on untouched.
            PreviewCard.Visibility = Visibility.Visible;
            ApplyPreviewDock();
        }
        SaveViewerTabs();
        RefreshViewerTabs();
    }

    /// <summary>Load a file into the active tab, retitling it: browsing
    /// (arrow-key selection, wheel cycling, Play next) and filling an
    /// empty + tab land here. Explicit picks go through
    /// OpenViewerTabForPick instead. With no tab yet, one is created.
    /// Every in-tab change pushes the tab's back/forward history,
    /// except history navigation itself.</summary>
    private void ChangeActiveViewerTab(string path, bool recordHistory = true)
    {
        EnsureViewerTabHistories();
        if (activeViewerTabIndex < 0 || activeViewerTabIndex >= viewerTabs.Count)
        {
            viewerTabs.Add(path);
            viewerMediaSessions.Add(null);
            viewerTabHistories.Add(new ViewerTabHistory(path));
            activeViewerTabIndex = viewerTabs.Count - 1;
            resetNextMediaSession = false;
        }
        else
        {
            string? previous = viewerTabs[activeViewerTabIndex];
            if (!LocalPaths.Comparer.Equals(previous, path))
            {
                // A different file into this tab replaces its media
                // session (stopping that tab's playback) and resets
                // loop/speed; other tabs keep playing untouched.
                EnsureViewerMediaSessions();
                DisposeMediaSession(viewerMediaSessions[activeViewerTabIndex]);
                viewerMediaSessions[activeViewerTabIndex] = null;
                resetNextMediaSession = true;
            }
            viewerTabs[activeViewerTabIndex] = path;
            if (recordHistory)
            {
                viewerTabHistories[activeViewerTabIndex].Push(path);
            }
            if (previous is not null &&
                !LocalPaths.Comparer.Equals(previous, path) &&
                HasDirtyInlineBuffer(previous) &&
                !viewerTabs.Any(tab => LocalPaths.Comparer.Equals(tab, previous)))
            {
                ShowNotice(
                    $"Unsaved changes to {Path.GetFileName(previous)} are kept. Select the file again to save them.");
            }
        }
        previewDismissedPath = null;
        lastSelectedPreviewPath = path;
        if (!LocalPaths.Comparer.Equals(previewPath, path) || !previewContentLoaded ||
            previewLoadedTabIndex != activeViewerTabIndex)
        {
            previewPath = path;
            LoadImagePreview(path);
        }
        else if (!viewerHidden && PreviewCard.Visibility != Visibility.Visible &&
            !PreviewPoppedOut)
        {
            PreviewCard.Visibility = Visibility.Visible;
            ApplyPreviewDock();
        }
        SaveViewerTabs();
        RefreshViewerTabs();
    }

    private MenuFlyout ViewerTabMenu(int index)
    {
        var menu = new MenuFlyout();
        var close = new MenuFlyoutItem { Text = "Close" };
        close.Click += (_, _) => CloseViewerTab(index);
        menu.Items.Add(close);
        var closeOthers = new MenuFlyoutItem
        {
            Text = "Close others", IsEnabled = viewerTabs.Count > 1,
        };
        closeOthers.Click += (_, _) => CloseOtherViewerTabs(index);
        menu.Items.Add(closeOthers);
        menu.Items.Add(new MenuFlyoutSeparator());
        var pop = new MenuFlyoutItem
        {
            Text = PreviewPoppedOut ? "Dock" : "Pop out",
        };
        pop.Click += (_, _) =>
        {
            ActivateViewerTab(index);
            TogglePreviewPopOut(pop, new RoutedEventArgs());
        };
        menu.Items.Add(pop);
        return menu;
    }

    private void CloseOtherViewerTabs(int keep)
    {
        if (keep < 0 || keep >= viewerTabs.Count || viewerTabs.Count <= 1)
        {
            return;
        }
        bool wasActive = keep == activeViewerTabIndex;
        EnsureViewerMediaSessions();
        var removedDirty = new List<string>();
        for (int i = 0; i < viewerTabs.Count; i++)
        {
            if (i == keep) continue;
            DisposeMediaSession(viewerMediaSessions[i]);
            if (viewerTabs[i] is { } path && HasDirtyInlineBuffer(path) &&
                !LocalPaths.Comparer.Equals(path, viewerTabs[keep]))
            {
                removedDirty.Add(path);
            }
        }
        string? keptPath = viewerTabs[keep];
        var keptSession = viewerMediaSessions[keep];
        EnsureViewerTabHistories();
        var keptHistory = viewerTabHistories[keep];
        viewerTabs.Clear();
        viewerTabs.Add(keptPath);
        viewerMediaSessions.Clear();
        viewerMediaSessions.Add(keptSession);
        viewerTabHistories.Clear();
        viewerTabHistories.Add(keptHistory);
        activeViewerTabIndex = 0;
        if (removedDirty.Count > 0)
        {
            ShowNotice(removedDirty.Count == 1
                ? $"Unsaved changes to {Path.GetFileName(removedDirty[0])} are kept. Select the file again to save them."
                : $"Unsaved changes to {removedDirty.Count} files are kept. Select a file again to save them.");
        }
        if (wasActive)
        {
            // Kept tab was already showing; its session and caret
            // carry on untouched.
            previewLoadedTabIndex = 0;
            SaveViewerTabs();
            RefreshViewerTabs();
        }
        else
        {
            ActivateViewerTab(0);
        }
    }

    private void CloseViewerTab(int index)
    {
        if (index < 0 || index >= viewerTabs.Count)
        {
            return;
        }
        string? path = viewerTabs[index];
        bool wasActive = index == activeViewerTabIndex;
        // Closing a tab stops its media; other tabs keep playing.
        EnsureViewerMediaSessions();
        EnsureViewerTabHistories();
        DisposeMediaSession(viewerMediaSessions[index]);
        viewerMediaSessions.RemoveAt(index);
        viewerTabHistories.RemoveAt(index);
        viewerTabs.RemoveAt(index);
        if (path is not null && HasDirtyInlineBuffer(path) &&
            !viewerTabs.Any(tab => LocalPaths.Comparer.Equals(tab, path)))
        {
            ShowNotice(
                $"Unsaved changes to {Path.GetFileName(path)} are kept. Select the file again to save them.");
        }
        if (viewerTabs.Count == 0)
        {
            // Closing the last tab hides the viewer. lastSelectedPreviewPath
            // stays, so renders do not immediately reopen the same file;
            // tapping it (or selecting another) creates a fresh tab.
            activeViewerTabIndex = -1;
            previewPath = null;
            previewDismissedPath = null;
            LoadImagePreview(null);
            SaveViewerTabs();
            RefreshViewerTabs();
            return;
        }
        if (wasActive)
        {
            // Neighbor: the tab that slid into this slot, else the left one.
            ActivateViewerTab(Math.Min(index, viewerTabs.Count - 1));
            return;
        }
        if (index < activeViewerTabIndex)
        {
            activeViewerTabIndex--;
        }
        previewLoadedTabIndex = activeViewerTabIndex;
        SaveViewerTabs();
        RefreshViewerTabs();
    }

    /// <summary>Rebuilds the tab bar; skipped when nothing it shows changed
    /// (it is called on every inline-status update, i.e. every keystroke).</summary>
    private void RefreshViewerTabs()
    {
        if (viewerTabDragging)
        {
            // Rebuilding mid-drag would drop pointer capture; the drag
            // end invalidates the signature and refreshes.
            return;
        }
        EnsureViewerMediaSessions();
        string signature = string.Join("\n", viewerTabs.Select((tab, i) =>
                (tab ?? "") + (tab is not null && HasDirtyInlineBuffer(tab) ? " *" : "") +
                (viewerMediaSessions[i]?.IsPlaying == true ? " >" : ""))) +
            $"|active={activeViewerTabIndex}|size={previewSizeText}";
        if (signature == viewerTabsSignature)
        {
            return;
        }
        viewerTabsSignature = signature;

        PreviewTabs.Children.Clear();
        for (int i = 0; i < viewerTabs.Count; i++)
        {
            int index = i;
            string? path = viewerTabs[i];
            var tab = MakeViewerTab(path, active: index == activeViewerTabIndex,
                playing: viewerMediaSessions[index]?.IsPlaying == true);
            tab.Click += (_, _) =>
            {
                if (suppressViewerTabClick)
                {
                    return;
                }
                ActivateViewerTab(index);
            };
            tab.ContextFlyout = ViewerTabMenu(index);
            tab.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
            {
                if (args.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed)
                {
                    args.Handled = true;
                    CloseViewerTab(index);
                    return;
                }
                BeginViewerTabDragCandidate(index, tab, args);
            }), handledEventsToo: true);
            tab.AddHandler(PointerMovedEvent, new PointerEventHandler(
                (_, args) => TrackViewerTabDrag(tab, args)), handledEventsToo: true);
            tab.AddHandler(PointerReleasedEvent, new PointerEventHandler(
                (_, args) => EndViewerTabDrag(tab, args, commit: true, fromRelease: true)), handledEventsToo: true);
            // PointerCanceled / PointerCaptureLost around release must
            // COMMIT, not cancel: the ToggleButton's own pointer capture
            // can be released (capture lost / canceled) before the
            // PointerReleased handler runs, which used to throw the drop
            // away - the tab followed the mouse but snapped back.
            // Escape is the only explicit cancel (flag below). Commit is
            // idempotent: the first finisher clears the drag state, any
            // second event (release + capture lost) no-ops.
            tab.AddHandler(PointerCanceledEvent, new PointerEventHandler(
                (_, args) => EndViewerTabDrag(tab, args, commit: true)), handledEventsToo: true);
            tab.PointerCaptureLost += (_, args) =>
            {
                if (viewerTabDragging && args.Pointer.PointerId == dragViewerTabPointerId &&
                    !dragViewerTabEscapeCancelled)
                {
                    EndViewerTabDrag(tab, args, commit: true);
                }
            };
            tab.KeyDown += (_, args) =>
            {
                if (viewerTabDragging && args.Key == Windows.System.VirtualKey.Escape)
                {
                    args.Handled = true;
                    dragViewerTabEscapeCancelled = true;
                    CancelViewerTabDrag();
                }
            };
            PreviewTabs.Children.Add(tab);
            var close = new Button
            {
                Style = (Style)Resources["ToolbarIcon"],
                Width = 20,
                Content = new FontIcon { Glyph = "\uE711", FontSize = 9 },
            };
            AutomationProperties.SetName(close,
                $"Close tab {(path is null ? "New tab" : Path.GetFileName(path))}");
            ToolTipService.SetToolTip(close, "Close tab");
            close.Click += (_, _) => CloseViewerTab(index);
            PreviewTabs.Children.Add(close);
        }
    }

    private ToggleButton MakeViewerTab(string? path, bool active, bool playing)
    {
        string name = path is null ? "New tab" : Path.GetFileName(path);
        var label = new TextBlock
        {
            Text = path is not null && HasDirtyInlineBuffer(path) ? $"{name} \u2022" : name,
            FontSize = 12,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Playing dot, so background playback is findable. Collapsed
        // when not playing (the label shifts by the dot when it starts).
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 178, 178)),
            Visibility = playing ? Visibility.Visible : Visibility.Collapsed,
        });
        content.Children.Add(label);
        var tab = new ToggleButton
        {
            Content = content,
            Height = 27,
            MinHeight = 0,
            Padding = new Thickness(7, 0, 7, 0),
            IsChecked = active,
        };
        AutomationProperties.SetName(tab, playing ? $"Tab {name}, playing" : $"Tab {name}");
        // Name is the tab title; type/size (known for the shown file)
        // ride in the tooltip with the full path.
        string detail = path is not null && active && LocalPaths.Comparer.Equals(path, previewPath) &&
                previewSizeText.Length > 0
            ? $"\n{previewSizeText}" : "";
        ToolTipService.SetToolTip(tab,
            path is null ? "New tab \u2014 click a file to open it in this tab"
            : playing ? $"{path}{detail} (playing)" : $"{path}{detail}");
        return tab;
    }

    /// <summary>Records a possible tab drag on left press. A press-release
    /// without moving past the threshold stays a plain click (switch tab);
    /// dragging never switches tabs, even an inactive one.</summary>
    private void BeginViewerTabDragCandidate(int index, ToggleButton tab, PointerRoutedEventArgs args)
    {
        if (viewerTabDragging || viewerTabs.Count < 2 ||
            !args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed)
        {
            return;
        }
        dragViewerTabIndex = index;
        dragViewerTabEscapeCancelled = false;
        dragViewerTabPointerId = args.Pointer.PointerId;
        dragViewerTabStartX = args.GetCurrentPoint(PreviewTabs).Position.X;
        dragViewerTabInsertIndex = index;
        // Snapshot slot geometry (tab + its close button) before any
        // transforms, so insertion math uses the resting layout.
        dragViewerTabSlots = [];
        for (int i = 0; i + 1 < PreviewTabs.Children.Count; i += 2)
        {
            var slotTab = (FrameworkElement)PreviewTabs.Children[i];
            var slotClose = (FrameworkElement)PreviewTabs.Children[i + 1];
            double left = slotTab.TransformToVisual(PreviewTabs)
                .TransformPoint(new Windows.Foundation.Point(0, 0)).X;
            double closeLeft = slotClose.TransformToVisual(PreviewTabs)
                .TransformPoint(new Windows.Foundation.Point(0, 0)).X;
            dragViewerTabSlots.Add((slotTab, slotClose, left,
                closeLeft + slotClose.ActualWidth - left));
        }
        tab.CapturePointer(args.Pointer);
    }

    private void TrackViewerTabDrag(ToggleButton tab, PointerRoutedEventArgs args)
    {
        if (dragViewerTabIndex < 0 || args.Pointer.PointerId != dragViewerTabPointerId ||
            !args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed)
        {
            return;
        }
        double pointerX = args.GetCurrentPoint(PreviewTabs).Position.X;
        double delta = pointerX - dragViewerTabStartX;
        if (!viewerTabDragging)
        {
            if (Math.Abs(delta) < 6)
            {
                return;
            }
            viewerTabDragging = true;
            suppressViewerTabClick = true;
            var (dragTab, dragClose, _, _) = dragViewerTabSlots[dragViewerTabIndex];
            dragTab.Opacity = 0.85;
            dragClose.Opacity = 0.85;
            Canvas.SetZIndex(dragTab, 1);
            Canvas.SetZIndex(dragClose, 1);
        }
        args.Handled = true;
        AutoScrollViewerTabStrip(args);

        var dragged = dragViewerTabSlots[dragViewerTabIndex];
        double stripRight = dragViewerTabSlots[^1].Left + dragViewerTabSlots[^1].Width;
        double clamped = Math.Clamp(delta, -dragged.Left,
            stripRight - dragged.Width - dragged.Left);
        SetViewerTabSlotOffset(dragged, clamped);

        int insert = ComputeViewerTabInsertIndex(clamped);
        dragViewerTabInsertIndex = insert;
        double cursor = 0;
        for (int position = 0; position < dragViewerTabSlots.Count; position++)
        {
            if (position == insert)
            {
                cursor += dragged.Width + 4;
            }
            int slotIndex = position < dragViewerTabIndex ? position : position + 1;
            if (slotIndex >= dragViewerTabSlots.Count)
            {
                break;
            }
            var slot = dragViewerTabSlots[slotIndex];
            SetViewerTabSlotOffset(slot, cursor - slot.Left);
            cursor += slot.Width + 4;
        }
    }

    /// <summary>Insertion slot for the dragged tab at a clamped offset:
    /// how many other tabs' centers sit left of the dragged tab's center.
    /// Traced: first->last counts every other center (insert = last),
    /// last->first counts none (insert = 0), middle past a neighbor's
    /// center swaps with that neighbor either direction.</summary>
    private int ComputeViewerTabInsertIndex(double clampedDelta)
    {
        var dragged = dragViewerTabSlots[dragViewerTabIndex];
        double draggedCenter = dragged.Left + clampedDelta + dragged.Width / 2;
        int insert = 0;
        for (int i = 0; i < dragViewerTabSlots.Count; i++)
        {
            if (i != dragViewerTabIndex &&
                dragViewerTabSlots[i].Left + dragViewerTabSlots[i].Width / 2 < draggedCenter)
            {
                insert++;
            }
        }
        return insert;
    }

    private static void SetViewerTabSlotOffset(
        (FrameworkElement Tab, FrameworkElement Close, double Left, double Width) slot,
        double offset)
    {
        slot.Tab.RenderTransform = new TranslateTransform { X = offset };
        slot.Close.RenderTransform = new TranslateTransform { X = offset };
    }

    private void AutoScrollViewerTabStrip(PointerRoutedEventArgs args)
    {
        // Nudge the strip when dragging near its visible edges. Only on
        // pointer movement; holding still at the edge does not keep
        // scrolling.
        DependencyObject? parent = VisualTreeHelper.GetParent(PreviewTabs);
        while (parent is not null and not ScrollViewer)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }
        if (parent is not ScrollViewer strip || strip.ScrollableWidth <= 0)
        {
            return;
        }
        double x = args.GetCurrentPoint(strip).Position.X;
        if (x < 24)
        {
            strip.ChangeView(Math.Max(0, strip.HorizontalOffset - 12), null, null, true);
        }
        else if (x > strip.ActualWidth - 24)
        {
            strip.ChangeView(Math.Min(strip.ScrollableWidth,
                strip.HorizontalOffset + 12), null, null, true);
        }
    }

    private void EndViewerTabDrag(ToggleButton tab, PointerRoutedEventArgs args, bool commit,
        bool fromRelease = false)
    {
        if (dragViewerTabIndex < 0 || args.Pointer.PointerId != dragViewerTabPointerId)
        {
            return;
        }
        if (!viewerTabDragging)
        {
            // Plain click: let the Click handler switch tabs.
            dragViewerTabIndex = -1;
            dragViewerTabSlots = [];
            return;
        }
        int from = dragViewerTabIndex;
        // On a real release, recompute from the release position in
        // case the final move was not delivered. Cancel/capture-lost
        // positions are not trustworthy, so those commit the last
        // tracked insertion slot.
        int insert = dragViewerTabInsertIndex;
        if (fromRelease)
        {
            var draggedSlot = dragViewerTabSlots[from];
            double stripRight = dragViewerTabSlots[^1].Left + dragViewerTabSlots[^1].Width;
            double delta = args.GetCurrentPoint(PreviewTabs).Position.X - dragViewerTabStartX;
            double clamped = Math.Clamp(delta, -draggedSlot.Left,
                stripRight - draggedSlot.Width - draggedSlot.Left);
            insert = ComputeViewerTabInsertIndex(clamped);
        }
        commit = commit && !dragViewerTabEscapeCancelled;
        ClearViewerTabDragVisuals();
        if (commit && insert >= 0 && insert != from)
        {
            string? moved = viewerTabs[from];
            viewerTabs.RemoveAt(from);
            viewerTabs.Insert(insert, moved);
            EnsureViewerMediaSessions();
            ViewerMediaSession? movedSession = viewerMediaSessions[from];
            viewerMediaSessions.RemoveAt(from);
            viewerMediaSessions.Insert(insert, movedSession);
            EnsureViewerTabHistories();
            ViewerTabHistory movedHistory = viewerTabHistories[from];
            viewerTabHistories.RemoveAt(from);
            viewerTabHistories.Insert(insert, movedHistory);
            if (activeViewerTabIndex == from)
            {
                activeViewerTabIndex = insert;
            }
            else if (from < activeViewerTabIndex && insert >= activeViewerTabIndex)
            {
                activeViewerTabIndex--;
            }
            else if (from > activeViewerTabIndex && insert <= activeViewerTabIndex)
            {
                activeViewerTabIndex++;
            }
            previewLoadedTabIndex = activeViewerTabIndex;
            SaveViewerTabs();
        }
        viewerTabsSignature = "";
        RefreshViewerTabs();
        // Click fires after release; keep it suppressed until it has had
        // its chance, then clear so the next real click works.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,
            () => suppressViewerTabClick = false);
    }

    private void CancelViewerTabDrag()
    {
        if (!viewerTabDragging)
        {
            dragViewerTabIndex = -1;
            dragViewerTabSlots = [];
            return;
        }
        ClearViewerTabDragVisuals();
        viewerTabsSignature = "";
        RefreshViewerTabs();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,
            () => suppressViewerTabClick = false);
    }

    private void ClearViewerTabDragVisuals()
    {
        foreach (var slot in dragViewerTabSlots)
        {
            slot.Tab.RenderTransform = null;
            slot.Close.RenderTransform = null;
            slot.Tab.Opacity = 1;
            slot.Close.Opacity = 1;
            Canvas.SetZIndex(slot.Tab, 0);
            Canvas.SetZIndex(slot.Close, 0);
        }
        viewerTabDragging = false;
        dragViewerTabIndex = -1;
        dragViewerTabInsertIndex = -1;
        dragViewerTabSlots = [];
    }

    private void LoadViewerTabs()
    {
        try
        {
            // Tabs are restored as a list only; the viewer does not open on
            // launch just because tabs exist. Missing files drop out;
            // duplicates stay (tabs are slots). The active index follows
            // its exact tab, or the neighbor that slid into its place.
            ViewerTabState state = ViewerTabs.DeserializeTabs(
                File.ReadAllText(ViewerTabsSetting));
            int mappedActive = -1;
            int keptBeforeActive = 0;
            for (int i = 0; i < state.Paths.Count; i++)
            {
                if (!File.Exists(state.Paths[i]))
                {
                    continue;
                }
                if (i < state.ActiveIndex)
                {
                    keptBeforeActive++;
                }
                else if (i == state.ActiveIndex)
                {
                    mappedActive = viewerTabs.Count;
                }
                viewerTabs.Add(state.Paths[i]);
                viewerMediaSessions.Add(null);
                viewerTabHistories.Add(new ViewerTabHistory(state.Paths[i]));
            }
            activeViewerTabIndex = mappedActive >= 0 ? mappedActive
                : Math.Clamp(keptBeforeActive, -1, viewerTabs.Count - 1);
            if (viewerTabs.Count > 0 && activeViewerTabIndex < 0)
            {
                activeViewerTabIndex = 0;
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Missing or unreadable setting: no tabs.
        }
    }

    private void SaveViewerTabs()
    {
        // Empty tabs are session-only. If the active tab is empty, the
        // remembered active falls back to the last non-empty tab before
        // it, else the first non-empty tab.
        var paths = new List<string>();
        int active = -1;
        for (int i = 0; i < viewerTabs.Count; i++)
        {
            if (viewerTabs[i] is not { } path)
            {
                continue;
            }
            if (i <= activeViewerTabIndex)
            {
                active = paths.Count;
            }
            paths.Add(path);
        }
        if (active < 0 && paths.Count > 0)
        {
            active = 0;
        }
        SaveViewerSetting(ViewerTabsSetting,
            ViewerTabs.SerializeTabs(paths, active),
            "Could not remember the viewer tabs. They apply to this session only.");
    }

    private void LoadViewerPositions()
    {
        try
        {
            viewerPositions = ViewerTabs.DeserializePositions(
                File.ReadAllText(ViewerPositionsSetting));
        }
        catch (Exception error) when (IsFileError(error))
        {
            viewerPositions = [];
        }
    }

    private void SaveViewerPositions() =>
        SaveViewerSetting(ViewerPositionsSetting,
            ViewerTabs.SerializePositions(viewerPositions), notice: null);

    private void SaveViewerSetting(string settingPath, string content, string? notice)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingPath)!);
            File.WriteAllText(settingPath, content);
        }
        catch (Exception error) when (IsFileError(error))
        {
            if (notice is not null)
            {
                ShowNotice(notice);
            }
        }
    }

    private void SchedulePositionSave()
    {
        positionSaveTimer?.Stop();
        positionSaveTimer?.Start();
    }

    /// <summary>Records caret + scroll for the text file currently on the
    /// page. Called before any load replaces it, so switching tabs,
    /// browsing away and hiding all keep the place.</summary>
    private void CaptureTextPosition(bool save)
    {
        if (textPositionPath is not { } path ||
            PreviewTextFrame.Visibility != Visibility.Visible)
        {
            return;
        }
        double scroll = FindPreviewTextScroll()?.VerticalOffset ??
            viewerPositions.FirstOrDefault(position =>
                LocalPaths.Comparer.Equals(position.Path, path))?.Scroll ?? 0;
        viewerPositions = ViewerTabs.UpsertPosition(viewerPositions,
            new ViewerTextPosition(path, PreviewText.SelectionStart, scroll));
        if (save)
        {
            positionSaveTimer?.Stop();
            SaveViewerPositions();
        }
    }

    private void RestoreTextPosition(string path)
    {
        ViewerTextPosition? position = viewerPositions.FirstOrDefault(candidate =>
            LocalPaths.Comparer.Equals(candidate.Path, path));
        if (position is null)
        {
            return;
        }
        restoringTextPosition = true;
        try
        {
            PreviewText.SelectionStart =
                Math.Clamp(position.Caret, 0, PreviewText.Text.Length);
            PreviewText.SelectionLength = 0;
        }
        finally
        {
            restoringTextPosition = false;
        }
        // Scroll after layout settles; if the inner scroller cannot be
        // found yet, the restored caret is the fallback.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (LocalPaths.Comparer.Equals(textPositionPath, path) &&
                PreviewTextFrame.Visibility == Visibility.Visible)
            {
                FindPreviewTextScroll()?.ChangeView(
                    null, position.Scroll, null, disableAnimation: true);
            }
        });
    }

    private ScrollViewer? FindPreviewTextScroll()
    {
        if (previewTextScroll is not null)
        {
            return previewTextScroll;
        }
        previewTextScroll = FindDescendant<ScrollViewer>(PreviewText);
        if (previewTextScroll is not null)
        {
            // Scrolling without moving the caret still counts as moving.
            previewTextScroll.ViewChanged += (_, _) =>
            {
                if (!restoringTextPosition && textPositionPath is not null)
                {
                    CaptureTextPosition(save: false);
                    SchedulePositionSave();
                }
            };
        }
        return previewTextScroll;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }
            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    internal void InitPreview()
    {
        // handledEventsToo so the card sees wheel events even when a child
        // (volume slider, text box) marked them handled; BrowseMediaWithWheel
        // decides: over the text it scrolls the text, on the black side
        // strips and details it cycles files like media.
        PreviewCard.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler(BrowseMediaWithWheel), handledEventsToo: true);
        // Tab strips have no visible scrollbar (it sat in the way); the
        // mouse wheel scrolls them sideways instead. Terminal strip too,
        // for consistency.
        PreviewTabStrip.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler(ScrollTabStripWithWheel), handledEventsToo: true);
        TerminalTabStrip.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler(ScrollTabStripWithWheel), handledEventsToo: true);
        PreviewText.TextChanged += PreviewTextChanged;
        PreviewText.SelectionChanged += (_, _) =>
        {
            if (settingInlineText || restoringTextPosition || textPositionPath is null)
            {
                return;
            }
            CaptureTextPosition(save: false);
            SchedulePositionSave();
        };
        positionSaveTimer = DispatcherQueue.CreateTimer();
        positionSaveTimer.Interval = TimeSpan.FromMilliseconds(800);
        positionSaveTimer.IsRepeating = false;
        positionSaveTimer.Tick += (_, _) => SaveViewerPositions();
        previewLoopDefault = PreviewLoop.IsChecked == true;
        LoadViewerTabs();
        LoadViewerPositions();
        RefreshViewerTabs();
        // PageUp/PageDown flip PDF pages only while focus is inside the
        // card (e.g. on the page buttons); columns/editor keep their keys.
        PreviewCard.KeyDown += PreviewCardKeyDown;
        PreviewCard.SizeChanged += (_, _) => LayoutPreviewActionRow();
        LoadPreviewDock();
        ApplyPreviewDock();
    }

    private void LoadPreviewDock()
    {
        try
        {
            // "right|340|170"; anything unparsable keeps the bottom default.
            string[] parts = File.ReadAllText(DockSetting).Trim().Split('|');
            previewDock = parts[0] switch
            {
                "left" => PreviewDock.Left,
                "right" => PreviewDock.Right,
                _ => PreviewDock.Bottom,
            };
            if (parts.Length > 1 && double.TryParse(parts[1],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double width))
            {
                previewSideWidth = Math.Clamp(width, 280, 900);
            }
            if (parts.Length > 2 && double.TryParse(parts[2],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double height))
            {
                previewBottomHeight = Math.Clamp(height, 90, 900);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Missing or unreadable setting: bottom dock, default sizes.
        }
    }

    private void SavePreviewDock()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DockSetting)!);
            string dock = previewDock switch
            {
                PreviewDock.Left => "left",
                PreviewDock.Right => "right",
                _ => "bottom",
            };
            File.WriteAllText(DockSetting, string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{dock}|{previewSideWidth:0}|{previewBottomHeight:0}"));
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("Could not remember the preview dock. It applies to this session only.");
        }
    }

    private void DockPreviewBottom(object sender, RoutedEventArgs args) =>
        SetPreviewDock(PreviewDock.Bottom);

    private void DockPreviewLeft(object sender, RoutedEventArgs args) =>
        SetPreviewDock(PreviewDock.Left);

    private void DockPreviewRight(object sender, RoutedEventArgs args) =>
        SetPreviewDock(PreviewDock.Right);

    private void SetPreviewDock(PreviewDock dock)
    {
        if (PreviewPoppedOut)
        {
            return;
        }
        previewDock = dock;
        ApplyPreviewDock();
        SavePreviewDock();
    }

    private void ApplyPreviewDock()
    {
        bool popped = PreviewPoppedOut;
        bool side = !popped && previewDock != PreviewDock.Bottom;
        bool visible = !popped && PreviewCard.Visibility == Visibility.Visible;
        PreviewDockButton.IsEnabled = !popped;
        string popOutTip = popped ? "Dock viewer back" : "Pop out viewer";
        ToolTipService.SetToolTip(PreviewPopOut, popOutTip);
        AutomationProperties.SetName(PreviewPopOut, popOutTip);

        PreviewDockBottom.IsChecked = previewDock == PreviewDock.Bottom;
        PreviewDockLeft.IsChecked = previewDock == PreviewDock.Left;
        PreviewDockRight.IsChecked = previewDock == PreviewDock.Right;
        // Dock glyph: accent bar on the docked edge of the little panel icon.
        bool dockSide = previewDock != PreviewDock.Bottom;
        PreviewDockGlyph.Width = dockSide ? 4 : double.NaN;
        PreviewDockGlyph.Height = dockSide ? double.NaN : 4;
        PreviewDockGlyph.HorizontalAlignment = previewDock switch
        {
            PreviewDock.Left => HorizontalAlignment.Left,
            PreviewDock.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Stretch,
        };
        PreviewDockGlyph.VerticalAlignment = dockSide
            ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;

        // Keep some room for the columns even if a remembered width no
        // longer fits the window; the stored width itself is untouched.
        double sideWidth = BrowserLayout.ActualWidth > 0
            ? Math.Min(previewSideWidth, Math.Max(280, BrowserLayout.ActualWidth - 320))
            : previewSideWidth;
        PreviewLeftColumn.Width = new GridLength(
            previewDock == PreviewDock.Left && visible ? sideWidth : 0);
        PreviewRightColumn.Width = new GridLength(
            previewDock == PreviewDock.Right && visible ? sideWidth : 0);

        // The card itself is single-column in every dock (media over
        // control rows); only its placement in the browser grid and
        // its remembered size change with the dock.
        if (!side)
        {
            if (!popped)
            {
                Grid.SetRow(PreviewCard, 2);
                Grid.SetColumn(PreviewCard, 0);
                Grid.SetColumnSpan(PreviewCard, 3);
                PreviewCard.Width = double.NaN;
                PreviewCard.Height = previewBottomHeight;
                PreviewCard.Margin = new Thickness(0, 4, 0, 0);
            }
            PreviewCard.MinHeight = previewMediaShown ? 158 : 0;
        }
        else
        {
            Grid.SetRow(PreviewCard, 1);
            Grid.SetColumn(PreviewCard, previewDock == PreviewDock.Left ? 0 : 2);
            Grid.SetColumnSpan(PreviewCard, 1);
            PreviewCard.Width = sideWidth;
            PreviewCard.Height = double.NaN;
            PreviewCard.MinHeight = 0;
            PreviewCard.Margin = previewDock == PreviewDock.Left
                ? new Thickness(0, 0, 4, 0) : new Thickness(4, 0, 0, 0);
        }
        UpdatePreviewResizeThumbs();
        UpdateViewerToggle();
    }

    /// <summary>Eye toggle state, centralized here and in the playback
    /// updates: checked while the viewer is shown or popped out, dot
    /// while media plays with the viewer hidden. Setting IsChecked in
    /// code does not fire Click, so there is no feedback loop.</summary>
    private void UpdateViewerToggle()
    {
        bool open = PreviewPoppedOut ||
            PreviewCard.Visibility == Visibility.Visible;
        ViewerToggle.IsChecked = open;
        bool playing = viewerMediaSessions.Any(
            session => session?.IsPlaying == true);
        ViewerPlayingDot.Opacity = !open && playing ? 1 : 0;
        string tip = PreviewPoppedOut ? "Viewer (popped out)"
            : open ? "Hide viewer" : "Viewer";
        ToolTipService.SetToolTip(ViewerToggle, tip);
    }

    private void UpdatePreviewResizeThumbs()
    {
        bool visible = !PreviewPoppedOut &&
            PreviewCard.Visibility == Visibility.Visible;
        PreviewResizeThumb.Visibility = visible && previewDock == PreviewDock.Bottom
            ? Visibility.Visible : Visibility.Collapsed;
        bool side = visible && previewDock != PreviewDock.Bottom;
        PreviewSideResizeThumb.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        if (side)
        {
            // Thumb sits on the card's inner edge, overlapping it slightly.
            Grid.SetColumn(PreviewSideResizeThumb, previewDock == PreviewDock.Left ? 0 : 2);
            PreviewSideResizeThumb.HorizontalAlignment = previewDock == PreviewDock.Left
                ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            PreviewSideResizeThumb.Margin = previewDock == PreviewDock.Left
                ? new Thickness(0, 0, -9, 0) : new Thickness(-9, 0, 0, 0);
        }
    }

    private void ResizePreviewSidePanel(object sender, DragDeltaEventArgs args)
    {
        double change = previewDock == PreviewDock.Left
            ? args.HorizontalChange : -args.HorizontalChange;
        double maximum = Math.Max(280, BrowserLayout.ActualWidth - 320);
        previewSideWidth = Math.Clamp(previewSideWidth + change, 280, maximum);
        ApplyPreviewDock();
    }

    private void PreviewResizeCompleted(object sender, DragCompletedEventArgs args)
    {
        if (previewDock == PreviewDock.Bottom && !double.IsNaN(PreviewCard.Height))
        {
            previewBottomHeight = PreviewCard.Height;
        }
        SavePreviewDock();
    }

    // Card-scoped keys: this only fires while focus is inside the card,
    // so columns, the editor, search and the terminal keep their keys.
    // The text page never coexists with a player, so I/O and arrows here
    // cannot eat typing.
    private async void PreviewCardKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // Alt+Left/Right walks the active tab's file history. The text
        // page keeps Alt+arrows for word jumps while typing.
        if (args.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right &&
            ModifierDown(Windows.System.VirtualKey.Menu) &&
            !IsWithin(args.OriginalSource, PreviewText))
        {
            NavigateViewerHistory(args.Key == Windows.System.VirtualKey.Left ? -1 : 1);
            args.Handled = true;
            return;
        }
        // Ctrl+S from inside the card saves the inline page even when
        // focus is on a tab or button rather than the page itself (the
        // main-window accelerator only routes to the page when it has
        // focus). Both firing is a no-op once the buffer is clean.
        if (args.Key == Windows.System.VirtualKey.S &&
            InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) &&
            inlineDocument is not null)
        {
            args.Handled = true;
            await SaveInlinePageAsync();
            return;
        }
        if (pdfDocument is not null)
        {
            if (args.Key == Windows.System.VirtualKey.PageDown)
            {
                args.Handled = true;
                FlipPdfPage(1);
            }
            else if (args.Key == Windows.System.VirtualKey.PageUp)
            {
                args.Handled = true;
                FlipPdfPage(-1);
            }
            return;
        }
        if (previewPlayer is null || PreviewDuration() <= 0)
        {
            return;
        }
        switch (args.Key)
        {
            case Windows.System.VirtualKey.I:
                args.Handled = true;
                SetLoopHandle("start", previewPlayer.PlaybackSession.Position.TotalSeconds);
                break;
            case Windows.System.VirtualKey.O:
                args.Handled = true;
                SetLoopHandle("end", previewPlayer.PlaybackSession.Position.TotalSeconds);
                break;
            case Windows.System.VirtualKey.Left:
            case Windows.System.VirtualKey.Right:
                // A focused slider keeps its own arrow behavior.
                if (IsWithin(args.OriginalSource, PreviewSeek) ||
                    IsWithin(args.OriginalSource, PreviewVolume))
                {
                    return;
                }
                args.Handled = true;
                SkipPreview(args.Key == Windows.System.VirtualKey.Left ? -5 : 5);
                break;
        }
    }

    private void PreviewTextChanged(object sender, TextChangedEventArgs args)
    {
        if (settingInlineText || inlineDocument is not { } document ||
            !LocalPaths.Comparer.Equals(document.Path, previewPath))
        {
            return;
        }
        document.Edit(PreviewText.Text);
        if (document.IsDirty)
        {
            inlineBuffers[document.Path] = document;
        }
        else
        {
            inlineBuffers.Remove(document.Path);
        }
        inlineNote = null;
        UpdateInlineStatus();
    }

    private void UpdateInlineStatus()
    {
        bool dirty = inlineDocument?.IsDirty == true;
        PreviewSave.Visibility = inlineDocument is not null ? Visibility.Visible : Visibility.Collapsed;
        PreviewSave.IsEnabled = dirty && !inlineSaving;
        PreviewStatus.Text = inlineNote ?? (dirty ? "Unsaved changes" : "");
        // Dirty dot lives on the tab title now (RefreshViewerTabs).
        RefreshViewerTabs();
    }

    private async void SavePreviewClicked(object sender, RoutedEventArgs args) =>
        await SaveInlinePageAsync();

    internal async Task<bool> SaveInlinePageAsync() =>
        inlineDocument is { } document && await SaveInlineBufferAsync(document);

    internal async Task<bool> SaveInlineBufferAsync(TextDocument document)
    {
        if (!document.IsDirty)
        {
            return true;
        }
        if (inlineSaving)
        {
            return false;
        }
        inlineSaving = true;
        bool shown = inlineDocument == document;
        if (shown)
        {
            PreviewText.IsReadOnly = true;
            inlineNote = "Saving\u2026";
            UpdateInlineStatus();
        }
        try
        {
            await Task.Run(document.SaveAsync);
            if (!document.IsDirty)
            {
                inlineBuffers.Remove(document.Path);
            }
            if (shown)
            {
                inlineNote = $"Saved {document.Name}";
            }
            RefreshAfterFileChange();
            return true;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            // Keep the dirty buffer; never lose text silently.
            if (shown)
            {
                inlineNote = $"Could not save: {error.Message}";
            }
            ShowNotice($"Could not save {document.Name}. {error.Message}", actionable: true);
            return false;
        }
        finally
        {
            inlineSaving = false;
            if (shown && inlineDocument == document)
            {
                PreviewText.IsReadOnly = inlineReadOnly;
            }
            UpdateInlineStatus();
        }
    }

    private void UpdateImagePreview(ColumnNavigation? active)
    {
        // Right-clicking another file selects it for the context menu but
        // must not switch or close the viewer; the next left press/tap
        // clears the suppression and normal selection updates resume.
        if (previewRightClickSuppressed)
        {
            return;
        }

        string? path = null;
        if (active is not null && navigation.FocusedItem is { } selected && navigation.Selected.Contains(selected) &&
            panes[active].Rows.Any(row => LocalPaths.Comparer.Equals(row.Entry.Path, selected) && IsPreviewable(row.Entry)))
        {
            path = selected;
        }

        // Selecting a folder, a non-previewable file, or nothing leaves the
        // viewer as it is; only its x closes it.
        if (path is null)
        {
            return;
        }
        // A left press on this row is still deciding tap vs drag.
        // Selection already changed, but loading now would retitle the
        // active tab before the tap can open/jump to a tab; defer to
        // the tap (ShowPreviewForTap) or the drag clearing the pick.
        if (explicitPickPath is { } pick)
        {
            if (LocalPaths.Comparer.Equals(pick, path) &&
                DateTimeOffset.UtcNow - explicitPickAt < TimeSpan.FromSeconds(2))
            {
                return;
            }
            // Selection moved on, or the press never resolved: the
            // pick is stale and browsing rules apply again.
            explicitPickPath = null;
        }
        // Only a changed selection loads into the active tab. Re-renders
        // with the same selection must not yank the viewer off the active
        // tab, and the file hidden with the x stays hidden until tapped
        // again or a different previewable file is selected. Ctrl/Shift
        // multi-select never changes tabs; recording the path here keeps
        // a later render (modifier released) from loading it belatedly,
        // while a plain tap on it still loads it explicitly.
        if (LocalPaths.Comparer.Equals(lastSelectedPreviewPath, path))
        {
            return;
        }
        lastSelectedPreviewPath = path;
        if (ModifierDown(Windows.System.VirtualKey.Control) ||
            ModifierDown(Windows.System.VirtualKey.Shift) ||
            LocalPaths.Comparer.Equals(previewDismissedPath, path))
        {
            return;
        }
        viewerHidden = false;
        previewDismissedPath = null;
        ChangeActiveViewerTab(path);
    }

    private async void OpenPreviewDefault(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (stopped || previewDragFile is not { Path: var path })
        {
            return;
        }

        args.Handled = true;
        await OpenDefaultAsync(path);
    }

    private async void OpenPreviewWith(object sender, RoutedEventArgs args)
    {
        if (previewPath is { } path) await LaunchAsync(path, ShowAppPicker);
    }

    private void PreviewContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (previewPath is not { } path) return;
        // The tab bar has its own clicks; no file menu over it.
        if (IsWithin(args.OriginalSource, PreviewTabBar) ||
            IsWithin(args.OriginalSource, PreviewText))
        {
            // Tab bar has its own clicks; the text page keeps its
            // own right-click (spellcheck, paste).
            return;
        }
        var menu = new MenuFlyout();
        AddViewerMenuItems(menu);
        menu.Items.Add(FileCommand("Open with…", "\uE8E5", "", async () => await LaunchAsync(path, ShowAppPicker)));
        menu.Items.Add(FileCommand("Open in default app", "\uE8A7", "", async () => await OpenDefaultAsync(path)));
        if (args.TryGetPosition(PreviewCard, out var point))
        {
            menu.ShowAt(PreviewCard, point);
        }
        else
        {
            menu.ShowAt(PreviewCard);
        }
        args.Handled = true;
    }

    // Type/size text under the media; also feeds the active tab's
    // tooltip, so refresh the tab bar when it changes.
    private void SetPreviewSize(string text)
    {
        previewSizeText = text;
        PreviewSize.Text = text;
        RefreshViewerTabs();
    }

    // Action row under the media: toggles/PDF controls left, type/size
    // + status middle, Save/Open with right. On a narrow card with
    // media shown the toggles need the whole first line, so size/status
    // and Save/Open with drop to a second line instead of clipping.
    private void LayoutPreviewActionRow()
    {
        bool narrow = PreviewPlaybackControls.Visibility == Visibility.Visible &&
            PreviewCard.ActualWidth > 0 && PreviewCard.ActualWidth < 384;
        Grid.SetRow(PreviewSizeStatus, narrow ? 1 : 0);
        Grid.SetColumn(PreviewSizeStatus, narrow ? 0 : 1);
        Grid.SetColumnSpan(PreviewSizeStatus, narrow ? 2 : 1);
        Grid.SetRow(PreviewSaveOpen, narrow ? 1 : 0);
    }

    private void BrowseMediaWithWheel(object sender, PointerRoutedEventArgs args)
    {
        // Wheel over the text page scrolls the text itself, exactly like
        // the editor; wheel over a PDF page flips its pages. Wheel over
        // image/video/audio content, on the left/right black strips
        // beside the content, or over the control rows under the media cycles files; the
        // top/bottom letterbox does not.
        if (args.Handled || IsWithin(args.OriginalSource, PreviewText) ||
            IsWithin(args.OriginalSource, PreviewTabBar))
        {
            return;
        }
        if (pdfDocument is not null && IsOverPdfPage(args))
        {
            var wheel = args.GetCurrentPoint(PreviewCard).Properties;
            if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0)
            {
                return;
            }
            // Consume the wheel even at the first/last page: flipping stops
            // there instead of falling through to file cycling.
            args.Handled = true;
            const int wheelNotch = 120;
            pdfWheelDelta += wheel.MouseWheelDelta;
            int steps = Math.Abs(pdfWheelDelta / wheelNotch);
            int direction = -Math.Sign(pdfWheelDelta);
            pdfWheelDelta %= wheelNotch;
            if (steps > 0)
            {
                FlipPdfPage(direction * steps);
            }
            return;
        }
        if (!IsWheelCycleZone(args))
        {
            // Top/bottom letterbox or card padding: no cycling. Consume
            // so nothing behind the card scrolls.
            args.Handled = true;
            previewWheelDelta = 0;
            return;
        }
        BrowseMediaWithWheelCore(args);
    }

    // Wheel file-cycling zones: over the control rows under the
    // media (buttons/sliders there consume their own wheel first,
    // via args.Handled); on the
    // left/right black strips beside the content (level with it); and,
    // for image/video/audio, over the content itself - a video filling
    // the pop-out frame has no strips, so the center must cycle. Text
    // and PDF centers keep their own wheel (scroll text / flip pages,
    // handled before this gate). The black above/below the content
    // (letterbox, corners included) and the card padding around the
    // tab bar never cycle (Alex: the top area definitely should not).
    private bool IsWheelCycleZone(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(PreviewCard).Position;
        if (ElementRect(PreviewControls) is { } details &&
            point.X >= details.Left && point.X <= details.Right &&
            point.Y >= details.Top && point.Y <= details.Bottom)
        {
            return true;
        }
        if (ElementRect(PreviewMediaFrame) is not { } frame ||
            point.X < frame.Left || point.X > frame.Right ||
            point.Y < frame.Top || point.Y > frame.Bottom)
        {
            return false;
        }
        if (PreviewContentRect() is not { } content)
        {
            // No visual content rectangle (audio, unknown image size):
            // the whole frame cycles, as before.
            return true;
        }
        if (point.Y < content.Top || point.Y > content.Bottom)
        {
            // Top/bottom letterbox.
            return false;
        }
        bool centerCycles = PreviewTextFrame.Visibility != Visibility.Visible &&
            pdfDocument is null;
        return centerCycles ||
            point.X < content.Left || point.X > content.Right;
    }

    // The rendered content rectangle in card coordinates: the text page,
    // or the centered aspect-fit rectangle of the image/PDF page/video
    // inside its element. Null when there is no visual content to fit
    // (audio, empty tab, unknown dimensions).
    private Windows.Foundation.Rect? PreviewContentRect()
    {
        if (PreviewTextFrame.Visibility == Visibility.Visible)
        {
            return ElementRect(PreviewText);
        }
        if (PreviewMedia.Visibility == Visibility.Visible)
        {
            var session = previewPlayer?.PlaybackSession;
            return session is { NaturalVideoWidth: > 0, NaturalVideoHeight: > 0 }
                ? AspectFitRect(PreviewMedia,
                    (double)session.NaturalVideoWidth / session.NaturalVideoHeight)
                : null;
        }
        if (PreviewImage.Source is not null)
        {
            double aspect = pdfDocument is not null ? pdfPageAspect : previewImageAspect;
            return aspect > 0 ? AspectFitRect(PreviewImage, aspect) : null;
        }
        return null;
    }

    private Windows.Foundation.Rect? ElementRect(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return null;
        }
        try
        {
            var origin = element.TransformToVisual(PreviewCard)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            return new Windows.Foundation.Rect(origin.X, origin.Y,
                element.ActualWidth, element.ActualHeight);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private Windows.Foundation.Rect? AspectFitRect(FrameworkElement element, double aspect)
    {
        if (ElementRect(element) is not { } bounds || aspect <= 0)
        {
            return null;
        }
        double width = Math.Min(bounds.Width, bounds.Height * aspect);
        double height = width / aspect;
        return new Windows.Foundation.Rect(
            bounds.Left + (bounds.Width - width) / 2,
            bounds.Top + (bounds.Height - height) / 2, width, height);
    }

    // Tab strips: no visible scrollbar; vertical wheel scrolls sideways.
    private static void ScrollTabStripWithWheel(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not ScrollViewer strip || strip.ScrollableWidth <= 0)
        {
            return;
        }
        var wheel = args.GetCurrentPoint(strip).Properties;
        if (wheel.MouseWheelDelta == 0)
        {
            return;
        }
        args.Handled = true;
        strip.ChangeView(
            Math.Clamp(strip.HorizontalOffset - wheel.MouseWheelDelta,
                0, strip.ScrollableWidth),
            null, null, disableAnimation: true);
    }

    // The page image fills the media area with Stretch=Uniform, so the
    // rendered page is the centered aspect-fit rectangle inside it; the
    // black around it is file-cycling territory, like the text frame.
    private bool IsOverPdfPage(PointerRoutedEventArgs args)
    {
        if (PreviewImage.Source is null ||
            AspectFitRect(PreviewImage, pdfPageAspect) is not { } page)
        {
            return false;
        }
        var point = args.GetCurrentPoint(PreviewCard).Position;
        return point.X >= page.Left && point.X <= page.Right &&
               point.Y >= page.Top && point.Y <= page.Bottom;
    }

    private void BrowseMediaWithWheelCore(PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(PreviewCard).Properties;
        // Wheel cycling browses within the active tab (the tab retitles
        // to the cycled-to file), whatever tab that is; it does not need
        // the shown file to be the column selection.
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 ||
            IsTransferring || previewPath is not { } path)
        {
            return;
        }

        args.Handled = true;
        const int wheelNotch = 120;
        previewWheelDelta += wheel.MouseWheelDelta;
        int steps = Math.Abs(previewWheelDelta / wheelNotch);
        int direction = -Math.Sign(previewWheelDelta);
        previewWheelDelta %= wheelNotch;
        if (steps == 0)
        {
            return;
        }

        string? parent = Path.GetDirectoryName(path);
        // One mixed sequence: images, video, audio and text in list order.
        // Entries that must be skipped get a blank name, which never classifies.
        // Prefer the active column, then any column listing this file.
        IEnumerable<FolderColumn> columns = navigation.Active is { } active &&
                panes.TryGetValue(active, out FolderColumn? activeColumn)
            ? panes.Values.Prepend(activeColumn).Distinct()
            : panes.Values;
        foreach (FolderColumn column in columns)
        {
            int current = -1;
            for (int i = 0; i < column.Rows.Count; i++)
            {
                if (LocalPaths.Comparer.Equals(column.Rows[i].Entry.Path, path))
                {
                    current = i;
                    break;
                }
            }
            if (current < 0)
            {
                continue;
            }
            string[] names = column.Rows.Select(row =>
                IsPreviewable(row.Entry) &&
                LocalPaths.Comparer.Equals(Path.GetDirectoryName(row.Entry.Path), parent)
                    ? row.Entry.Name : "").ToArray();
            int targetIndex = PreviewFiles.Step(names, current, direction, steps);
            if (targetIndex < 0)
            {
                return;
            }
            BrowserRow target = column.Rows[targetIndex];
            // Keep column selection with the viewer, like before.
            SetActive(column.Navigation);
            SelectOnly(column, target);
            navigation.Focus(target.Entry.Path);
            ChangeActiveViewerTab(target.Entry.Path);
            column.List.ScrollIntoView(target);
            ScheduleRender();
            return;
        }

        // No column lists it (tab from a folder no longer open): cycle the
        // folder's previewable files by name, selection untouched.
        if (parent is null)
        {
            return;
        }
        string[] files;
        try
        {
            files = Directory.GetFiles(parent)
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            return;
        }
        int index = Array.FindIndex(files,
            file => LocalPaths.Comparer.Equals(file, path));
        if (index < 0)
        {
            return;
        }
        string[] fileNames = files.Select(file =>
            PreviewFiles.IsPreviewable(Path.GetFileName(file))
                ? Path.GetFileName(file) : "").ToArray();
        int targetFile = PreviewFiles.Step(fileNames, index, direction, steps);
        if (targetFile >= 0)
        {
            ChangeActiveViewerTab(files[targetFile]);
        }
    }

    /// <summary>Start (or reuse) the active tab's media session for a
    /// freshly fetched file and show it. A session already holding this
    /// file (tab switch back) keeps its player/settings; LoadImagePreview
    /// attaches those directly and only lands here for a new player.</summary>
    private void StartPreviewMedia(StorageFile file, bool audio, string size)
    {
        EnsureViewerMediaSessions();
        ViewerMediaSession? session = ActiveMediaSession;
        if (session is null || session.Disposed ||
            !LocalPaths.Comparer.Equals(session.Path, file.Path))
        {
            session = new ViewerMediaSession(file.Path)
            {
                // Replacing a tab's file resets loop/speed; a session
                // for a tab that already held the file inherits the
                // remembered Loop default.
                LoopEnabled = !resetNextMediaSession && previewLoopDefault,
                PlayWhenOpened = LocalPaths.Comparer.Equals(
                    previewPlayWhenOpenedPath, file.Path),
            };
            if (activeViewerTabIndex >= 0 &&
                activeViewerTabIndex < viewerMediaSessions.Count)
            {
                viewerMediaSessions[activeViewerTabIndex] = session;
            }
        }
        resetNextMediaSession = false;
        // Capture Autoplay intent now: if Alex switches tabs before
        // the file opens, it still starts in its background tab.
        session.PlayWhenOpened = session.PlayWhenOpened ||
            PreviewAutoplay.IsChecked == true;
        if (session.PlayWhenOpened)
        {
            previewPlayWhenOpenedPath = null;
        }
        session.Audio = audio;
        session.Size = size;
        session.DragFile = file;
        StartMediaSession(session, file);
        AttachMediaSession(session);
    }

    /// <summary>Create the player for a session (active or background
    /// advance) and wire its events to that session only.</summary>
    private void StartMediaSession(ViewerMediaSession session, StorageFile file)
    {
        if (session.Disposed || session.Player is not null)
        {
            // Already started (e.g. background advance fetch and a tab
            // switch raced to load the same session): one player only.
            return;
        }
        var player = new MediaPlayer
        {
            AutoPlay = false,
            // Whole-file looping is the player's job; a shrunk region is
            // jumped by the playback timer instead (see
            // ServiceLoopRegion, which services every session).
            IsLoopingEnabled = session.LoopEnabled && !session.LoopRegionActive,
            Volume = PreviewVolume.Value / 100,
            IsMuted = previewMuted,
            PlaybackRate = PreviewSpeeds[session.SpeedIndex]
        };
        session.LastPosition = 0;
        session.Opened = false;
        session.Player = player;
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (session.Disposed || session.Player != player) return;
            session.Opened = true;
            bool play = session.PlayWhenOpened;
            session.PlayWhenOpened = false;
            if (play) player.Play();
            if (IsActiveMediaSession(session))
            {
                PreviewState.Text = "";
                PreviewPlay.IsEnabled = PreviewSkipBack.IsEnabled =
                    PreviewSkipForward.IsEnabled = true;
                UpdatePreviewPlayback();
                LayoutLoopHandles();
            }
            UpdateMediaTimer();
            UpdateViewerToggle();
            RefreshViewerTabs();
        });
        player.PlaybackSession.PlaybackStateChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(() =>
        {
            if (session.Disposed || session.Player != player) return;
            UpdateMediaTimer();
            UpdateViewerToggle();
            RefreshViewerTabs();
            if (IsActiveMediaSession(session))
            {
                UpdatePreviewPlayback();
            }
        });
        player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            // Player identity is the double-advance guard: advancing
            // replaces the session, so a second queued MediaEnded for
            // the old player no-ops. The timer never advances.
            if (session.Disposed || session.Player != player)
            {
                return;
            }
            if (session.LoopEnabled)
            {
                // Loop (whole file or region) never advances. A region
                // ending at the natural end (only the start handle
                // moved) loops from here; the timer handles earlier
                // ends, in background tabs too.
                if (!session.LoopRegionActive)
                {
                    return;
                }
                player.PlaybackSession.Position =
                    TimeSpan.FromSeconds(session.LoopStart ?? 0);
                session.LastPosition = session.LoopStart ?? 0;
                player.Play();
                return;
            }
            // Play next on: play the next audio/video in the folder in
            // this session's tab, active or background, regardless of
            // Autoplay (that only gates starting playback when a file
            // is selected manually). Play next off (or no next file):
            // stop here.
            if (PreviewPlayNext.IsChecked == true)
            {
                AdvanceMediaSession(session);
            }
            else
            {
                UpdateMediaTimer();
                UpdateViewerToggle();
                RefreshViewerTabs();
            }
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (session.Disposed || session.Player != player) return;
            bool wasActive = IsActiveMediaSession(session);
            int index = viewerMediaSessions.IndexOf(session);
            if (index >= 0)
            {
                viewerMediaSessions[index] = null;
            }
            DisposeMediaSession(session);
            if (wasActive)
            {
                DetachPreviewMediaSurface();
                PreviewState.Text =
                    $"{(session.Audio ? "Audio" : "Video")} preview unavailable";
            }
        });
        try
        {
            player.Source = MediaSource.CreateFromStorageFile(file);
        }
        catch
        {
            int index = viewerMediaSessions.IndexOf(session);
            if (index >= 0)
            {
                viewerMediaSessions[index] = null;
            }
            DisposeMediaSession(session);
            throw;
        }
    }

    /// <summary>Show a session on the card: surface, controls, loop and
    /// speed UI all reflect this tab. Other sessions keep playing
    /// detached from the surface.</summary>
    private void AttachMediaSession(ViewerMediaSession session)
    {
        string mediaKind = session.Audio ? "Audio" : "Video";
        SetPreviewSize($"{mediaKind} · {Path.GetExtension(session.Path).TrimStart('.').ToUpperInvariant()} · {session.Size}");
        AutomationProperties.SetName(PreviewMedia, $"{mediaKind} preview");
        PreviewLoop.IsChecked = session.LoopEnabled;
        PreviewSpeedButtonText();
        PreviewMedia.SetMediaPlayer(session.Player);
        PreviewMedia.Visibility = Visibility.Visible;
        previewMediaShown = true;
        if (PreviewPoppedOut || previewDock == PreviewDock.Bottom)
        {
            PreviewCard.MinHeight = 158;
        }
        LayoutPreviewActionRow();
        PreviewPlaybackControls.Visibility = Visibility.Visible;
        PreviewPlay.IsEnabled = PreviewSkipBack.IsEnabled =
            PreviewSkipForward.IsEnabled = session.Opened;
        if (!session.Opened)
        {
            PreviewTime.Text = MediaDisplay.PlaybackTime(TimeSpan.Zero, TimeSpan.Zero);
            PreviewPlay.Content = "Play";
            PreviewSeek.IsEnabled = false;
        }
        UpdatePreviewPlayback();
        LayoutLoopHandles();
    }

    /// <summary>Take media off the card (tab switch to non-media, empty
    /// tab, failure) without stopping any session: background tabs
    /// keep playing, detached from the surface.</summary>
    private void DetachPreviewMediaSurface()
    {
        PreviewMedia.Visibility = PreviewPlaybackControls.Visibility = Visibility.Collapsed;
        previewMediaShown = false;
        if (PreviewPoppedOut || previewDock == PreviewDock.Bottom)
        {
            PreviewCard.MinHeight = 0;
        }
        LayoutPreviewActionRow();
        if (previewVolumeChanged)
        {
            SavePlaybackSetting(VolumeSetting, "volume", true, ((int)PreviewVolume.Value).ToString());
            previewVolumeChanged = false;
        }
        PreviewMedia.SetMediaPlayer(null);
        PreviewPlay.Content = "Play";
        PreviewPlay.IsEnabled = PreviewSeek.IsEnabled =
            PreviewSkipBack.IsEnabled = PreviewSkipForward.IsEnabled = false;
        UpdateViewerToggle();
    }

    /// <summary>App shutdown only: stop and dispose every tab's
    /// player. Tab switches and hiding never call this.</summary>
    private void StopPreviewMedia()
    {
        DetachPreviewMediaSurface();
        foreach (ViewerMediaSession? session in viewerMediaSessions.ToArray())
        {
            DisposeMediaSession(session);
        }
        for (int i = 0; i < viewerMediaSessions.Count; i++)
        {
            viewerMediaSessions[i] = null;
        }
        previewPlaybackTimer.Stop();
        UpdateViewerToggle();
    }


    // Right-click on the viewer (media/image/PDF, not the text page):
    // the controls that used to explain themselves in hover popups,
    // as a short menu. Hovering the viewer pops nothing up now.
    private void AddViewerMenuItems(MenuFlyout menu)
    {
        // Text page keeps its own right-click (spellcheck, paste...).
        if (PreviewTextFrame.Visibility == Visibility.Visible)
        {
            return;
        }
        bool media = PreviewPlaybackControls.Visibility == Visibility.Visible;
        bool pdf = PreviewPdfControls.Visibility == Visibility.Visible;
        if (media)
        {
            menu.Items.Add(ViewerMenuItem(
                previewPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
                    ? "Pause" : "Play", TogglePreviewPlayback));
            menu.Items.Add(ViewerMenuItem("-10s", SkipPreviewBack));
            menu.Items.Add(ViewerMenuItem("+10s", SkipPreviewForward));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(ViewerMenuToggle("Loop", PreviewLoop, TogglePreviewLoop));
            menu.Items.Add(ViewerMenuToggle("Autoplay", PreviewAutoplay, TogglePreviewAutoplay));
            menu.Items.Add(ViewerMenuToggle("Play next", PreviewPlayNext, TogglePreviewPlayNext));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(ViewerMenuToggle("Mute", PreviewMute, TogglePreviewMute));
            var speed = new MenuFlyoutSubItem { Text = "Speed" };
            foreach ((double rate, int index) in PreviewSpeeds
                .Select((rate, index) => (rate, index)).OrderBy(pair => pair.rate))
            {
                var item = new RadioMenuFlyoutItem
                {
                    Text = FormattableString.Invariant($"{rate:0.##}×"),
                    Tag = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    GroupName = "ViewerSpeedMenu",
                    IsChecked = index == previewSpeedIndex,
                };
                item.Click += SetPreviewSpeed;
                speed.Items.Add(item);
            }
            menu.Items.Add(speed);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        else if (pdf)
        {
            menu.Items.Add(ViewerMenuItem("Previous page", PreviousPdfPage));
            menu.Items.Add(ViewerMenuItem("Next page", NextPdfPage));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
    }

    private static MenuFlyoutItem ViewerMenuItem(
        string text, RoutedEventHandler click)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += click;
        return item;
    }

    private static ToggleMenuFlyoutItem ViewerMenuToggle(
        string text, ToggleButton toggle, RoutedEventHandler click)
    {
        var item = new ToggleMenuFlyoutItem
        {
            Text = text,
            IsChecked = toggle.IsChecked == true,
        };
        item.Click += (sender, args) =>
        {
            toggle.IsChecked = item.IsChecked;
            click(toggle, args);
        };
        return item;
    }

    private void TogglePreviewAutoplay(object sender, RoutedEventArgs args)
    {
        bool enabled = PreviewAutoplay.IsChecked == true;
        if (enabled && PreviewPlay.IsEnabled) previewPlayer?.Play();
        SavePlaybackSetting(AutoplaySetting, "Autoplay", enabled);
    }

    private void TogglePreviewLoop(object sender, RoutedEventArgs args)
    {
        // Loop is per tab: this sets the active tab's session only.
        // The remembered setting is the default for a session first
        // created for a tab that already held its file.
        bool enabled = PreviewLoop.IsChecked == true;
        previewLoopDefault = enabled;
        if (ActiveMediaSession is { } session)
        {
            session.LoopEnabled = enabled;
            if (session.Player is { } player)
            {
                player.IsLoopingEnabled = enabled && !session.LoopRegionActive;
            }
        }
        SavePlaybackSetting(LoopSetting, "Loop", enabled);
        LayoutLoopHandles();
    }

    private void TogglePreviewPlayNext(object sender, RoutedEventArgs args)
    {
        bool enabled = PreviewPlayNext.IsChecked == true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlayNextSetting)!);
            File.WriteAllText(PlayNextSetting, enabled ? "on" : "off");
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("Could not remember Play next. The change applies to this session only.");
        }
    }

    internal void LoadPreviewPlayNext()
    {
        try
        {
            PreviewPlayNext.IsChecked = !File.Exists(PlayNextSetting) ||
                !string.Equals(File.ReadAllText(PlayNextSetting).Trim(), "off",
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (IsFileError(error))
        {
            PreviewPlayNext.IsChecked = true;
        }
    }

    private void LoadPreviewVolume()
    {
        try
        {
            if (File.Exists(VolumeSetting) && int.TryParse(File.ReadAllText(VolumeSetting), out int volume))
                PreviewVolume.Value = Math.Clamp(volume, 0, 100);
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Keep the default volume when the preference is unavailable.
        }
    }

    private void ChangePreviewVolume(object sender, RangeBaseValueChangedEventArgs args)
    {
        // Volume is global: every tab's player follows the slider.
        foreach (ViewerMediaSession? session in viewerMediaSessions)
        {
            if (session?.Player is { } player)
            {
                player.Volume = args.NewValue / 100;
            }
        }
        previewVolumeChanged = true;
    }

    private void SavePlaybackSetting(string path, string name, bool enabled, string value = "")
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, value);
            }
            else File.Delete(path);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice($"Could not remember {name}. The change applies to this session only.");
        }
    }

    private void TogglePreviewPlayback(object sender, RoutedEventArgs args)
    {
        if (previewPlayer is not { } player) return;
        if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
        else player.Play();
    }

    /// <summary>Region loop for one session, active or background:
    /// crossing the end handle jumps back to the start handle. Only a
    /// crossing counts, so seeking past the end on purpose plays on
    /// from there and loops at the natural end.</summary>
    private static void ServiceLoopRegion(ViewerMediaSession media)
    {
        if (media.Player is not { } player)
        {
            return;
        }
        var session = player.PlaybackSession;
        double position = session.Position.TotalSeconds;
        double regionEnd = media.LoopEnd ?? session.NaturalDuration.TotalSeconds;
        if (media.LoopEnabled && media.LoopRegionActive &&
            session.PlaybackState == MediaPlaybackState.Playing &&
            media.LoopEnd is not null &&
            position >= regionEnd && media.LastPosition < regionEnd)
        {
            session.Position = TimeSpan.FromSeconds(media.LoopStart ?? 0);
            position = media.LoopStart ?? 0;
        }
        media.LastPosition = position;
    }

    private void UpdatePreviewPlayback()
    {
        // The 100ms timer services every playing session's loop
        // region; only the active tab drives the controls.
        foreach (ViewerMediaSession? media in viewerMediaSessions)
        {
            if (media is not null)
            {
                ServiceLoopRegion(media);
            }
        }
        UpdateViewerToggle();
        RefreshViewerTabs();
        if (previewPlayer is not { } player) return;
        var session = player.PlaybackSession;
        PreviewPlay.Content = session.PlaybackState == MediaPlaybackState.Playing ? "Pause" : "Play";
        PreviewTime.Text = MediaDisplay.PlaybackTime(session.Position, session.NaturalDuration);
        double duration = session.NaturalDuration.TotalSeconds;
        updatingPreviewSeek = true;
        try
        {
            PreviewSeek.IsEnabled = session.CanSeek && duration > 0;
            PreviewSeek.Maximum = Math.Max(0.1, duration);
            PreviewSeek.Value = Math.Clamp(session.Position.TotalSeconds, 0, PreviewSeek.Maximum);
        }
        finally
        {
            updatingPreviewSeek = false;
        }
    }

    private void SeekPreview(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!updatingPreviewSeek && PreviewSeek.IsEnabled && previewPlayer is { } player)
        {
            player.PlaybackSession.Position = TimeSpan.FromSeconds(args.NewValue);
            previewLastPosition = args.NewValue;
        }
    }

    private double PreviewDuration() =>
        previewPlayer?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;

    private void SkipPreviewBack(object sender, RoutedEventArgs args) => SkipPreview(-10);

    private void SkipPreviewForward(object sender, RoutedEventArgs args) => SkipPreview(10);

    private void SkipPreview(double seconds)
    {
        if (previewPlayer is not { } player || PreviewDuration() <= 0) return;
        double target = Math.Clamp(
            player.PlaybackSession.Position.TotalSeconds + seconds, 0, PreviewDuration());
        player.PlaybackSession.Position = TimeSpan.FromSeconds(target);
        previewLastPosition = target;
        UpdatePreviewPlayback();
    }

    // --- Play next: advance to the next audio/video in the folder ---

    /// <summary>When a song/video ends with Play next on and Loop off,
    /// jump to the next audio-or-video file in the folder and play it
    /// in that session's tab, active or background. No wrap at the
    /// end; no next file means stop.</summary>
    private void AdvanceMediaSession(ViewerMediaSession session)
    {
        int index = viewerMediaSessions.IndexOf(session);
        if (index < 0 || IsTransferring)
        {
            return;
        }
        (string? _, string? next, FolderColumn? column) =
            PreviewMediaNeighbors(session.Path);
        if (next is not { } target)
        {
            UpdateMediaTimer();
            UpdateViewerToggle();
            RefreshViewerTabs();
            return;
        }
        if (index != activeViewerTabIndex)
        {
            // Background tab: retitle it and keep playing there. Column
            // selection and the shown tab are untouched.
            _ = AdvanceBackgroundMediaSession(session, target);
            return;
        }
        // Active tab (possibly hidden): keep column selection in sync
        // when the target is listed, like wheel browsing does, so
        // selection and viewer stay together. Record the target before
        // syncing selection: the render that selection triggers must
        // see no selection change, or it would treat this as a fresh
        // pick and reopen a hidden viewer.
        previewDismissedPath = null;
        lastSelectedPreviewPath = target;
        previewPlayWhenOpenedPath = target;
        BrowserRow? row = column?.Rows.FirstOrDefault(candidate =>
            LocalPaths.Comparer.Equals(candidate.Entry.Path, target));
        if (column is not null && row is not null)
        {
            SetActive(column.Navigation);
            SelectOnly(column, row);
            navigation.Focus(target);
            column.List.ScrollIntoView(row);
        }
        ChangeActiveViewerTab(target);
        ScheduleRender();
    }

    private async Task AdvanceBackgroundMediaSession(
        ViewerMediaSession session, string target)
    {
        int index = viewerMediaSessions.IndexOf(session);
        if (index < 0)
        {
            return;
        }
        // New file into the tab: loop/speed reset, like any replacement.
        var next = new ViewerMediaSession(target) { PlayWhenOpened = true };
        viewerTabs[index] = target;
        viewerMediaSessions[index] = next;
        EnsureViewerTabHistories();
        viewerTabHistories[index].Push(target);
        DisposeMediaSession(session);
        SaveViewerTabs();
        RefreshViewerTabs();
        try
        {
            long bytes = await Task.Run(() =>
            {
                LocalPaths.RequireOrdinaryPath(target);
                return new FileInfo(target).Length;
            });
            StorageFile file = await StorageFile.GetFileFromPathAsync(target);
            // The tab may have been closed/replaced while fetching;
            // reorder keeps the session object, so identity is the check.
            if (next.Disposed || !viewerMediaSessions.Contains(next))
            {
                return;
            }
            string extension = Path.GetExtension(target);
            next.Audio = MarkdownMedia.AudioExtensions.Contains(extension);
            next.Size = MediaDisplay.FileSize(bytes);
            next.DragFile = file;
            StartMediaSession(next, file);
            if (IsActiveMediaSession(next))
            {
                // Became active while fetching: show it. (Its content
                // load will attach the same session.)
                AttachMediaSession(next);
            }
            UpdateMediaTimer();
            UpdateViewerToggle();
            RefreshViewerTabs();
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException)
        {
            int slot = viewerMediaSessions.IndexOf(next);
            if (slot >= 0)
            {
                viewerMediaSessions[slot] = null;
            }
            DisposeMediaSession(next);
            RefreshViewerTabs();
        }
    }

    /// <summary>Audio-or-video neighbors of a file, in the
    /// current column list order when a column lists its folder (the same
    /// order wheel browsing uses), otherwise folder listing order by name.
    /// Images, text and PDFs are skipped; ends do not wrap.</summary>
    private (string? Previous, string? Next, FolderColumn? Column)
        PreviewMediaNeighbors(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return (null, null, null);
        }
        static bool IsMediaName(string name) =>
            PreviewFiles.Classify(name) is PreviewKind.Audio or PreviewKind.Video;

        // Prefer the active column, then any column listing this file.
        IEnumerable<FolderColumn> columns = navigation.Active is { } active &&
                panes.TryGetValue(active, out FolderColumn? activeColumn)
            ? panes.Values.Prepend(activeColumn).Distinct()
            : panes.Values;
        foreach (FolderColumn column in columns)
        {
            int current = -1;
            for (int i = 0; i < column.Rows.Count; i++)
            {
                if (LocalPaths.Comparer.Equals(column.Rows[i].Entry.Path, path))
                {
                    current = i;
                    break;
                }
            }
            if (current < 0)
            {
                continue;
            }
            // Reuse the wheel stepping: blank names never classify, so
            // blanking everything that is not same-folder media gives the
            // media-only sequence in list order.
            string[] names = column.Rows.Select(row =>
                IsPreviewable(row.Entry) && IsMediaName(row.Entry.Name) &&
                LocalPaths.Comparer.Equals(Path.GetDirectoryName(row.Entry.Path), parent)
                    ? row.Entry.Name : "").ToArray();
            int previousIndex = PreviewFiles.Step(names, current, -1, 1);
            int nextIndex = PreviewFiles.Step(names, current, 1, 1);
            BrowserRow? RowAt(int index) => index >= 0 ? column.Rows[index] : null;
            return (RowAt(previousIndex)?.Entry.Path, RowAt(nextIndex)?.Entry.Path,
                column);
        }

        // No column lists it (e.g. a tab from a folder no longer open):
        // folder listing order by name.
        string[] files;
        try
        {
            files = Directory.GetFiles(parent)
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            return (null, null, null);
        }
        int index = Array.FindIndex(files,
            file => LocalPaths.Comparer.Equals(file, path));
        if (index < 0)
        {
            return (null, null, null);
        }
        string[] mediaNames = files.Select(file =>
            IsMediaName(Path.GetFileName(file)) ? Path.GetFileName(file) : "").ToArray();
        int previous = PreviewFiles.Step(mediaNames, index, -1, 1);
        int next = PreviewFiles.Step(mediaNames, index, 1, 1);
        return (previous >= 0 ? files[previous] : null,
            next >= 0 ? files[next] : null, null);
    }

    private void SetPreviewSpeed(object sender, RoutedEventArgs args)
    {
        if (sender is not RadioMenuFlyoutItem { Tag: string tag } ||
            !int.TryParse(tag, out int index) ||
            index < 0 || index >= PreviewSpeeds.Length)
        {
            return;
        }
        previewSpeedIndex = index;
        PreviewSpeedButtonText();
        if (previewPlayer is { } player) player.PlaybackRate = PreviewRate;
    }

    private void PreviewSpeedButtonText()
    {
        PreviewSpeed.Content = FormattableString.Invariant($"{PreviewRate:0.##}× ▾");
        if (PreviewSpeed.Flyout is MenuFlyout menu)
        {
            foreach (var item in menu.Items.OfType<RadioMenuFlyoutItem>())
            {
                item.IsChecked = item.Tag as string ==
                    previewSpeedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    private void TogglePreviewMute(object sender, RoutedEventArgs args)
    {
        previewMuted = PreviewMute.IsChecked == true;
        PreviewMuteIcon.Glyph = previewMuted ? "\uE74F" : "\uE767";
        foreach (ViewerMediaSession? session in viewerMediaSessions)
        {
            if (session?.Player is { } player)
            {
                player.IsMuted = previewMuted;
            }
        }
    }

    // --- Loop region handles on the seek bar ---

    // Handles sit flush with the visible ends of the seek track (half the
    // 3px line width), so whole-file loop lines read as start/end. The
    // slider thumb center stops a few px short of that; the visual track
    // end wins.
    private const double SeekTrackInset = 2;

    private void PreviewSeekHostSizeChanged(object sender, SizeChangedEventArgs args) =>
        LayoutLoopHandles();

    private void LayoutLoopHandles()
    {
        double width = PreviewSeekHost.ActualWidth;
        double duration = PreviewDuration();
        bool ready = width > 0 && duration > 0;
        PreviewLoopOverlay.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;
        double track = Math.Max(1, width - SeekTrackInset * 2);
        double startX = SeekTrackInset + (previewLoopStart ?? 0) / duration * track;
        double endX = SeekTrackInset + (previewLoopEnd ?? duration) / duration * track;
        double top = (27 - PreviewLoopStartHandle.Height) / 2;
        Canvas.SetLeft(PreviewLoopStartHandle, startX - PreviewLoopStartHandle.Width / 2);
        Canvas.SetTop(PreviewLoopStartHandle, top);
        Canvas.SetLeft(PreviewLoopEndHandle, endX - PreviewLoopEndHandle.Width / 2);
        Canvas.SetTop(PreviewLoopEndHandle, top);
        Canvas.SetLeft(PreviewLoopRegion, startX);
        Canvas.SetTop(PreviewLoopRegion, (27 - PreviewLoopRegion.Height) / 2);
        double labelTop = 27;
        Canvas.SetLeft(PreviewLoopStartLabel,
            Math.Clamp(startX - PreviewLoopStartLabel.Width / 2, 0,
                Math.Max(0, width - PreviewLoopStartLabel.Width)));
        Canvas.SetTop(PreviewLoopStartLabel, labelTop);
        Canvas.SetLeft(PreviewLoopEndLabel,
            Math.Clamp(endX - PreviewLoopEndLabel.Width / 2, 0,
                Math.Max(0, width - PreviewLoopEndLabel.Width)));
        Canvas.SetTop(PreviewLoopEndLabel, labelTop);
        var labelVisibility = PreviewLoopRegionActive
            ? Visibility.Visible : Visibility.Collapsed;
        PreviewLoopStartLabel.Visibility = labelVisibility;
        PreviewLoopEndLabel.Visibility = labelVisibility;
        double handleOpacity = ActiveMediaSession?.LoopEnabled == true ? 1 : 0.55;
        PreviewLoopStartHandle.Opacity = handleOpacity;
        PreviewLoopEndHandle.Opacity = handleOpacity;
        PreviewLoopRegion.Width = Math.Max(0, endX - startX);
        PreviewLoopRegion.Visibility = PreviewLoopRegionActive
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateLoopHandleLabels(duration);
    }

    private void UpdateLoopHandleLabels(double duration)
    {
        string start = MediaDisplay.PlaybackTime(
            TimeSpan.FromSeconds(previewLoopStart ?? 0), TimeSpan.FromSeconds(duration));
        string end = MediaDisplay.PlaybackTime(
            TimeSpan.FromSeconds(previewLoopEnd ?? duration), TimeSpan.FromSeconds(duration));
        PreviewLoopStartLabel.Text = start.Split('/')[0].Trim();
        PreviewLoopEndLabel.Text = end.Split('/')[0].Trim();
        ToolTipService.SetToolTip(PreviewLoopStartHandle,
            $"Loop start {start.Split('/')[0].Trim()} — drag, or press I at the playhead");
        ToolTipService.SetToolTip(PreviewLoopEndHandle,
            $"Loop end {end.Split('/')[0].Trim()} — drag, or press O at the playhead");
        AutomationProperties.SetName(PreviewLoopStartHandle, $"Loop start handle, {start}");
        AutomationProperties.SetName(PreviewLoopEndHandle, $"Loop end handle, {end}");
    }

    private void LoopHandlePressed(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not Border handle || PreviewDuration() <= 0) return;
        previewLoopHandle = handle.Tag as string;
        handle.CapturePointer(args.Pointer);
        args.Handled = true;
        MoveLoopHandle(args);
    }

    private void LoopHandleMoved(object sender, PointerRoutedEventArgs args)
    {
        if (previewLoopHandle is null) return;
        args.Handled = true;
        MoveLoopHandle(args);
    }

    private void LoopHandleReleased(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Border handle) handle.ReleasePointerCapture(args.Pointer);
        previewLoopHandle = null;
        args.Handled = true;
    }

    private void MoveLoopHandle(PointerRoutedEventArgs args)
    {
        double duration = PreviewDuration();
        double width = PreviewSeekHost.ActualWidth;
        if (previewLoopHandle is not { } which || duration <= 0 || width <= 0) return;
        double track = Math.Max(1, width - SeekTrackInset * 2);
        double fraction = Math.Clamp(
            (args.GetCurrentPoint(PreviewSeekHost).Position.X - SeekTrackInset) / track, 0, 1);
        SetLoopHandle(which, fraction * duration);
    }

    private void SetLoopHandle(string which, double seconds)
    {
        double duration = PreviewDuration();
        if (duration <= 0) return;
        // Handles cannot cross; keep a small gap between them. Landing
        // within a snap of an end puts the handle back at that end.
        double gap = Math.Min(duration / 2, Math.Max(0.1, duration * 0.005));
        const double snap = 0.15;
        if (which == "start")
        {
            double end = previewLoopEnd ?? duration;
            double value = Math.Clamp(seconds, 0, Math.Max(0, end - gap));
            previewLoopStart = value <= snap ? null : value;
        }
        else
        {
            double start = previewLoopStart ?? 0;
            double value = Math.Clamp(seconds, Math.Min(duration, start + gap), duration);
            previewLoopEnd = value >= duration - snap ? null : value;
        }
        if (ActiveMediaSession is { } media)
        {
            if (media.LoopRegionActive && !media.LoopEnabled)
            {
                // Shrinking the region is opting into looping.
                media.LoopEnabled = true;
                PreviewLoop.IsChecked = true;
                previewLoopDefault = true;
                SavePlaybackSetting(LoopSetting, "Loop", true);
            }
            if (media.Player is { } player)
            {
                player.IsLoopingEnabled =
                    media.LoopEnabled && !media.LoopRegionActive;
            }
        }
        LayoutLoopHandles();
    }

    private void ResetPreviewWheel(object sender, PointerRoutedEventArgs args)
    {
        previewWheelDelta = 0;
        pdfWheelDelta = 0;
    }

    private void HideImagePreview(object sender, RoutedEventArgs args) =>
        HideViewer();

    /// <summary>Card x and eye-off share this: tabs and the loaded tab
    /// are kept, every tab's media keeps playing (dot on the eye), and
    /// renders do not reopen it. While popped out the x docks back
    /// hidden, also keeping playback.</summary>
    private void HideViewer()
    {
        if (inlineDocument is { IsDirty: true } document)
        {
            ShowNotice($"Unsaved changes to {document.Name} are kept. Select the file again to save them.");
        }
        if (PreviewPoppedOut)
        {
            CaptureTextPosition(save: true);
            previewDismissedPath = previewPath;
            previewDockHiddenOnClose = true;
            previewWindow!.Close();
            return;
        }
        CaptureTextPosition(save: true);
        previewDismissedPath = previewPath;
        viewerHidden = true;
        PreviewCard.Visibility = Visibility.Collapsed;
        ApplyPreviewDock();
    }

    private void ToggleViewer(object sender, RoutedEventArgs args)
    {
        if (PreviewPoppedOut)
        {
            // Like the terminal toggle: bring the pop-out forward and
            // stay checked while it is out.
            ViewerToggle.IsChecked = true;
            previewWindow!.Activate();
            return;
        }
        if (PreviewCard.Visibility == Visibility.Visible)
        {
            HideViewer();
            ViewerToggle.Focus(FocusState.Programmatic);
            return;
        }
        ShowViewer();
    }

    private void ShowViewer()
    {
        viewerHidden = false;
        previewDismissedPath = null;
        if (viewerTabs.Count == 0)
        {
            // Nothing open: an empty tab, so the eye always opens
            // something ready for a file click.
            viewerTabs.Add(null);
            viewerMediaSessions.Add(null);
            viewerTabHistories.Add(new ViewerTabHistory());
            ActivateViewerTab(0);
            return;
        }
        int index = activeViewerTabIndex >= 0 &&
            activeViewerTabIndex < viewerTabs.Count
            ? activeViewerTabIndex : viewerTabs.Count - 1;
        ActivateViewerTab(index);
    }

    private void TogglePreviewPopOut(object sender, RoutedEventArgs args)
    {
        if (PreviewPoppedOut)
        {
            previewWindow!.Close(); // Closed handler docks it back, visible.
        }
        else
        {
            PopOutPreview();
        }
    }

    private void PopOutPreview()
    {
        if (PreviewPoppedOut || stopped || viewerTabs.Count == 0)
        {
            return;
        }
        viewerHidden = false;
        bool restoreCaret = InlinePageFocused;
        previewCardChildIndex = BrowserLayout.Children.IndexOf(PreviewCard);
        BrowserLayout.Children.Remove(PreviewCard);
        PreviewCard.Margin = new Thickness(0);
        PreviewCard.Width = double.NaN;
        PreviewCard.Height = double.NaN;
        PreviewCard.Visibility = Visibility.Visible;
        var host = new Grid { Padding = new Thickness(8) };
        host.Children.Add(PreviewCard);
        var window = new Window
        {
            Title = previewPath is { } path
                ? $"{Path.GetFileName(path)} \u2014 F-2" : "Viewer \u2014 F-2",
            Content = host,
        };
        // Remembered pop-out size, independent of the dock sizes.
        ApplyAndTrackPopOutSize(window, ViewerPopOutSetting,
            defaultWidth: 900, defaultHeight: 640, minWidth: 360, minHeight: 300);
        try
        {
            window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "F-2.ico"));
        }
        catch (Exception error) when (IsFileError(error))
        {
            // The default icon is fine.
        }
        previewWindow = window;
        window.Closed += (_, _) => DockPreview(window);
        // Collapses the main-window card space, disables the dock menu,
        // hides resize thumbs and switches the card to the wide layout;
        // previewDock and its sizes stay untouched for dock-back.
        ApplyPreviewDock();
        window.Activate();
        if (restoreCaret)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (PreviewPoppedOut &&
                    PreviewTextFrame.Visibility == Visibility.Visible)
                {
                    PreviewText.Focus(FocusState.Programmatic);
                }
            });
        }
    }

    private void DockPreview(Window window)
    {
        if (previewWindow != window)
        {
            return;
        }
        previewWindow = null;
        if (window.Content is Grid host)
        {
            host.Children.Remove(PreviewCard);
            window.Content = null;
        }
        if (previewWindowForShutdown || stopped)
        {
            return;
        }
        bool hidden = previewDockHiddenOnClose;
        previewDockHiddenOnClose = false;
        // Back at the original child index so the resize thumbs stay
        // above the card, then ApplyPreviewDock restores the exact
        // dock position and size.
        BrowserLayout.Children.Insert(
            Math.Clamp(previewCardChildIndex, 0, BrowserLayout.Children.Count),
            PreviewCard);
        viewerHidden = hidden;
        PreviewCard.Visibility = hidden
            ? Visibility.Collapsed : Visibility.Visible;
        ApplyPreviewDock();
        if (!hidden)
        {
            PreviewPopOut.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Main window is closing for real: take the pop-out with it.</summary>
    internal void ClosePreviewWindowForShutdown()
    {
        if (previewWindow is { } window)
        {
            previewWindowForShutdown = true;
            window.Close();
        }
    }

    private async void LoadImagePreview(string? path, bool emptyTab = false)
    {
        previewLoadedTabIndex = path is null && !emptyTab
            ? -1 : activeViewerTabIndex;
        // A play-next request only applies to its own file.
        if (!LocalPaths.Comparer.Equals(previewPlayWhenOpenedPath, path))
        {
            previewPlayWhenOpenedPath = null;
        }
        // Keep the outgoing text file's caret/scroll before replacing it.
        CaptureTextPosition(save: true);
        textPositionPath = null;
        RefreshViewerTabs();
        previewWork?.Cancel();
        previewWork = null;
        if (PreviewImage.Source is BitmapImage { IsPlaying: true } previousAnimation) previousAnimation.Stop();
        PreviewImage.Source = null;
        previewImageAspect = 0;
        previewDragFile = null;
        // Detach only: the outgoing tab's session (and every other
        // tab's) keeps playing in the background.
        DetachPreviewMediaSurface();
        previewLoopHandle = null;
        // Detach the shown document first so clearing the page cannot edit
        // the previous file's buffer; a dirty buffer stays in inlineBuffers.
        inlineDocument = null;
        inlineReadOnly = false;
        inlineNote = null;
        PreviewTextFrame.Visibility = Visibility.Collapsed;
        settingInlineText = true;
        try { PreviewText.Text = ""; }
        finally { settingInlineText = false; }
        ReleasePdfPreview();
        PreviewSave.Visibility = Visibility.Collapsed;
        PreviewStatus.Text = "";
        SetPreviewSize("");
        // Empty tab / no file: no control rows, just the frame.
        PreviewControls.Visibility = path is null
            ? Visibility.Collapsed : Visibility.Visible;
        PreviewOpenWith.IsEnabled = path is not null;
        if (path is null && emptyTab)
        {
            // A fresh + tab: surface detached above (other tabs keep
            // playing), details cleared, just
            // the prompt in the frame. The card stays open (and popped
            // out, if it was) waiting for a file click to fill the tab.
            previewWheelDelta = 0;
            PreviewState.Text = "Click a file to open it in this tab";
            if (previewWindow is { } emptyPopOut)
            {
                emptyPopOut.Title = "Viewer \u2014 F-2";
            }
            previewContentLoaded = true;
            PreviewCard.Visibility = viewerHidden
                ? Visibility.Collapsed : Visibility.Visible;
            ApplyPreviewDock();
            return;
        }
        if (path is null)
        {
            previewWheelDelta = 0;
            previewContentLoaded = false;
            viewerHidden = false;
            PreviewCard.Visibility = Visibility.Collapsed;
            if (PreviewPoppedOut)
            {
                // Card x (or closing the last tab) while popped out
                // docks the viewer back hidden; dismissed rules were
                // already recorded by the caller.
                previewDockHiddenOnClose = true;
                previewWindow!.Close();
            }
            else
            {
                ApplyPreviewDock();
            }
            return;
        }

        string name = Path.GetFileName(path);
        if (previewWindow is { } popOut)
        {
            popOut.Title = $"{name} \u2014 F-2";
        }
        bool isPdf = PreviewFiles.Classify(name) == PreviewKind.Pdf;
        AutomationProperties.SetName(PreviewImage,
            isPdf ? $"PDF preview for {name}" : $"Image preview for {name}");
        ToolTipService.SetToolTip(PreviewImage, isPdf
            ? "Scroll over the page to flip pages; scroll on the black sides to browse files. Double-click to open in your PDF app. Drag to copy the original file."
            : "Double-click to open. Drag to copy the original file.");
        AutomationProperties.SetName(PreviewText, $"Edit {name}");
        PreviewState.Text = "Loading preview…";
        previewContentLoaded = true;
        // Play-next advance while hidden loads without reopening.
        PreviewCard.Visibility = viewerHidden
            ? Visibility.Collapsed : Visibility.Visible;
        ApplyPreviewDock();
        // Tab switch back to a media tab that already has a session:
        // attach its player as-is (position, loop, speed intact)
        // instead of reloading the file.
        EnsureViewerMediaSessions();
        if (ActiveMediaSession is { Player: not null } existing &&
            LocalPaths.Comparer.Equals(existing.Path, path))
        {
            previewDragFile = existing.DragFile;
            PreviewState.Text = "";
            ToolTipService.SetToolTip(PreviewSize, null);
            AttachMediaSession(existing);
            return;
        }
        using var work = new CancellationTokenSource();
        previewWork = work;
        try
        {
            long bytes = await Task.Run(() =>
            {
                LocalPaths.RequireOrdinaryPath(path);
                return new FileInfo(path).Length;
            }, work.Token);
            work.Token.ThrowIfCancellationRequested();
            string size = MediaDisplay.FileSize(bytes);
            SetPreviewSize(size);
            ToolTipService.SetToolTip(PreviewSize, $"{bytes:N0} bytes. Drag to copy the original file.");
            StorageFile file = await StorageFile.GetFileFromPathAsync(path).AsTask(work.Token);
            work.Token.ThrowIfCancellationRequested();
            previewDragFile = file;
            string extension = Path.GetExtension(path);
            bool audio = MarkdownMedia.AudioExtensions.Contains(extension);
            if (audio || MarkdownMedia.VideoExtensions.Contains(extension))
            {
                StartPreviewMedia(file, audio, size);
                return;
            }
            if (IsTextPreview(path))
            {
                await LoadTextPreviewAsync(path, size, extension, work.Token);
                return;
            }
            if (isPdf)
            {
                await LoadPdfPreviewAsync(path, file, bytes, size, work.Token);
                return;
            }

            using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(work.Token);
            if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var svg = new SvgImageSource();
                var status = await svg.SetSourceAsync(stream).AsTask(work.Token);
                if (!work.IsCancellationRequested)
                {
                    PreviewImage.Source = status == SvgImageSourceLoadStatus.Success ? svg : null;
                    previewImageAspect = svg.RasterizePixelHeight > 0
                        ? svg.RasterizePixelWidth / svg.RasterizePixelHeight : 0;
                    PreviewState.Text = PreviewImage.Source is null ? "SVG preview unavailable" : "";
                    SetPreviewSize($"SVG · {size}");
                }
                return;
            }
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(work.Token);
            if (!work.IsCancellationRequested && decoder.OrientedPixelHeight > 0)
            {
                previewImageAspect = (double)decoder.OrientedPixelWidth / decoder.OrientedPixelHeight;
            }
            const double maximumDimension = 1000;
            double scale = Math.Min(1.0, maximumDimension / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            if (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) && decoder.FrameCount > 1)
            {
                stream.Seek(0);
                var animation = new BitmapImage
                {
                    AutoPlay = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled,
                    DecodePixelWidth = (int)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                };
                await animation.SetSourceAsync(stream).AsTask(work.Token);
                if (!work.IsCancellationRequested)
                {
                    PreviewImage.Source = animation;
                    SetPreviewSize($"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0} · GIF · {size}");
                    PreviewState.Text = "";
                }
                return;
            }

            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            };
            using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask(work.Token);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap).AsTask(work.Token);
            if (!work.IsCancellationRequested)
            {
                PreviewImage.Source = source;
                SetPreviewSize($"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0} · {size}");
                PreviewState.Text = "";
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException or InvalidDataException)
        {
            if (!work.IsCancellationRequested)
            {
                PreviewState.Text = "Preview unavailable";
            }
        }
        finally
        {
            if (previewWork == work)
            {
                previewWork = null;
            }
        }
    }

    private async Task LoadTextPreviewAsync(string path, string size, string extension,
        CancellationToken token)
    {
        string format = extension.Length > 1
            ? extension.TrimStart('.').ToUpperInvariant() : "Text";
        SetPreviewSize($"{format} · {size}");
        bool openInTab = IsOpenInEditorTab?.Invoke(path) == true;

        if (inlineBuffers.TryGetValue(path, out TextDocument? dirty) && dirty.IsDirty)
        {
            // Unsaved inline edits win over whatever is on disk. If the file
            // also got opened in an editor tab, the page goes read-only so
            // the two buffers cannot diverge; Save still writes this buffer.
            inlineDocument = dirty;
            inlineNote = openInTab
                ? "Open in editor tab — page is read-only; unsaved inline edits are kept."
                : inlineSaving ? "Saving…" : null;
            SetPreviewText(ToInlineText(dirty.Text), readOnly: openInTab || inlineSaving, path);
            return;
        }
        inlineBuffers.Remove(path);

        if (openInTab)
        {
            inlineNote = "Open in editor tab — edit there.";
            await ShowReadOnlyTextAsync(path, size, format, token);
            return;
        }

        try
        {
            TextDocument document = await Task.Run(() => TextDocument.OpenAsync(path), token);
            token.ThrowIfCancellationRequested();
            inlineDocument = document;
            inlineNote = null;
            SetPreviewText(ToInlineText(document.Text), readOnly: false, path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            // Binary, over 1 MiB, mixed line endings, unreadable: show the
            // truncated read-only preview instead of editing.
            inlineNote = $"Read-only here: {error.Message}";
            await ShowReadOnlyTextAsync(path, size, format, token);
        }
    }

    private async Task ShowReadOnlyTextAsync(string path, string size, string format,
        CancellationToken token)
    {
        try
        {
            (string text, bool truncated) = await Task.Run(() => ReadTextPreview(path), token);
            token.ThrowIfCancellationRequested();
            if (truncated)
            {
                SetPreviewSize($"{format} · {size} · first {MediaDisplay.FileSize(TextPreview.MaximumBytes)} shown");
            }
            SetPreviewText(text, readOnly: true, path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            PreviewState.Text = "Preview unavailable";
            PreviewStatus.Text = inlineNote ?? "";
        }
    }

    private void SetPreviewText(string text, bool readOnly, string path)
    {
        inlineReadOnly = readOnly;
        PreviewText.IsReadOnly = readOnly;
        settingInlineText = true;
        try { PreviewText.Text = text; }
        finally { settingInlineText = false; }
        PreviewTextFrame.Visibility = Visibility.Visible;
        PreviewState.Text = "";
        AutomationProperties.SetName(PreviewText,
            readOnly ? $"Read-only preview of {Path.GetFileName(path)}" : $"Edit {Path.GetFileName(path)}");
        textPositionPath = path;
        RestoreTextPosition(path);
        UpdateInlineStatus();
    }

    private static string ToInlineText(string text) =>
        text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private static (string Text, bool Truncated) ReadTextPreview(string path)
    {
        LocalPaths.RequireOrdinaryPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.SequentialScan);
        bool truncated = file.Length > TextPreview.MaximumBytes;
        byte[] bytes = new byte[(int)Math.Min(file.Length, TextPreview.MaximumBytes)];
        file.ReadExactly(bytes);
        return (TextPreview.Decode(bytes, truncated), truncated);
    }

    // PDFs up to this size preview in the card; larger ones still open in
    // the default app on double-click. Generous next to the text caps
    // because the document is paged, not decoded whole.
    private const long PdfMaximumBytes = 256L * 1024 * 1024;
    private const int PdfWrongPassword = unchecked((int)0x8007052b);

    private async Task LoadPdfPreviewAsync(string path, StorageFile file, long bytes,
        string size, CancellationToken token)
    {
        SetPreviewSize($"PDF \u00b7 {size}");
        if (bytes > PdfMaximumBytes)
        {
            PreviewState.Text =
                $"PDF preview unavailable: larger than {MediaDisplay.FileSize(PdfMaximumBytes)}. Double-click to open it in your PDF app.";
            return;
        }

        PdfDocument document;
        try
        {
            document = await PdfDocument.LoadFromFileAsync(file).AsTask(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (COMException error) when (error.HResult == PdfWrongPassword)
        {
            PreviewState.Text =
                "PDF preview unavailable: password-protected. Double-click to open it in your PDF app.";
            return;
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException)
        {
            PreviewState.Text =
                "PDF preview unavailable: the file could not be read as a PDF. Double-click to open it in your PDF app.";
            return;
        }

        if (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
        }
        if (document.PageCount == 0)
        {
            PreviewState.Text = "PDF preview unavailable: the document has no pages.";
            return;
        }

        pdfDocument = document;
        pdfSize = size;
        pdfPageIndex = 0;
        pdfPageCount = (int)document.PageCount;
        pdfWheelDelta = 0;
        PreviewPdfControls.Visibility = Visibility.Visible;
        UpdatePdfDetails(path);
        await RenderPdfPageAsync();
    }

    internal void ReleasePdfPreview()
    {
        pdfRenderWork?.Cancel();
        pdfRenderWork = null;
        pdfRenderGeneration++;
        pdfDocument = null;
        pdfPageIndex = 0;
        pdfPageCount = 0;
        pdfWheelDelta = 0;
        PreviewPdfControls.Visibility = Visibility.Collapsed;
    }

    private void PreviousPdfPage(object sender, RoutedEventArgs args) => FlipPdfPage(-1);

    private void NextPdfPage(object sender, RoutedEventArgs args) => FlipPdfPage(1);

    private async void FlipPdfPage(int steps)
    {
        if (pdfDocument is null || steps == 0)
        {
            return;
        }
        int target = Math.Clamp(pdfPageIndex + steps, 0, pdfPageCount - 1);
        if (target == pdfPageIndex)
        {
            return;
        }
        pdfPageIndex = target;
        if (previewPath is { } path)
        {
            UpdatePdfDetails(path);
        }
        await RenderPdfPageAsync();
    }

    private void UpdatePdfDetails(string path)
    {
        string page = $"Page {pdfPageIndex + 1} / {pdfPageCount}";
        SetPreviewSize($"PDF \u00b7 {pdfSize} \u00b7 {page}");
        PreviewPdfPage.Text = page;
        PreviewPdfPrevious.IsEnabled = pdfPageIndex > 0;
        PreviewPdfNext.IsEnabled = pdfPageIndex < pdfPageCount - 1;
        AutomationProperties.SetName(PreviewImage,
            $"PDF preview for {Path.GetFileName(path)}, page {pdfPageIndex + 1} of {pdfPageCount}");
    }

    private async Task RenderPdfPageAsync()
    {
        if (pdfDocument is not { } document)
        {
            return;
        }
        pdfRenderWork?.Cancel();
        using var work = new CancellationTokenSource();
        pdfRenderWork = work;
        int generation = ++pdfRenderGeneration;
        int index = pdfPageIndex;
        try
        {
            using PdfPage page = document.GetPage((uint)index);
            pdfPageAspect = page.Size.Width > 0 && page.Size.Height > 0
                ? page.Size.Width / page.Size.Height : 1;
            // Render the long edge at 1600px so the page stays sharp when
            // the card is dragged taller; no re-render on resize.
            const double longEdge = 1600;
            var options = new PdfPageRenderOptions
            {
                BackgroundColor = Microsoft.UI.Colors.White,
                DestinationWidth = (uint)Math.Max(1, Math.Round(
                    pdfPageAspect >= 1 ? longEdge : longEdge * pdfPageAspect)),
                DestinationHeight = (uint)Math.Max(1, Math.Round(
                    pdfPageAspect >= 1 ? longEdge / pdfPageAspect : longEdge)),
            };
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, options).AsTask(work.Token);
            work.Token.ThrowIfCancellationRequested();
            stream.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(work.Token);
            using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(work.Token);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap).AsTask(work.Token);
            if (generation == pdfRenderGeneration && pdfDocument == document &&
                pdfPageIndex == index)
            {
                PreviewImage.Source = source;
                PreviewState.Text = "";
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException)
        {
            if (generation == pdfRenderGeneration && pdfDocument == document)
            {
                PreviewState.Text = "PDF page could not be rendered. Double-click to open it in your PDF app.";
            }
        }
        finally
        {
            if (pdfRenderWork == work)
            {
                pdfRenderWork = null;
            }
        }
    }
}
