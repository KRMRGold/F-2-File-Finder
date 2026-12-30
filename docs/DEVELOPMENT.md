# F-2 development

## 11. Development and Change Record

Use the project's adopted Development State Machine Workflow for substantial implementation work. Keep [design document](DESIGN.md) as the canonical living design document and update it in place. Use Git history for prior revisions; do not create version-suffixed copies.

Maintain the implemented baseline and recorded verification here; technology choices and open work belong in the design document. Keep current behavior distinct from older candidate results.

### Workflow adoption and project-specific application

F-2 initially adopted **Development State Machine Workflow v1.9.2**. This records the version used when the project adopted the workflow; it is not a permanent historical pin. Follow the current canonical workflow in Meta-Modules by default unless a deliberate deviation is recorded here.

Apply the workflow proportionately:

- **S1–S3 — Design and readiness:** maintain [design document](DESIGN.md) as the single canonical design; define observable acceptance checks; resolve scope and architecture contradictions before implementation; identify the current accepted baseline and the exact repository branch before writing.
- **S4 — Implementation:** implement a scoped candidate on the existing branch, preserve the baseline, and assign a separate SemVer sequence to the application code/build artifact. Record exact .NET SDK, Windows App SDK, Windows SDK, project template, and deployment configuration actually selected.
- **S5–S7 — Review, verification, and acceptance:** inspect the candidate diff; run the applicable tests and build/runtime checks; record PASS, FAIL, BLOCKED, or NOT RUN against the exact candidate. Do not treat a scaffold build as proof of navigation or editor behavior.
- **S8–S10 — Repair, maintenance, and next decision:** preserve failed candidate evidence, repair in a new code version, and update a single canonical maintenance record only after the agreed acceptance gate passes.
- **Pause/resume:** use the workflow's §10 checkpoint procedure and the Context Continuity module. Update this design or the existing verification record that best fits the state; do not create per-session checkpoint files.

Load these supporting Meta-Modules at the corresponding development stages rather than duplicating their procedures here:

- Testing and Verification — derive the behavior-to-test map, choose the smallest useful test layers, and record actual execution evidence.
- Code Review and Change Assurance — review candidate diffs, data flow, architecture, scope, failure behavior, and security findings before acceptance.
- Cybersecurity and Secure Engineering — threat-model filesystem access, untrusted filenames/content, path and symbolic-link handling, file writes, dependency provenance, and application boundaries before implementation.
- Sandboxing and Safe Execution — classify and constrain commands, generated code, dependency installation, and test execution before running them.

These are stage-specific supporting modules, not additional workflow versions or permanent pins. Retrieve their current canonical contents when the relevant stage begins.

### Current state

- **Application candidate 0.52.0** targets Windows 11 x64. The viewer is tabbed (normal tabs: click opens/jumps, browsing retitles in place, Alt+Left/Right per-tab history, drag to reorder, eye toggle, per-tab background playback with Play next, controls in slim rows under the media, pop-out remembering its size) and wheel-cycles images, GIFs, audio, video, PDFs, and text/code in one mixed sequence; the text page is the inline editor (Save button, unsaved buffers and caret/scroll kept per file), while the editor pane remains for Markdown preview and Git conflicts. The terminal (Git Bash/PowerShell, chevron menu on **+**) pops out into its own size-remembering window, and its tabs are remembered across restarts (shell, folder, last command, active tab) with lazy, inert restore. Middle-click closes columns and tabs, and named workspaces save column layouts. Releases are source-only (GitHub attaches source archives on publish; no installer) pending the distribution review below. The last full installation test was for 0.18.0.
- Each column has an inline tree, independent history, and an Up button. The workspace uses shared selection and cancellable reads to populate virtualized WinUI lists.
- The browser supports local drive paths. Folder links are labeled and can be activated explicitly to open their resolved target as a new browsing root. To edit a linked file, browse to the original.
- The editor supports multiple buffers and UTF-8 with or without BOM. It wraps lines to fit the resizable pane and prompts before closing a buffer with unsaved changes. Existing LF or CRLF is preserved. Mixed line endings, binary content, and files over the provisional 1 MiB limit are declined. Files without existing line breaks use LF when edited. A save compares Windows file identity and a content fingerprint and stages a same-directory replacement. A concurrent rename in the interval between the final check and replacement remains a limitation.
- The build used .NET SDK 10.0.404, Windows targeting references 10.0.19041.57, installed Windows SDK 10.0.26100.0, Windows SDK Build Tools 10.0.26100.4654, and Windows App SDK 2.7.0. The project is a minimal WinUI desktop scaffold adapted from the installed C# template. The unpackaged Debug build uses the installed .NET 10 runtime. The installer bundles .NET 10 and the Windows App SDK.

### Install on Windows

After building setup, run the generated x64 installer on Windows 11. Setup installs for the current user, adds a Start menu entry, and offers an optional desktop shortcut. Close F-2 before running setup to update it. Uninstall from **Settings → Apps → Installed apps**. Folder history and pins stay in the current Windows user’s local app data. The installer bundles .NET and the Windows App SDK. Install a current Git for Windows separately to use the Git panel.

To rebuild setup, publish the WinUI project as a self-contained Windows x64 Release and build the installer with NSIS 3.13 or newer. From the project folder in PowerShell 7:

```powershell
dotnet publish .\src\F2.App\F2.App.csproj -c Release -r win-x64 --self-contained true -o .\src\F2.App\bin\publish -p:DebugType=None -p:DebugSymbols=false -p:IncludeSourceRevisionInInformationalVersion=false
.\packaging\Build-Installer.ps1 -PublishDirectory .\src\F2.App\bin\publish -MakeNsis (Get-Command makensis.exe).Source -OutputDirectory .\src\F2.App\bin\setup
```

The command above builds a **local test installer** named `F-2-<version>-x64-Local-Setup.exe`. The script copies the compiled WinUI resources from the matching Release build, includes the consolidated [third-party notices](../THIRD_PARTY_NOTICES.md) and restored package license files, and writes a SHA-256 checksum alongside setup. Use a clean publish directory for each release.

#### Distribution candidate (public setup)

F-2's original source is GPL-3.0-or-later; its bundled Microsoft runtime components have separate terms. Public binary distribution requires resolution of the GPL compatibility, corresponding-source and end-user-terms review in [third-party notices](../THIRD_PARTY_NOTICES.md). The published Windows App SDK binaries have redistribution conditions under [the exact 2.7.0 package license](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.0/License), section 3. Preserve existing notices, evaluate the actual payload and required end-user/distributor terms, and obtain qualified review of the contractual terms before public distribution.

Once appropriate end-user terms have been reviewed, supply the plain UTF-8 text file explicitly:

```powershell
.\packaging\Build-Installer.ps1 -PublishDirectory .\src\F2.App\bin\publish -MakeNsis (Get-Command makensis.exe).Source -OutputDirectory .\src\F2.App\bin\setup -ForDistribution -EndUserTermsFile .\path\to\reviewed-end-user-terms.txt
```

This creates the usual `F-2-<version>-x64-Setup.exe` distribution candidate, shows the supplied terms before installation with an acceptance checkbox, rejects silent installation for that candidate, and installs the same terms as `app\END_USER_TERMS.txt`. The path is an example, not an approved agreement. No generic EULA is supplied; a checkbox or the build succeeding does not establish legal compliance.

Before publishing a candidate:

- Inventory the actual packaged and installed files; confirm applicable redistribution grants (including .NET, Windows App SDK and SDK subpackages, Markdig, NSIS and its LZMA module) and all required notices. Keep the original package notices and consolidated notice in the installed `app\ThirdPartyNotices` folder.
- Check that the reviewed terms address the applicable conditions and are shown before installation. Verify declining/cancelling and attempted silent installation do not install files; verify accepting installs the exact reviewed terms and notices.
- Test fresh installation, upgrade, uninstall, application launch and exact file hashes/checksum on Windows 11 x64. Sign the application executable and setup before general distribution. If signing after publish, keep matching build output and release payload.
- Record the exact setup hash, source revision, dependency versions, verification and unresolved conditions. Do not publish a local test installer or a distribution candidate with unresolved required conditions.

Packaging changes are a candidate; the new notice/terms flow has not yet been compiled or exercised on Windows.

### Build and run

On Windows, open **Run → F-2.exe** from the project folder. F-2 restores your open folders, column order, active column, and sort settings after a normal close. On first launch or when none of those folders are available, it opens your Windows user folder. Close F-2 before rebuilding. Each default Debug build updates the executable and its companion files in the same Run folder, so the launch path stays the same.

To build or run checks, use the repository root with the .NET 10 SDK and Windows SDK installed.

~~~powershell
dotnet build .\src\F2.App\F2.App.csproj
dotnet run --project .\src\F2.App\F2.App.csproj
dotnet run --project .\tests\F2.Checks\F2.Checks.csproj
~~~

For everyday operation, see the [usage guide](USAGE.md).

### Verification for 0.52.0
- 0.52.0: drag regression + normal viewer tabs + per-tab history + folder right-click Git/terminal (Alex: file/column dragging gone, undo does not restore a replaced tab file, right-click folder Git actions and open in F-2 terminal, clicking a new file should open a new tab). Drag: IsActiveDragHost gated the whole pane off while the viewer was popped out, killing main-window file/column/marquee drag; now the pane always hosts main-window drags and the preview card hosts only while popped out (docked card events bubble to the pane, no double-fire), drop badge/target keyed on the drag's host instead of pop-out state, stale column drag from a lost release cannot hijack the next press, outbound Windows-drag state cleared before highlight cleanup so it cannot stick. Tabs: explicit pick (tap, double-click/Enter on text, context Open) opens a new tab beside the active one or jumps to the tab already holding the file (Core ViewerTabs.FindTabIndex); an active empty + tab is filled instead (duplicates still possible); arrow-key selection, wheel and Play next keep retitling the active tab. A left press on a previewable row records a pending pick so the selection render that fires before the tap defers instead of retitling first; dragging the file clears the pick (viewer stays put). Per-tab back/forward history (Core ViewerTabHistory, parallel list, session-only, capped 50, rename/move rebases it, background Play-next pushes it): Alt+Left/Right in the pane and preview card, excluded from the text page/terminal/Git/path/search inputs so word jumps survive; column folder expand/collapse and media seek ignore Alt. Right-click: folder/blank-space menus gain Open in F-2 terminal (always a new piped tab in that folder, panel shown or pop-out raised, running tabs untouched; files get the containing-folder variant) and a Git submenu when the folder is in a repository (Open Git panel here; Fetch/Pull/Push only when approved, loading that repo's reviewed status first and reusing the panel confirmations and guards; unapproved repos land on Enable Git). Disappeared-features audit (USAGE vs code, all XAML handlers wired) fixed in passing: Markdown editor/live preview had no entry point since the inline page took double-click — file menu gains Open in editor for text files, USAGE embed examples corrected to in-folder paths; Forget this repository now also offered when approval is replaced/invalid (pending root); conflicted files in Changes show their diff preview again; terminal dock-back re-inserts at the original child index so the resize thumb is not covered. Audit findings left unfixed: Git row markers only load after Git is opened and can go stale while browsing (needs a loading policy decision), Ctrl+S with focus on a viewer tab/button can save both inline page and editor tab. Core checks added: FindTabIndex, history walk/forward-drop/rebase/cap. Compile-read only on Linux (no .NET SDK); Alex's Windows check pending: drag files and reorder columns with viewer docked and popped out, click files (new tabs, re-click jumps, + then click fills/duplicates), arrow/wheel through a folder (one tab retitles), Alt+Left/Right after wheeling (and Alt+arrows still word-jump in a note), right-click folder Open in F-2 terminal (new tab, dev server untouched), right-click repo folder Git Fetch/Pull/Push confirmations, unapproved repo menu.

### Verification for 0.51.0
- 0.51.0: ordering fixes from menu/top-bar review (Alex approved). Top bar regrouped: Back/Forward/Refresh | Path+Search | Pins/Workspaces | New/New column | Choose folder (separated) | Undo/Redo | Git/Terminal/Viewer | Recycle Bin, group spacing via margins. File menu Explorer order: Open block, clipboard (Cut/Copy/Copy path(s) new/Paste into folder), outputs (Extract/Shortcut/Compress/Pin folder — pin moved out of the open block), Rename, separator, Delete, Properties. Viewer menu: Mute+Speed grouped after Loop/Autoplay/Play next. Tab right-click menus added: viewer (Close/Close others/Pop out or Dock), terminal (Close/Close others/Restart, restart refactored per-session), editor (Close/Close others, dirty prompts per tab). Empty-area menu unchanged. Compile-read only on Linux; Alex Windows check pending: toolbar order/fit at narrow width, file menu order + Copy path paste, pin from folder menu, viewer menu grouping, tab menus incl. close-others with playing media/running terminal/dirty editor tabs.
- 0.50.0: viewer hover popups removed (Alex: annoying but needed — put them in the right-click menu, minimal text). Tooltips stripped from the media frame and control rows; the existing preview right-click menu now leads with short controls (media: Play/Pause, -10s, +10s, Loop/Autoplay/Play next/Mute checked toggles synced with the row buttons, Speed submenu; PDF: Previous/Next page) before Open with…/Open in default app. Text page right-click returns to the TextBox menu (spellcheck/paste) instead of the file menu. Tab/header icon tooltips kept. USAGE notes closing tabs does not clear file undo (Alex confirmed undo works on closed tabs). Compile-read only on Linux; Alex Windows check pending: hover viewer (nothing pops), right-click video (menu state matches toggles, speed applies), right-click PDF/image, right-click text (spellcheck menu), pop-out right-click.

### Verification for 0.49.0
- 0.49.0: terminal tabs remembered (Alex: "Terminal tabs need to be remembered"). Each tab's shell kind, current folder (tracked from the prompt sentinel, so a typed cd counts), and last command, plus the active tab index, persist in LocalApplicationData F-2/terminal-tabs.json (pure tolerant JSON in F2.Core TerminalTabStore, mirroring ViewerTabs: order/duplicates kept, folderless entries skipped, unknown shells default to Git Bash, active clamped, capped at 20 tabs / 2000-char commands; core checks added). Saved on tab create/activate/close, folder change, command send, shell start (folder/shell fallback), and shutdown. Restore is lazy and inert: launching F-2 spawns no shells and re-runs nothing; restored sessions exist unstarted, the active tab's shell starts when the terminal panel first opens or pops out, other tabs start on first selection, in their remembered folder (missing folder falls back to the active folder/profile at start). The remembered last command seeds Restart and Up-arrow history for that tab, so a dev server is one Restart click after relaunch; log scrollback and input drafts are not remembered. Closing every tab persists an empty list. Compile-read only on Linux (no .NET SDK), XAML untouched; Alex's Windows check pending: open two tabs (one Git Bash in a project folder after running a command, one PowerShell elsewhere), select the second, restart F-2, open the terminal (both tabs back, second active, shells only start then, folders right), Restart re-runs the remembered command, cd somewhere and restart again (new folder kept), close all tabs and restart (no tabs, opening creates one).

### Verification for 0.48.1
- 0.48.1: pop-outs remember their size (Alex: pop-outs should keep their size, remember what the last size was). Viewer and terminal pop-out windows each persist their last size in LocalApplicationData F-2/viewer-popout.txt and F-2/terminal-popout.txt ("width|height" physical pixels, tolerant parse, defaults 900x640 viewer / 900x420 terminal on first pop-out), restored on the next pop-out including across restarts, independent of docked sizes. Shared helper in BrowserPane.PopOut.cs: AppWindow.Changed (DidSizeChange) saves debounced 500ms, and a Closed handler subscribed before the dock-back handler saves the final size on dock-back, pop-out x, card x while out, and app shutdown (all shutdown paths close the pop-out window). Restore clamps to minimums (viewer 360x300, terminal 420x260), absolute maximums, and the display work area via DisplayArea.GetFromWindowId so a size remembered on a bigger monitor fits a smaller one. Maximized/minimized sizes are not saved (OverlappedPresenter state check), so the last restored size survives a maximize. Size only, not position: restoring position risks landing off-screen when monitors change. Compile-read only on Linux, XAML untouched; Alex's Windows check pending: resize each pop-out, dock back and pop out again (same size), restart F-2 and pop out (same size), close F-2 with a pop-out open at a new size and relaunch (size kept), maximize then dock back (next pop-out is the pre-maximize size, not full-screen), docked sizes unchanged by pop-out resizes.

### Verification for 0.48.0
- 0.48.0: viewer details column removed (Alex picked mocked option A: controls under media, so the card can get smaller). The card is single-column in every dock and the pop-out: tab header row, media frame filling the rest, then slim control rows under it - playback row (play/-10s/+10s/seek+loop handles/time) and an action row (Autoplay/Loop/Play next/speed/mute+volume or PDF page controls left, type/size + status middle, Save/Open with right). Rows collapse when irrelevant (image/text/PDF show only the action row; empty tab shows no control rows). On a narrow card (<384px) with media shown, size/status and Save/Open with drop to a second action line instead of clipping; volume slider 40->32. Name is the tab title (dirty dot there too); type/size shows in the action row and in the active tab's tooltip with the full path; drag-out copy moved from the old name text to the size text (image/video drag unchanged); long status notes truncate with the full text as tooltip. Wheel-cycling zone updated: control rows under the media cycle like the details did (buttons/sliders consume their own wheel), side strips/center rules and dead top/bottom letterbox unchanged. Dock layout switching for details deleted; dock position/resize/persistence format unchanged, stored sizes still valid. Minimums: side width stays 280 (toggle row now fits it with the narrower volume slider and the wrap), bottom height minimum 158 with media rows shown / 110 otherwise (was 90 with a 169 media minimum); default bottom height 201->248 so the media is not squeezed by the rows under it (a remembered height is kept as-is). Compile-read only on Linux, XAML parses; Alex's Windows check pending: each dock + pop-out with song/video/note/image/PDF/empty tab, shrink side dock to minimum and bottom dock to minimum in each kind, narrow-card second action line, tab tooltip type/size, drag size text to copy, wheel over control rows vs buttons, Save/status visibility for dirty and read-only notes.
### Verification for 0.47.2
- 0.47.2: Alex reported no wheel file-cycling on videos at all in the pop-out (0.47.1 gate too strict: a video filling the frame has no side strips). Image/video/audio centers cycle files again, side strips (level with the content) and details cycle, top/bottom letterbox still does not; text page scroll and PDF page flip unchanged. 0.47.1: Alex reported the whole black area around the viewer content (including above the note/tabs) wheel-cycled files, and the tab strip scrollbar was in the way. Wheel cycling now only happens on the left/right black strips beside the content rectangle (text page bounds; aspect-fit image/PDF/video) and over the details panel; top/bottom letterbox, over the content itself, and card padding consume the wheel without cycling. Audio/unknown-size images have no content rectangle, so their frame still cycles as before. Viewer and terminal tab strips hide their scrollbar (HorizontalScrollBarVisibility=Hidden, still scrollable) and translate mouse wheel to sideways scrolling. Compile-read only on Linux; Alex's Windows check pending: wheel above/below a note, image and video does not cycle, side strips and details still do, text/PDF wheel unchanged, many tabs reachable by wheel over the tab row (viewer and terminal), side-dock tall card same zones.
- 0.47.0: per-tab media sessions (Alex: going to another tab stops videos/music and undoes their settings; chose keep playing in background tab, settings kept). Each viewer tab slot owns a ViewerMediaSession (MediaPlayer, path, loop on/region, speed, last position) in a list parallel to viewerTabs; the card surface (MediaPlayerElement) attaches to the active tab's player only, background players keep playing detached. Switching tabs (including to text/image/PDF/empty) detaches the surface without stopping anything; switching back reattaches the same player with position/loop/speed intact and controls synced to that tab. This supersedes the 0.37 per-file loop/speed reset across tab switches only: loading a different file into a tab (click/wheel/advance) still disposes that tab's session and resets loop off / speed 1x. Volume/mute/Autoplay/Play next stay global (volume/mute apply to all sessions). The 100ms timer services every session's loop-region jump; MediaEnded is per session (loop never advances; Play next advances that tab, background tabs retitle and keep playing without touching selection or the shown tab; active/hidden advance keeps the 0.45 selection-sync/no-reopen behavior). Playing dot on tabs with playing media; eye dot = any session playing while hidden. Closing a tab stops/disposes its player; hiding (eye/card x, including popped-out x docking back hidden) stops nothing; app Stop disposes all. Reorder and rename/move keep the session with its tab; duplicate tabs on one file are independent players (loaded-tab index tracked so switching between duplicates reattaches the right player). Compile-read only on Linux, not compiled or run; Alex's Windows check pending: two songs playing at once in two tabs, video tab keeps audio in background and picture resumes on return, loop region loops in background, Play-next advances a background tab (retitle + dot), close a playing tab stops only it, eye/tab dots, controls reflect the active tab after switches, pop-out with background playback.
- 0.46.1: Alex reported dragged viewer tabs move with the mouse but do not stay - PointerCanceled/PointerCaptureLost around release now commit the drop (Escape remains the only cancel, commit idempotent, insert recomputed from release position). 0.46.0: drag viewer tabs to reorder (Alex asked). Press+move past 6px drags the tab+close pair (translucent, raised), other tabs shift live to show the drop slot, release commits and persists order; plain click still switches, drag release never switches (inactive tab stays inactive), x/middle-click close unaffected, empty tabs draggable, active index follows its tab, Escape/cancel restores, strip auto-scrolls near edges on pointer movement. RefreshViewerTabs is suspended mid-drag so capture is not lost. Viewer tabs only; terminal tabs could follow. Compile-read only; Alex check: drag across neighbors both ways, drag inactive tab, click still switches, order survives restart, many-tabs strip edge scroll, popped-out drag. 0.45.0: eye viewer toggle in the toolbar beside the terminal icon (Git, >_, eye; Alex picked the eye from mocked iterations). Segoe Fluent E7B3 (View) 27x27 ToggleButton, checked while the viewer is shown or popped out (state synced centrally in ApplyPreviewDock + playback updates, tooltip Viewer/Hide viewer/Viewer (popped out)). Click hides like the card x or shows the active tab (empty New tab when no tabs); popped out, click brings the window forward like the terminal toggle. Hiding now keeps the loaded tab loaded instead of unloading it, so media keeps playing while hidden with a dot on the eye (terminal running-dot pattern), Play-next advance while hidden loads the next file without reopening, and reopening the same tab does not restart playback or lose caret/scroll; card x while popped out still docks back hidden and unloads. Compile-read only on Linux; Alex check: eye beside terminal, toggle open/closed, hide mid-song (keeps playing, dot shows, advance stays hidden), reopen same tab mid-song, eye with no tabs, pop-out then eye brings forward, toolbar fit at narrow width.
- 0.44.1: Alex reported clicking the video does not play/pause when the viewer is popped out. Cause: file-drag pointer handlers live on BrowserPane, and the reparented PreviewCard no longer bubbles to it. The same handlers now also attach to PreviewCard, gated so the pane acts only docked and the card only popped out (no double-fire); press point, drag threshold, pointer capture and out-of-bounds are sender-relative, so drag-media-out to Windows still works from the pop-out, while drop-target/badge stay main-window-only. Compile-read only; Alex check: click video in pop-out toggles, double-click opens without double-toggle, drag video out of pop-out copies, docked click/drag unchanged.

- 0.44.0: play-next clarified (Alex: no play previous/next buttons; play next means autoplay the next video or song). Previous/next icon buttons and their handlers/enable-state removed; playback row back to Play, -10s, +10s, seek, time with 5px spacing. New "Play next" toggle beside Autoplay/Loop (tooltip "When a song/video ends, play the next one in the folder"), persisted in LocalApplicationData F-2/play-next.txt as explicit on/off, default ON when absent (advance used to ride on Autoplay, and Alex asked for the feature). MediaEnded advances to the next audio/video in the folder (active tab retitles, starts playing, selection follows when listed, no wrap, no next file stops) only when Play next is on and Loop is off (whole or region); Autoplay now only starts playback on manual selection and no longer gates advance. Row 2 fit trims for the extra toggle: Autoplay/Loop/Play next padding 5->4, speed min-width 46->42, volume slider 52->40. Compile-read only on Linux, not compiled or run; Alex's Windows check pending: no prev/next buttons, Play next on by default and remembered after toggling off/on across restart, song/video end advances with Autoplay off, Loop on prevents advance, last file stops, row 2 fit in narrow side dock.
- 0.43.1: + button moved inside the tab strip right after the last tab, same spot as the terminal's +. 0.43.0: viewer tab model reworked to slots like terminal sessions (Alex: clicking a file doesn't need to open a new tab, it can open in that tab; + for another tab, like the terminal). Clicking/selecting/arrowing/double-clicking a previewable file now loads it into the active tab (retitles it), never creating or activating another tab, duplicates allowed; with no tab, one is created. New + button in the tab/header row (after the scrolling tab strip, before pop-out/dock/x; tooltip "New viewer tab") creates and activates an empty "New tab" showing "Click a file to open it in this tab" with details cleared, Save hidden, Open with disabled, playback/PDF controls hidden, media stopped, pop-out title "Viewer — F-2" (empty tabs can pop out and dock back visible); + while the active tab is already empty is a no-op. Switching tabs loads that tab's file (or the empty state); wheel/play-next/autoplay retitle the active tab as before; closing active activates the neighbor (possibly empty), closing the last hides the viewer; loading a different file over a dirty buffer keeps it with a notice unless another tab still holds that file. Right-click/Ctrl/Shift/folder clicks never change tabs; card x hides with tabs kept and clicking a file reopens into the active tab. Persistence: only non-empty tab paths saved, active mapped to the last non-empty tab at/before an empty active (else first); duplicates now preserved on read in both the object format and the old bare-array pinned format (Core ViewerTabs dedupe removed); rename/move rebases every matching tab, skipping empty ones. Core checks updated: duplicates preserved in both formats. Compile-read only on Linux, not compiled or run; Alex's Windows check pending: click through a folder (one tab retitles, no new tabs), + then click a file (second tab fills), + twice (no empty pileup), click a file already in another tab (active tab duplicates it, other tab untouched), empty-tab close/middle-click, close active onto an empty neighbor, dirty file replaced by a click (notice, edits kept), restart (non-empty tabs + active restored, empty tab gone), pop out an empty tab and dock back, narrow side-dock header row fit with +.
- 0.42.3: Alex showed pop-out/dock/x below the header (tab) row - the whole button group now sits at the right end of the tab/header row in every dock and in the pop-out. 0.42.2: Alex built 0.42.1 and showed the pop-out button sitting above the dock/x buttons (tab row) - moved into the card button row so pop-out, dock and x are on the same level in one row. 0.42.1: build fix - Alex's Windows build of 0.42.0 failed CS0103 InputKeyboardSource (missing using Microsoft.UI.Input in BrowserPane.Preview.cs, from the 0.40 card Ctrl+S handler) plus XAML WMC9999 fallout; core checks all passed including viewer tabs/positions. 0.42.0: viewer pop-out restored, adapted to normal tabs (Alex clarified he could not find the 0.40 button beside the dock button and asked for it back on the same row). The pop-out button (E8A7, same style as the terminal's) sits at the right end of the viewer tab bar row, always visible while the tab strip scrolls beside it, tooltip "Pop out viewer" / "Dock viewer back". It reparents the same PreviewCard into a 900x640 window titled with the shown filename (title follows tab/file changes), so normal tabs, inline buffer/caret, playback and PDF state survive; caret focus is restored after popping out mid-edit. Wide layout inside the pop-out regardless of dock; main-window card space and side columns collapse, dock menu disabled and resize thumbs hidden while out, previewDock/sizes untouched so dock-back restores the exact dock, size and child z-order (thumbs stay above the card). Closing the pop-out window or pressing the button again docks back visible; card x or closing the last tab while out docks back hidden with dismissed rules intact. Clicking files in the main window updates the pop-out without stealing focus; double-click/Enter on text activates it for the caret. Main-window close (both paths) and BrowserPane.Stop close the pop-out after the existing dirty/terminal prompts. Pop-out not remembered across restarts. Normal tabs unchanged. Compile-read only on Linux; Alex's Windows check pending: button visible at the right end of the tab row with many tabs open, pop out mid-song and mid-edit (playback/caret survive), click files in main window (pop-out updates, focus stays), double-click text (pop-out comes forward), close orders (pop-out x, button dock-back, card x while out, last tab while out, main close with pop-out open), dock back to bottom/left/right with resize thumbs working, side-dock tab row fit.

### Verification for 0.41.0

- 0.41.0: viewer tabs reworked to normal tabs like the terminal, and the viewer pop-out removed (Alex: pinned tabs should just act like normal tabs; no pop-out button on the viewer). No pin button, no browse slot: clicking/selecting a previewable file opens its tab or activates the existing one (browsing a folder adds tabs), arrowing likewise, right-click still never opens/switches/closes, Ctrl/Shift multi-select opens nothing, folders/non-previewable leave the viewer alone, card x hides the viewer with tabs kept and clicking a file reopens it on its tab, double-click/Enter on text opens/activates the tab and puts the caret in. Wheel cycling and play next/previous/autoplay advance change the active tab's file in place (tab retitles; duplicates possible only that way, dropped on next read from disk; clicking a file activates its first tab). Closing the active tab activates its right neighbor else left; closing the last tab hides the viewer; closing a dirty tab keeps the buffer with a notice. Open tabs + active index persist in LocalApplicationData F-2/viewer-tabs.json (new object format; the old bare-array pinned format migrates, missing files skipped, viewer does not auto-open on launch); rename/move rebases tabs; caret/scroll memory unchanged. Pop-out button, window code and shutdown hooks removed (terminal pop-out untouched); the card-scoped Ctrl+S handler stays because it saves the inline page when focus is on a tab/button inside the card, which the main-window accelerator does not route to the page. Core checks updated: tab round-trip with active index, old-format migration, corrupt JSON, dedupe with active following its file, active clamping. Compile-read only on Linux; Alex's Windows check pending: click through a folder (tabs accumulate, no duplicates on re-click), arrow-key tab opening, Ctrl/Shift-click and right-click opening nothing, wheel/next retitling the active tab, close active/last/dirty tabs, x then click to reopen, restart tab restore without the viewer auto-opening, dock menu still working, no pop-out button.

### Verification for 0.40.0

- 0.40.0: play next/previous plus viewer pop-out (Alex asked for both, like the terminal). Previous/next icon buttons in the playback row jump to the previous/next audio-or-video file in the shown file's folder in current column list order (reusing the wheel sequence stepping with non-media blanked out; folder-by-name order when no column lists the file, e.g. a pinned tab from a closed folder), skipping images/text/PDFs, no wrap, buttons disabled at the ends. The target loads in the browse slot (a pinned media tab stays pinned) and starts playing even with Autoplay off; column selection follows when the target is listed. Autoplay advance: natural MediaEnded with Loop off and Autoplay on plays the next media; Loop whole-file or region never advances; player-identity check guards double-advance. Viewer pop-out: button beside the dock button reparents the same PreviewCard into its own 900x640 window (title is the shown filename) so tabs, inline buffer/caret, playback and PDF state survive; wide layout inside the pop-out, main-window card space collapses, dock menu and resize thumbs disabled/hidden while out. Closing the pop-out or pressing the button again docks back to the exact previous dock/size/z-order; card x while popped out docks back hidden with dismissed rules intact; clicking files in the main window updates the pop-out without stealing focus (explicit double-click/Enter on text brings it forward for the caret); closing the main window closes the pop-out after the existing dirty/terminal prompts. Pop-out not remembered across restarts. Compile-read only on Linux; Alex's Windows check pending: next/prev through a mixed folder and at the ends, autoplay advance at song end, Loop preventing advance, pop out mid-song and mid-edit (caret/playback survive), close orders (pop-out x, button dock-back, card x while out, main window close with pop-out open), dock back to side/bottom, resize thumbs after dock-back, narrow side-dock playback row fit with the two new buttons.

### Verification for 0.39.0

- 0.39.0: pinned viewer tabs plus one browse slot (Alex picked design A to replace the sticky-notes app). Tab bar at the top of the preview card (always shown while the card is open, 27px; bottom-dock default height grew 170 to 201 to fit it): pin button toggles the shown file as a pinned tab, pinned tabs show filename + dirty dot with x and middle-click close, browse slot is italic/dimmed with no x, active tab highlighted. Clicking files in the columns goes to the browse slot; clicking a pinned tab shows it without changing selection; wheel cycling only in the browse slot (text scroll and PDF page flip still work pinned). Closing the active pinned tab falls back to the browse file, else the next pinned tab, else hides the card; dirty buffers are kept with a notice. Pinned paths persist in LocalApplicationData F-2/viewer-tabs.json (restored as a list only, missing files skipped, viewer does not auto-open on launch). Text caret + scroll persist per file in F-2/viewer-positions.json (200-entry cap, most-recent first), captured on switch/hide and debounced on caret/scroll change, restored after load (scroll via the text box's inner ScrollViewer after layout; caret restore is the fallback). Core serialization in src/F2.Core/ViewerTabs.cs with checks (round-trip, corrupt JSON, dedupe, cap, most-recent upsert). Compile-read only on Linux; Alex's Windows check pending: pin todo, browse other files, tab back, restart restore, caret/scroll restore, middle-click close, dirty tab close, side-dock tab bar fit.

### Verification for 0.38.0

- 0.38.0: viewer click fixes after Alex reported notes sometimes opening and sometimes not, clicking back to a note closing the viewer, and right-clicking closing it. The viewer now only closes via its x (selecting folders/non-previewable files or deselecting leaves it), right-click selection does not switch or close it, and clicking the same file after x reopens it (dismissed-path state stops re-renders reopening it immediately). Terminal log collapses blank-line runs to one blank line (Alex saw ~two blank enters after every command), with a core check across chunks and around the prompt sentinel. Compile-read only on Linux; Alex's Windows build and hands-on click check pending.

### Verification for 0.37.8

- 0.37.8: double-click/Enter on a text file focuses the inline editor page instead of popping the editor pane up (Alex: editor weirdness, don't need it anymore); preview context menu's Open in editor removed. Editor pane code kept for Git conflict resolution; Markdown preview kept as a possible future option near Open with. Conflicted files still open the resolve editor.
- 0.37.7: a little more space between the +10s button and the seek bar (7px extra margin).
- 0.37.6: loop lines sit flush with the seek track ends (inset 10px to 2px; Alex said they did not look like start/end), and the Save/Open with row moved beneath the Autoplay/Loop/speed/volume row.
- 0.37.5: loop handles are straight vertical lines instead of brackets (Alex's call after seeing them); 11px invisible hit area kept around the 3px line, labels/shade/dimming unchanged.
- Alex's 0.37.3 build failed on a doubled `System.Globalization.System.Globalization` prefix from a careless sed (plus XAML fallout); core checks all passed. 0.37.4 fixes the prefix.
- 0.37.3 (Alex picked mock A): loop handles are now bracket-shaped with the region shaded and start/end times labeled under the brackets (labels only while a region is set; brackets dim while Loop is off); speed is a dropdown menu (0.5×–2×, check on current) opening below the Autoplay/Loop row instead of click-to-cycle. Seek host grew to 40px for the labels.
- 0.37.2 fixes the toolbar stretch column: the folder path bar now stretches up to the + (new file/folder) button, then the choose-folder button, instead of the + column stretching and leaving a gap (Alex spotted it running 0.37.1).
- Alex's first Windows build of the 0.34–0.37 run (2026-12-25, from 0.33.2) failed with 22 errors: `Path` ambiguous again in BrowserPane.Preview.cs (unused Shapes using), `PointerPressedEvent` unqualified in MainWindow, `PdfDocument.Dispose` not existing in the projection, `Windows.UI.Colors` wrong namespace, a XAML compiler fallout, and a duplicate `replaced` local in the checks. 0.37.1 fixes all of them; rebuild pending.

- Written by Muse on a Linux machine, where the WinUI app cannot build or run and no .NET SDK was available for the core checks. Alex approved preview-docking mockups on 2026-12-24 with one change: the dock button opens a Bottom/Left/Right menu (check on current) instead of cycling.
- 0.37.0 is preview controls v3, designed with Alex on 2026-12-24: loop region handles drag on the seek bar itself (no [ ] or clear buttons; handles at the ends mean whole file, I/O snap to the playhead), -10s/+10s skip buttons and Left/Right 5-second arrows, a speed cycle button (1/1.25/1.5/2/0.5/0.75×), and a mute toggle that leaves the volume slider alone. Loop and speed are opt-in per file: switching files clears the region, turns Loop off and resets speed; hide/show and docking keep them. Not yet built on Windows. Needs Alex's pass: drag both handles on a video and an audio file (seek thumb still draggable, region loops, jump feel at the end handle), scroll to another file and confirm region/Loop/speed reset, skip buttons and arrows, speed cycle, mute/unmute restoring level, and the controls row fitting the narrow side dock.
- 0.36.1 adds click-to-play/pause on the audio/video surface: a press-release without moving toggles playback, moving past the drag threshold still copies the file, and the second click of a double-click-open does not toggle again. Not yet built on Windows; check click, drag-copy, and double-click on a video and an audio file.
- 0.36.0 docks the preview card bottom (as before), left, or right beside the columns: one card element moved by grid position so inline buffers, playback, and PDF state survive; side docks are tall with details under the media, black side strips still cycle files, inner-edge drag resizes width (minimum 280), and dock/width/bottom height are remembered in `preview-dock.txt`. Git and terminal stay bottom; the editor pane is unaffected. It has not been built on Windows yet. Needs Alex's pass: `dotnet build ./src/F2.App/F2.App.csproj` and `dotnet run --project ./tests/F2.Checks/F2.Checks.csproj` (forward slashes in Git Bash), then dock each way with text, an image, a PDF, and audio playing, resize the side width, relaunch and confirm the dock is remembered, open the editor pane with a side dock, and confirm Git/terminal still open along the bottom.

### Verification for 0.35.0

- Written by Muse on a Linux machine, where the WinUI app cannot build or run and no .NET SDK was available for the core checks. Alex asked on 2026-12-24 whether the viewer could open PDFs (it could not) and approved adding PDF preview to the mixed wheel sequence.
- 0.35.0 renders PDF pages in the preview card with the built-in Windows.Data.Pdf API (no new dependency): page in the black frame, Page x / y with previous/next buttons, wheel over the page flips pages and stops at the ends, wheel on the black sides/details cycles files, double-click opens the default PDF app (including from a column, which no longer tries the text editor first), and password-protected/corrupt/zero-page/over-256 MB PDFs show a note in the card. It has not been built on Windows yet. Needs Alex's pass: `dotnet build ./src/F2.App/F2.App.csproj` and `dotnet run --project ./tests/F2.Checks/F2.Checks.csproj` (forward slashes in Git Bash), then select a multi-page PDF, wheel over the page vs the black sides, flip with the buttons, try a password-protected and a corrupt PDF, double-click into the default app, and wheel through a mixed folder containing a PDF.

### Verification for 0.34.0

- Written by Muse on a Linux machine, where the WinUI app cannot build or run and no .NET SDK was available for the core checks. Alex picked these three on 2026-12-24 from a difficulty-ranked list: middle-click to close, workspaces, and terminal pop-out (preview docking and tearing out other panels were explicitly left for later).
- 0.34.0 adds middle-click close for column headers, editor tab headers, and terminal tabs (existing close flows and prompts); named workspaces saving column folders/sorts/active column to `workspaces.json` with missing folders skipped on switch; and a terminal pop-out window that reparents the same panel so sessions keep running, docking back on close. It has not been built on Windows yet. Needs Alex's pass: `dotnet build ./src/F2.App/F2.App.csproj` and `dotnet run --project ./tests/F2.Checks/F2.Checks.csproj` (forward slashes in Git Bash), then middle-click a column, a dirty editor tab, and a running terminal tab (prompts intact, last column stays), save/switch/delete a workspace including one whose folder was deleted, pop the terminal out with a dev server running, and close the pop-out and the main window in both orders.

### Verification for 0.31.1

- Verified the local upgrade and launch. All 553 installed files matched the Release payload. The 32 px icons extracted from the Debug and installed executables, setup and uninstaller matched the project icon. The Start menu shortcut uses the installed executable.
- Local installer SHA-256 was 71633d6c5c7611679ead816742705d2927eef962f9a63d319b77fac2a98859e9.

### Verification for 0.31.0

- Debug build passed without warnings or errors. `dotnet run --project tests/F2.Checks/F2.Checks.csproj -- --commit-review --local` passed 143 checks using a disposable local remote. Coverage includes stale status, partial staging, outgoing commit subjects and publishing two commits.
- Checked individual and batch review in Windows, including Stage all, switching repositories with a draft, canceling without staging, and the compact window layout. No live remote was used.

### Verification for 0.30.0

- Debug build passed with no warnings or errors. All 139 checks passed, including hour-long playback formatting and file sizes.
- In the Windows viewer, verified PNG dimensions and size, MP3 and MP4 playback clocks, and autoplay across file changes and a restart. Turning autoplay off kept the current track playing and opened the next video paused.

### Verification for 0.29.0

- Windows x64 Debug build passed with zero warnings and errors. All 136 checks passed, including Markdown path handling, supported formats and redirect validation.
- Verified PNG, SVG, animated GIF, local MP4 and WAV playback controls, scrolling, a missing image, live edits and hiding and reopening the preview in F-2. Verified the public repository MP4 loaded on request, stayed paused until Play and supported seeking. The separate GitHub attachment URL returned HTTP 404 without browser authentication. Use the [local walkthrough](../media/F2-Walkthrough.mp4) when working offline.

### Verification for 0.28.0

- Windows x64 Debug build passed with zero warnings and errors. All 131 existing checks passed.
- With nine hidden repositories the menu opened below its button at default and minimum Git panel heights. Dragging selected three repositories and a reverse drag cleared two. Clicking cleared the remaining selection. Sustained edge scrolling was not tested.

### Verification for 0.27.0

- Windows x64 Debug build passed with zero warnings and errors. All 131 checks passed, including saved approvals, replacement metadata, locked records, mixed batch results, filtering and retention.
- A previously approved repository showed **Review** on a fresh launch. A push selection with no outgoing commits skipped locally. The batch log reopened with its reason and the issues filter worked. No network sync was run. The original intermittent setup prompt was not reproduced.

### Verification for 0.26.0

- Windows x64 Debug built with zero warnings or errors. All 123 standard checks passed, including missing Git folders, absent markers, returning worktrees and invalid paths.
- Verified first-click address selection, second-click caret placement and repeated clipboard notifications clearing without leaving a status row. Delete → Undo → Redo → Undo restored a disposable file with the same SHA-256 after each restore.
- A disposable Git marker disappeared and returned on refresh. Batch Pull and Push were disabled for the missing selection. Both removal dialogs were canceled to preserve registrations. Actual approval removal, disconnected drives and access-denied cases remain unverified in the UI.
- The self-contained Release payload launched and the NSIS setup checksum matched. Installation and uninstallation were not run. External MP4 drop testing remains blocked because Windows UI automation rejected a drag ending over the separate receiver window.

### Verification for 0.25.2

- Windows x64 Debug built with zero warnings and errors. All 118 checks passed, including ZIP round trips, collision handling, download markers, blocked parent paths, cleanup and Windows shortcut targets.
- Verified toolbar Undo and Redo on a rename, the file menu and native Properties dialog. Dragging an MP4 frame onto a folder in F-2 produced a copy with the same SHA-256 hash. The initial native drag attempt in 0.25.1 produced no copy, so video now uses the file-row drag path.
- External video drops, Recycle Bin history replay and the installer were not tested on this build.

### Verification for 0.24.1

- Windows x64 Debug built with zero warnings or errors. All 111 standard checks passed.
- Verified video playback beside the controls, audio seeking, both Open with entry points, GIF animation, and wheel browsing from GIF to video to audio.

### Previous candidate verification

These historical checks are retained for their stated versions; they do not establish that the current candidate has been retested.

<details>
<summary>Verification history (0.1.3–0.24.0)</summary>

### Verification for 0.1.3

- **PASS — Build.** The restored x64 Debug build completed with zero warnings and zero errors. The sandbox used cached NuGet packages and explicit Windows SDK paths.
- **PASS — Core checks.** All 51 assertions passed for navigation state and history, immediate listing and cancellation, 10,000-entry enumeration, multi-buffer state, UTF-8 and line-ending round trips, rejected formats, and save protection for files edited, replaced, or removed externally. One enumeration run measured 2 ms to the first batch and 10 ms for all entries on a disposable local directory.
- **PASS — Windows UI smoke.** The 0.1.2 walkthrough covered tree selection, Enter activation, explicit collapse across mode changes, three-level Columns navigation, keyboard folder selection, back navigation, and a 10,000-entry listing in both views. Edited and switched between two tabs, cancelled tab and window close prompts, verified Ctrl+S bytes on disk, and confirmed that a save conflict kept both the disk content and unsaved text. On 0.1.3, repeated folder opening and verified keyboard multi-selection, its count, and focused-file opening.
- **NOT RUN — Extended checks.** Performance profiling across filesystem and display configurations, Windows picker integration, live link traversal, denied-access fixtures, and deployment on other machines or architectures.

### Verification for 0.2.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 51 assertions passed, including a single batch for a small folder, cancellation after the first batch, and complete 10,000-entry enumeration.
- **PASS — Windows UI smoke.** Clicked a tree row to expand and collapse it without moving the active path. Opened a text file containing long lines and an unbroken token, dragged the slimmer editor divider, and observed the text rewrap. Opened two levels in Columns and verified that the new column scrolled into view beside the editor.
- Fast directory reads no longer animate new rows or show a temporary loading message. The browser shows loading feedback after about 180 ms for folders still reading. The editor displays the new document once its contents are ready. Perceived latency has not been benchmarked.

### Verification for 0.3.2

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 57 assertions passed, including moving binary files and folders with nested contents, rejecting self and descendant moves, and preserving both locations on a name conflict.
- **PASS — Windows UI smoke.** Checked the compact toolbar, the active tab highlight, and double-clicking a tree folder to open it in Columns. Moved a disposable image and folder with **Move here** and verified their contents on disk. In the final build, opened separate Downloads and Images paths, confirmed a duplicate name was blocked, and moved a second image successfully while both panes refreshed.

### Verification for 0.4.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 63 assertions passed. New checks cover opening a nested row directly in the next column, reaching the physical parent from a shortened column chain or a Columns root, restoring columns with Back, and saving an open edited file after moving its folder.
- **PASS — Windows UI smoke.** Cut a disposable picture in Tree, then opened the destination using an inline expansion and double-click in Columns. Moved the picture and verified its bytes. Up reached the physical parent. Moved a folder with an edited document open, then verified the same tab saved at the new path.
- Moves support ordinary files and folders on the same drive. Cut is scoped to F-2. Ctrl+X and Ctrl+V work from folder lists, while the editor retains its normal text clipboard shortcuts.

### Verification for 0.5.0

- **PASS — Build and core checks.** The Windows x64 build had zero warnings and errors. All 65 assertions passed. The navigation checks covered independent Up and Back, inline expansion, inserting and closing columns, and updating open paths after a folder move.
- **PASS — Windows UI smoke.** Single-clicked an inline branch, opened a nested folder in a third column, and used Up in the middle column while both neighbors retained their folders. Back restored just the middle column. Inserted and closed another column. Cut a disposable picture, selected the destination header, and moved it with its bytes intact.

### Verification for 0.6.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 69 checks passed, including recursive copy, empty folders, byte preservation, and refusal to overwrite.
- **PASS — Windows UI smoke.** Dragged a picture onto a folder row and a folder into the empty space of a second column. Copied a picture with Ctrl+C and Ctrl+V and moved a folder with Ctrl+X and Ctrl+V. Verified the resulting paths and contents on disk. Single-click still expanded a folder inline and double-click still opened a column.
- Drag local files or folders from Windows File Explorer into a folder row or blank column area to copy them. To drag out of F-2, start on a name or icon and drag beyond the F-2 window into a destination that accepts file drops. Cross-app drops copy the originals. Moves within F-2 use same-drive renames.

### Verification for 0.7.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 75 checks passed, including same-folder copy names, file and folder renaming, case-only renames, name validation, and navigation after removal.
- **PASS — Windows UI smoke.** Verified the window without the transfer toolbar buttons, right-click Copy and both Paste commands, keyboard copy and cut feedback, keyboard paste into a newly opened column, F2 rename, and context-menu rename. An open column and editor tab followed the renamed folder. Dropped files onto a folder row and onto a column background and verified all final paths and bytes.
- **PASS — Windows deletion API.** A disposable file and a folder were removed in a direct call to the same Windows file operation used by Delete. The prototype’s context menu showed Delete. The UI delete action and Recycle Bin listing were not exercised end to end.

### Verification for 0.8.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 85 checks passed, including conflict-safe naming, undoing a move, protecting an occupied original path, creating folders, and detecting changes inside a copied folder.
- **PASS — Windows UI smoke.** Used Delete and right-click Delete on separate disposable files, restored both from the Recycle Bin via F-2, and verified their contents. Copied between Windows File Explorer and F-2 in both directions and verified the copies. Selected a PNG and verified its rendered preview and dimensions. Created a folder with Ctrl+Shift+N, kept both files after a drop-name conflict, and reversed the move with Ctrl+Z.
- Undo history is scoped to the current F-2 session. Undo Copy checks for an unchanged copy before sending it to the Recycle Bin. Undo New Folder only removes an empty folder.

### Verification for 0.9.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 89 checks passed, including explicitly opening a separate column and creating an empty file without replacing an existing file.
- **PASS — Windows UI smoke.** Created a Markdown file and a folder from the plus menu. Opened a separate directory in a new column using the Windows folder picker, then used the regular picker to change that column in place.

### Verification for 0.9.1

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 89 checks passed.
- **PASS — Windows UI smoke.** Right-clicked empty space in a second column, chose New file, and verified the empty Markdown file was created in that column’s folder.

### Verification for 0.10.0

- **PASS — Build and core checks.** The Windows x64 Debug build completed with zero warnings and zero errors. All 89 checks passed.
- **PASS — Windows UI smoke.** Opened the Windows app chooser for a disposable text file, launched the file in its default editor, and opened a folder in File Explorer. Confirmed the terminal commands appear on files, folders, and empty column space. Terminal launch and starting directory were not exercised end to end.

### Verification for 0.11.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and zero errors. All 94 checks passed with the disposable Git fixture, including column order and active state, literal filenames, per-file staging, and unstaging without modifying the working file.
- **PASS — Windows UI smoke.** Dragged one of three columns by its title and confirmed the other column stayed active. In a disposable repository with a local bare remote, verified the tracked branch, fetched and inspected an incoming file, pulled it, staged and committed a file, inspected it in Outgoing, and pushed the commit. Verified both repository heads and file contents.
- **NOT RUN — Remote authentication.** The sync test used a local bare repository.

### Verification for 0.11.1

- **PASS — Stable launch path.** Two Windows x64 Debug builds completed with zero warnings and zero errors and resolved to Run/F-2.exe. Launched F-2 from that path and browsed to the project folder. All 91 standard checks passed.

### Verification for 0.12.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and zero errors. All 94 standard checks passed, including combined file states, folder markers for nested changes, and clean paths.
- **PASS — Windows UI smoke.** With the Git panel closed, verified a collapsed folder dot, incoming arrow, and staged and untracked markers. After an external change, Refresh replaced the incoming arrow with M. The file marker updated to S after staging, and changing the active column preserved the markers in the repository column.

### Verification for 0.12.1

- **PASS — Build and checks.** The Windows x64 Debug build finished with zero warnings and errors. All 98 checks passed with the disposable Git fixture.
- **PASS — Windows UI smoke.** Stage all staged two untracked files and a tracked deletion, skipped an ignored file, refreshed the browser markers, and cleared the Changes list.

### Verification for 0.13.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 108 checks passed with a disposable merge fixture, including marker parsing, buffer reloads, and staging a resolution that matches HEAD.
- **PASS — Windows UI smoke.** Started a merge from a diverged branch, opened a conflicted file, kept different sides of its two conflict blocks, then saved, staged, and committed the merge. Verified the saved file and two-parent commit in Git.

### Verification for 0.13.1

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 100 standard checks passed.
- **PASS — Windows UI smoke.** The app opened in the Windows user folder. Verified that a single click toggles inline expansion, a double-click on a collapsed folder opens only the adjacent column, and a double-click on an expanded folder preserves its expansion. Verified the same double-click behavior in the second column.

### Verification for 0.14.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 106 checks passed with a disposable Git diff fixture, including untracked paths, binary summaries, and large previews.
- **PASS — Windows UI smoke.** Inspected patches in Changes, Staged, Incoming, and Outgoing. Pinned a disposable folder, relaunched F-2, opened the pin in a new column alongside Home, and unpinned it.

### Verification for 0.15.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 104 standard checks passed, including modified date, name, size, and file type ordering.
- **PASS — Windows UI smoke.** Opened matching folders in two columns, verified the folders-first default, and switched one column to Name A to Z while the other retained Newest modified.

### Verification for 0.16.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 104 standard checks passed.
- **PASS — Windows UI smoke.** Scrolled in both directions over the image preview, skipped a text file, and stopped at the folder’s first and last images. Scrolling over the list moved the list while retaining the current image.

### Verification for 0.16.1

- **PASS — Build and Windows UI smoke.** The Windows x64 Debug build finished with zero warnings and errors. Verified that hover uses a lighter tint and selection a stronger tint on both file and folder rows.

### Verification for 0.17.0

- **PASS — Build and core checks.** The Windows x64 Debug build finished with zero warnings and errors. All 108 standard checks passed.
- **PASS — Windows UI smoke.** Found a nested image by part of its name. Verified a new nested result and changes in two open columns appeared automatically. Moved an image from Incoming to the website images folder and checked its bytes. Reopened the app and verified three reordered columns, the active folder, and a custom sort setting.

### Verification for 0.18.0

- **PASS — Build and core checks.** Self-contained Windows x64 Release and Debug builds completed, and all 108 standard checks passed.
- **PASS — Release UI smoke.** The self-contained app opened on Windows. A repository showed Git disabled by default. Cancel kept Git disabled, and enabling it loaded the repository’s status.
- **PASS — Setup smoke.** The installer ran as a standard user. Verified that both shortcuts point at the installed executable and that the installed app opens.
- **Uninstall verification.** The installer registered an uninstaller. Its run remains unverified.
- **Historical privacy and security review.** At the time of the 0.18.0 review, the audited history used a neutral author and committer identity in the rewritten commits. Copies of the original public commits may still be accessible by old links or from existing clones. Gitleaks found no recognized secrets in the 15 audited commits or the checked working files. A targeted scan of the 550-file release payload found no matches for the known identifying details or local build paths. NuGet’s advisory data matched none of the 20 package versions checked.

### Verification for 0.20.0

- The Git panel uses visible change groups and direct row actions. References: [Zed Git integration](https://zed.dev/docs/git) and [VS Code staging](https://code.visualstudio.com/docs/sourcecontrol/staging-commits).
- Core checks exercised an in-progress rebase, abort, continued resolution, and reading both sides of an image diff from Git.

### Verification for 0.21.0

- **PASS — Build and checks.** The Windows x64 Debug build completed with zero warnings and errors. The checks passed with 111 standard cases and five additional sync cases using two disposable clones of a local remote.
- **PASS — Windows UI smoke.** Opened the repository overview, inspected a remembered repository in Review, and returned to the cached overview.
- **Scope of verification.** The remote checks used a local Git remote. The existing installer is for 0.18.0.

### Verification for 0.22.0

- **PASS — Build and checks.** The Windows x64 Debug build completed with zero warnings and errors. All 111 standard checks passed.
- **PASS — Markdown and editor UI.** Scrolled a long preview with the pointer over rendered text. Toggled the preview and editor while an edit was unsaved and confirmed the buffer and folder selection persisted. Checked the layout at regular and narrow widths and opened Git from the relocated toolbar.
- **PASS — Conflict preview UI.** A disposable conflict fixture exercised top, bottom, and both previews, cancellation, editor-only application, and Undo. The fixture opened directly in conflict mode. The editor changes left the file on disk intact.


### Verification for 0.22.1

- **PASS — Build and checks.** The Windows x64 Debug build completed with zero warnings and errors. All 111 standard checks passed.
- **PASS — Toolbar UI.** Opened and closed Recycle Bin with the recycling symbol, then hid and reopened a Markdown tab with **Show editor** beside it. The folders reached the toolbar without the item-count row.


### Verification for 0.22.2

- **PASS — Build and checks.** The Windows x64 Debug build completed with zero warnings and errors. All 111 standard checks passed.
- **PASS — Editor UI.** Repeated Hide and Show editor on a 73 KB Markdown file. The columns returned, the preview reopened at the previous position, and an unsaved heading change survived and rendered. Click-to-paint latency was not measured.


### Verification for 0.22.3

- **PASS — Build and checks.** The Windows x64 Debug build to Run completed with zero warnings and errors. All 111 standard checks passed.
- **PASS — Long Markdown preview.** With a 550-section fixture, the previous build exposed over 1,100 preview children to Windows accessibility and the candidate exposed 10 section headings around the initial viewport. Verified nested lists, a quote, a table, scrolling into later sections, editing while the preview was scrolled, and dragging the window with the editor open. This checks realized preview content and responsiveness during use. Frame timing was not measured.

### Verification for 0.22.4

- Windows x64 Debug built with zero warnings or errors. All 111 standard checks passed.
- Double-clicking a repository opened a folder column. Double-clicking an already open repository activated its column and kept the Git overview visible.

### Verification for 0.24.0

- Windows x64 Debug built with zero warnings or errors. All 111 standard checks passed.
- Verified compact MP4 controls and tested WAV, MP3, and FLAC playback on Windows. Each file opened paused and started after Play.

</details>

