# F-2 design

> **Project status:** Prototype candidate
>
> **Design version:** 0.13.1
>
> **Target platform:** Windows 11 x64
>
> **Development workflow:** Development State Machine Workflow, initially adopted at **v1.9.2**
>
> **Implementation status:** WinUI prototype candidate 0.52.0. See the [development record](DEVELOPMENT.md) for build and verification results.


## 1. Purpose

F-2 is a Windows file browser focused on making folder hierarchy easy to see and explore.

The central problem with a conventional single-folder view is that navigating into a folder replaces the listing you were just looking at. To understand where you are, you often have to rely on breadcrumbs, reopen the parent, or repeatedly move backward and forward.

F-2 should let the user move through a directory hierarchy **without losing sight of the surrounding context**.

The project combines two established navigation patterns:

1. **Expand-in-place tree navigation**, inspired by Emacs Dired and `dired-subtree`.
2. **Miller Columns**, where opening a folder shows its contents in the next column while ancestor folders remain visible.

Each column combines an inline tree with an independent browsing location.

## 2. Core Design Principles

- **Keep parent context visible.** Navigating deeper should not make the user forget or lose the path they came from.
- **Make hierarchy explorable.** Folders should be easy to expand, collapse, enter, and revisit.
- **Independent browsing.** Each column holds its own path, history, and inline expansions.
- **Preserve state across views.** A view may hide state it cannot display, but displaying a view must not silently erase that state.
- **Separate navigation from presentation.** Keep active folder, selection and column state independent of the layout so future arrangements can reuse the navigation model.
- **Keep the interface direct.** File navigation should feel immediate; avoid unnecessary dialogs and layers.
- **Use ordinary Windows files and folders.** F-2 should browse the user's existing filesystem rather than require a new project format or database.
- **Build from documented behavior, not blind dependencies.** Study established interaction patterns, but implement the design deliberately. Do not download or execute unfamiliar projects simply to copy their behavior.

## 3. Column Navigation

### 3.1 Inline trees

Every column shows a tree rooted at its current folder. A single click on an ordinary folder selects it and toggles its children inline, indented below the folder row. Ctrl+click adds or removes individual files and folders, Shift+click selects a range, and Ctrl+A selects all visible items in a focused column. Drag from the blank space to the right of file and folder names, or below the list, to select multiple items. Click a name or icon to select that item, or drag it to move or copy. Hold Ctrl while dragging to add to the current selection. These gestures leave folder expansion alone. The Left and Right arrow keys collapse and expand folders. Listings are loaded on demand.

This combines expand-in-place navigation inspired by [GNU Emacs Dired](https://www.gnu.org/software/emacs/manual/html_node/emacs/Dired.html) and [dired-subtree](https://github.com/Fuco1/dired-hacks/blob/master/dired-subtree.el) with a horizontal arrangement inspired by Miller Columns.

### 3.2 Independent columns

- Double-clicking a folder, or pressing Enter on it, opens it immediately to the right of its source column. An adjacent column already showing that folder can be reused. The source folder keeps its existing expansion state, and other columns retain their paths and branches.
- The sort button in each column header applies to that column and its expanded folders. Folders always come first. The default is newest modified first, with options for oldest, name, file size, and file type.
- The Up button in each column header goes to that column’s actual parent. It updates the column in place. At a drive root, Up is disabled.
- Click a column heading or one of its rows to make it active. The highlighted heading identifies which column the address bar, folder picker, Back, Forward, Refresh, and Move here apply to. Back and Forward use that column’s history.
- Drag a column by its title to reorder it. The column keeps its folder, expansion state, width, and history.
- Close an individual column with the button in its header. A workspace keeps at least one column open.
- Select a file to focus it. Text and code files show in the preview card as an editable page between narrow black side strips — that page is the editor area, with a Save button; wheel on the page scrolls the text, wheel on the sides cycles previewable files. Double-click or press Enter puts the caret in the page; the editor pane no longer pops up for text (it remains in code for Git conflict resolution, and Markdown preview may return as an option near Open with). A file has one buffer: while it is open in an editor tab the page is read-only, and unsaved inline edits must be saved before opening it in a tab.

### 3.3 Selection and moving

Drag files or folders onto a folder row or into a destination column. The drop target highlights and the pointer label shows where the items will move or copy. Hold **Ctrl** while dragging to copy. Use **Ctrl+C**, **Ctrl+X**, and **Ctrl+V** to transfer local files and folders within F-2 or through the Windows clipboard. Right-click a folder to paste directly into it, or use **Paste** in a column’s empty space. Cut items appear dimmed until pasted or canceled with **Esc**. Open columns and editor tabs follow moved and renamed items.

F-2 supports Windows drag-and-drop between applications. Drag selected files or folders by their names or icons out of F-2, or drop local files and folders from another app into F-2. Cross-app transfers copy rather than move the originals. Files can also be dragged from the media preview. External drag-and-drop works in everyday use according to the project owner; compatibility can vary by destination app.

Moves use a same-drive Windows rename. If the destination already has a matching name, **Keep both** gives the incoming item an available name. A destination inside the source or an unavailable path stops the operation. If Windows blocks an item during a batch, F-2 reports how many moved and leaves the remaining items in their source folders.

## 4. Layout and Orientation

Independent columns sit left to right and trees expand downward. The strip scrolls horizontally, transparent drag handles resize columns, and the editor, Git panel and media preview can be resized separately. The app restores open folders, column order, active column and sort settings after a normal close. A future stacked layout can reuse the same navigation behavior.

#### Vertical Miller behavior

Vertical columns need an explicit space-management policy because height is more constrained than width:

- Each level should have a readable minimum size and a sensible maximum size.
- The active level and selected path should remain easy to locate.
- When space is insufficient, ancestor levels may switch to compact headers that preserve their identity and allow the user to reopen or focus them.
- Compacting an ancestor is a presentation change, not a navigation change; it must not alter the active path or selection.
- Scrolling should make the active level accessible without unexpectedly losing the user's place in other levels.
- Resizing boundaries should be draggable where practical.

The exact compacting and scrolling behavior should be validated with a prototype. The design does not require every ancestor listing to remain fully expanded on screen at all window sizes; it does require the ancestor chain to remain understandable and recoverable.

Horizontal columns are the implemented layout. Vertical Miller Columns remain a design direction, not a shipped feature.

## 5. Shared File-Browser Behavior and Performance

Current file-browser features include:

- Active-folder and selected-item indicators, a directly editable folder path, per-column Back/Forward and Up, and keyboard navigation.
- Rename, create, copy, move, and delete local files and folders; restore deleted items from the Windows Recycle Bin and undo or redo supported operations in the current session.
- Search the active folder and its subfolders by name, pin favorite locations, and restore the previous column session.
- Automatic updates to open and expanded folders and active search results when files change.
- In-app previews for images, animated GIFs, audio, video, PDFs, and Markdown/text files in one mixed wheel sequence. Viewer tabs are normal tabs (clicking a previewable file opens a new tab beside the active one or jumps to the tab already holding it; **+** adds a new empty "New tab" that the next click fills instead, no-op while the active tab is already empty; arrow-key selection, wheel cycling and Play-next advance retitle the active tab in place; each tab keeps a session-only back/forward history of files it has shown, walked with Alt+Left/Right; non-empty tabs and the active one are remembered, duplicates included, without reopening the viewer on launch). An eye toggle (Segoe Fluent View glyph) in the toolbar beside the terminal icon shows/hides the viewer (checked while shown or popped out, dot while media plays hidden; hiding keeps the loaded tab and playback, Play-next advance while hidden does not reopen it, popped-out click brings the window forward). The preview card docks bottom, left, or right (menu on the card, remembered with its sizes), and the pop-out button at the right end of the tab row moves the same card into its own window (closing it docks back; the pop-out itself is not reopened on launch, but its last size is remembered across restarts, independent of the dock sizes); side docks are tall, controls sit in slim rows under the media in every dock so the card can shrink small, while Git and the terminal stay bottom. PDF pages render with the built-in Windows PDF API; wheel over the page flips pages, wheel on the black sides cycles files. Playback starts on request by default. Each viewer tab owns its media session (player, loop on/region, speed): switching tabs keeps background tabs playing with their settings and position intact (playing dot on the tab; two tabs can play at once, duplicates included), and only loading a different file into a tab resets that tab's loop/speed and stops its old playback. Closing a tab stops its player; hiding the viewer stops nothing. Volume, mute, Autoplay and Play next are global; the media viewer remembers Autoplay, Loop (default for a newly created session) and Play next independently; Play next (default on) advances to the next audio/video in the folder in that tab when one ends with Loop off, active or background, while Autoplay only starts playback on manual selection. There are no previous/next buttons. Supported formats depend on Windows codecs.
- A hidden piped terminal panel (Git Bash or PowerShell sessions) beside Git, built for background dev servers rather than full-screen terminal programs; hiding it never stops a session, and it can pop out into its own window, which likewise remembers its last size across restarts. Tabs are remembered across restarts (shell, folder, last command, active tab, duplicates included) without starting shells or re-running commands on launch; each shell starts lazily when the terminal opens or its tab is selected, and Restart re-runs the remembered last command.
- Middle-click closes columns, editor tabs, viewer tabs, and terminal tabs; named workspaces save and restore column layouts.
- An integrated text editor with Markdown preview and multiple document buffers, and a Git workspace (usage details in [development record](DEVELOPMENT.md)).

Previewing an item must not execute it or open another application. Opening externally remains an explicit action. Long names, inaccessible folders, removed items, and large directories must be handled without losing valid browsing context.

### 5.1 Incremental Enumeration and Responsive Rendering

A large directory tree must not cause the interface to freeze or require F-2 to enumerate the entire filesystem before it can be used.

Design requirements:

- **On-demand enumeration:** read a folder's entries when that folder is first needed, not by recursively scanning every descendant in advance.
- **Reparse-point policy:** make navigation through symbolic links, junctions, and other reparse points explicit. The user may intentionally navigate through a link, but F-2 must identify the resolved target where practical, detect cycles during any traversal, and avoid silently treating a link target as a child physically contained by the browsing root. The browsing root alone does not confine navigation. Recursive name search and repository discovery skip directory links; opening a folder link intentionally resolves its target as a new browsing root.
- **Lazy expansion:** expanding a folder requests that folder's contents. Deeper folders are not enumerated until they are themselves needed.
- **Asynchronous work:** filesystem enumeration must not block the UI thread. Long-running requests should be cancellable when the user changes location or no longer needs the result.
- **Incremental display:** show entries as they become available where practical, rather than waiting for an entire large listing before displaying anything.
- **Virtualized rendering:** the current columns use WinUI `ListView` controls with flattened inline-tree rows. Keep UI virtualization separate from lazy data loading; measure both against representative directories.
- **Visible status:** show loading, partial results, and recoverable errors clearly. An inaccessible folder should not freeze or invalidate the rest of the browsing context.
- **Stale-result protection:** if the user navigates away while enumeration is in progress, late results must not overwrite the newer location's contents.
- **No arbitrary hidden truncation:** if a practical limit is required, make it visible and provide a clear way to continue or refine the listing.

Recorded checks include a 10,000-entry directory; comprehensive performance profiling across filesystems and display configurations remains open. Measure data loading and rendering independently before making performance claims. If a synchronous filesystem API is used on a background worker, cancellation may only be observed between filesystem calls; do not promise immediate interruption of an operating-system call already in progress.

## 6. Open Work and Future Possibilities

Core horizontal navigation, file operations, editing, previews, search, favorites, automatic session restoration, and Git are implemented. These are remaining improvements, not committed release dates.

### Possible extensions

- Vertical Miller Columns and more flexible or detachable panes.
- Saved sessions beyond existing automatic restoration and named workspaces, and customizable keyboard shortcuts.
- Additional previews, thumbnails, metadata panels, search filters, and custom file icons.
- Remote filesystems, cloud-provider integration and native shell context menu integration.
- Broader text-format support, syntax highlighting, language servers, a full terminal emulator (ConPTY) if the piped panel proves limiting, and plugin systems.

Keep additions focused on the existing direct browsing and editing experience.

### Repository backup and recovery (proposed)

Extend the existing Git workspace's selected-repository batch actions with **Backup**, not another repository manager. The first version is local, manually initiated and uses Git already available on the machine. No changes to remote repositories, rulesets or account permissions.

- Select repositories already discovered by F-2; choose an explicit backup destination such as an external drive. Show destination identity, available space and selected scope; warn when the destination is on the same drive or accessible to an agent. Use a unique dated snapshot per repository, never overwrite the previous completed backup. Keep private history local; no cloud upload by default.
- Commit history: use Git mirror clone/bundle from the local repository to preserve available refs, branches and tags. Clearly distinguish local versus remote-only commits; do not pull, push or modify the source as a side effect. Preserve any intended uncommitted changes and untracked files through a separately previewed local workspace snapshot; exclude sensitive or bulky paths only with visible exclusions. LFS payloads, submodule repositories, GitHub issues/wiki/release assets and other remote metadata need separate coverage; do not claim a Git-only backup captures them.
- Reuse Git workspace discovery, selection and batch feedback; run asynchronously with cancel and per-repo progress. Display last successful verified backup, source revision, newer changes, destination unavailable, partial or failed. Validate destination and reject overlapping source/backup paths. Write to a temporary destination, verify Git object/ref integrity and record a manifest before marking completed. On failure retain prior valid backups; never delete old generations automatically or mirror remote deletions.
- Restore preview: choose a recorded snapshot, show revisions, omissions and local changed files; restore to a new folder by default, verify checkout and expected files. Existing-folder overwrite or remote publication is separate and never implicit. Test a restore on disposable repos (including changed history, removed source, dirty files, missing drive, partial copy, cancellation and corrupt backup). A copied file or successful Git command is not proof of full recovery.
- Start with manual dated Git-only backups and test restore. Add opt-in workspace snapshots and optional deduplication/retention only after reliability is demonstrated; no background backup or automatic pruning in the first version. Recommend disconnecting the external drive when done; F-2 cannot guarantee isolation for backups mounted under the same user account.

Related: [GitHub's mirror backup guidance](https://docs.github.com/en/repositories/archiving-a-github-repository/backing-up-a-repository), [MetaModules data recovery](https://github.com/KRMRGold/MetaModules/blob/main/modules/data-lifecycle-and-recovery.md), [RepoGuard](https://github.com/KRMRGold/RepoGuard) for complementary read-only protection auditing. No implementation or tested backup behavior is claimed.

## 7. Prior Art and Design References

F-2 should learn from established implementations while keeping its own implementation and scope deliberate.

| Reference | Useful idea | What to investigate |
|---|---|---|
| [GNU Emacs Dired](https://www.gnu.org/software/emacs/manual/html_node/emacs/Dired.html) | Directory listings as a navigable buffer; inserting subdirectory listings | How parent context and directory contents coexist |
| [dired-subtree](https://github.com/Fuco1/dired-hacks/blob/master/dired-subtree.el) | Expand and collapse a directory inline | Indentation, expansion state, and tree interaction |
| [SPAN Finder](https://lumibearstudio.github.io/) | Windows-oriented Miller Columns file browser | Column navigation and how a modern Windows app presents it |
| [OneCommander](https://www.onecommander.com/) | Windows file browsing with multiple layouts and panes | Layout flexibility and preview integration |
| [Dirwise](https://github.com/arcly-studio/dirwise) | Column-oriented Windows file browsing | Keyboard-first navigation and pane behavior |
| [Verification Skill Example](https://github.com/poteto/verification-skill-example) | Feature-level verification catalog organized by actual user paths | Adapt a scoped behavior inventory for navigation, selection, editing, Git, media and drag/drop; verify visible results, file effects and persistence through Windows-native UI checks. The example is fictional and omits its driver; it is a method reference, not a WinUI automation dependency. |

These references are research material, not dependencies. F-2 does not need to install or incorporate their code to learn from the interaction patterns. If code is ever considered for reuse, inspect its provenance, license, dependencies, and security implications first.

## 8. Technical Direction

The implementation uses the stack in §8.1. Retain these criteria when evolving it; reconsider alternatives only if evidence reveals a material mismatch:

- **Filesystem access:** reliable enumeration and navigation; asynchronous operations; cancellation; recoverable handling of inaccessible, removed, or changing paths.
- **Large-directory rendering:** support for incremental updates and list virtualization; no full-directory UI construction or blocking filesystem work on the UI thread.
- **State management:** a clear way to represent one shared navigation model and project it into columns with inline trees.
- **Input:** a first-class keyboard focus model with predictable keyboard and pointer behavior for selection, expansion, and navigation.
- **Accessibility:** usable Windows accessibility support, including an accessible UI Automation (UIA) tree for controls and file entries. Avoid custom-drawn controls that cannot expose their structure and state.
- **Windows integration:** native filesystem behavior and platform integration where useful, without coupling the design unnecessarily to one framework.
- **Dependency hygiene:** minimal, maintained, auditable dependencies. Review provenance, license compatibility, update history, permissions, and security implications before adoption.
- **Safety boundary:** browsing and previewing must not execute files. Opening a file is a separate, explicit user action handled through a clear platform boundary.
- **Maintainability:** the simplest approach that meets the requirements, with a testable separation between filesystem operations, shared navigation state, document buffers, and presentation.

Do not add a dependency merely because a reference project uses it. Keep the selected stack minimal; introduce a dependency only when it materially helps satisfy these criteria, and explain the trade-off.


### 8.1 Technology decision

**WinUI 3 + C# + .NET 10 LTS + Windows App SDK 2.7.0.** F-2 targets Windows 11 x64. The native .NET stack provides direct access to Windows filesystem and application integration APIs. Exact dependencies are in [F2.App.csproj](../src/F2.App/F2.App.csproj); the recorded build toolchain is in [development record](DEVELOPMENT.md).

SPAN Finder is an implementation reference for native Miller-column browsing, not a dependency or a version template. Its source license must be reviewed before considering reuse.

Alternatives retained for comparison: Qt (model/view architecture), Avalonia (cross-platform .NET), and Tauri (Rust with a web frontend). There is no current cross-platform requirement or demonstrated need for a different stack.

References:
- [Microsoft — WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui)
- [Microsoft — Windows app development](https://learn.microsoft.com/en-us/windows/apps/)
- [Microsoft — .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy)
- [SPAN Finder source repository](https://github.com/LumiBearStudio/SpanFinder)
- [Dirwise source repository](https://github.com/arcly-studio/dirwise)

### 8.2 Architecture boundaries

Keep responsibilities separate:

1. **Filesystem service:** enumerate immediate children of a directory, return stable path-based entries and metadata needed by the views, report recoverable errors, and honor cancellation. Provide the underlying filesystem operations used by navigation and document I/O. Define how reparse points are identified and how their targets are handled; do not assume the browsing root is a containment boundary.
2. **Shared navigation state:** own independent open columns, each column's folder path, expanded folders, sort order and history, plus the active column, focused item and shared selection. Activating a column determines the active folder; selecting a file never navigates that column to a different folder. The editor must not own or redefine the active folder path.
3. **Document/buffer service:** own open document buffers, per-buffer content, associated file paths, dirty state, and save/close lifecycle. Coordinate document loading, saving, external-change detection, and unsaved-change protection. Expose clear open, save, and close operations with change notifications. Keep document state independent of navigation state.
4. **Presentation:** render inline trees, horizontal columns, and the integrated editor from their respective state models. Store view-specific scroll, column sizing, and presentation details separately. Presentation changes must not silently mutate navigation or document state.
5. **Git workspace:** discover repositories, maintain approval and hidden-list state, and delegate reviewed operations to the core Git service. The Git panel follows the active column or an explicit repository selection without redefining navigation.
6. **Media preview:** load previews from the focused file using cancellable work and Windows media playback where appropriate. Previewing must not change contents or launch another application; the text page edits only when the user types and saves explicitly.

The navigation model is authoritative; neither the editor nor the Git or preview panels become a second source of truth for the active browsing location.

### 8.3 Integrated editing

F-2 provides an Emacs-inspired text workspace based on plain WinUI `TextBox` controls and Markdown rendering. It is not intended to be a full IDE.

- Open or focus a document buffer without discarding the browser's column context. Switch between open buffers and hide or restore the editor without losing unsaved changes.
- Edit, select, copy, paste, undo/redo and save; wrap long lines at the editor width without changing saved line breaks.
- The supported baseline is UTF-8 with or without BOM, LF and CRLF line endings, and ordinary text files up to the current 1 MiB limit. Unsupported encodings, mixed line endings, binary data and oversized files must be rejected rather than silently converted.
- Track dirty buffers; ask before discarding changes on close. Check file identity and content before saving so external modifications or replacement do not go unnoticed. Use a safe same-directory replacement and retain the in-memory buffer if saving fails.
- Save to the original file path. Save As, broader encoding support, and advanced editor features are possible extensions.
- Markdown preview and Git diff/conflict views complement the editor without reducing the user's control over saved file contents.

References:
- [Microsoft — TextBox](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.textbox)
- [GNU Emacs — Buffers](https://www.gnu.org/software/emacs/manual/html_node/emacs/Buffers.html)
- [GNU Emacs — Visiting Files](https://www.gnu.org/software/emacs/manual/html_node/emacs/Visiting.html)

## 9. Verification Strategy

Run relevant core checks and Windows UI smoke checks against each changed candidate. Record exact results in [development record](DEVELOPMENT.md); implementation or inspection alone is not test evidence.

- **Navigation:** independent column paths, history, sorting and expansion; explicit activation; multi-selection; stale selection and path protection after moves or deletions.
- **Files and performance:** immediate-child enumeration, cancellation, late-result protection, empty or inaccessible directories, 10,000-entry fixtures, selection and transfer safety. Measure data loading separately from rendering and input responsiveness.
- **Editor/document safety:** open/edit/save/switch lifecycle, dirty-state protection, safe replacement, external modifications or identity changes, supported encoding and line-ending round trips, and handling of unsupported formats and oversized files.
- **Windows interactions:** column navigation and resizing, keyboard and mouse gestures, clipboard, drag-and-drop, Recycle Bin recovery, search, pins, session restoration, Markdown preview, and media playback.
- **Git:** discovery, local approval, staging and unstaging, diffs, tracked-branch sync, conflicts, batch selection, and skipping dirty, stale, unavailable or otherwise unsafe operations. Use disposable repositories and local remotes for isolated checks; verify remote authentication separately.
- **Distribution:** build and test the exact x64 installer before claiming installation, upgrade or uninstall support.

### Known verification gaps

Broader filesystem and display performance profiling, denied-access and link-traversal fixtures, exhaustive cross-application drag-and-drop compatibility, remote Git authentication, installation of the current candidate, and other machines/architectures remain unverified or incompletely covered by recorded checks.

## 10. Acceptance Criteria for the Core Experience

These are ongoing behavioral requirements, not a claim that every check was rerun on the latest version.

- Inline folder expansion preserves the parent and sibling context; double-click or Enter opens or activates an adjacent column without disturbing unrelated columns.
- Each column retains its own folder, history, sort, expansion and identity when reordered. Up opens the physical parent in that column. Selecting a file changes selection or focus (and can activate its column), never that column's folder path.
- Keyboard and mouse multi-selection respect expansion; explicitly collapsed branches stay collapsed until reopened. Name collisions preserve both source and destination.
- Asynchronous loading and cancellation preserve the last valid context. Late results, inaccessible directories, long paths, links and changing files do not corrupt navigation state.
- Local links, junctions and reparse points are handled explicitly; a browsing root is not a security boundary. Browsing and previewing never execute files.
- The browser remains available during editing; multiple buffers can remain open. Save protects dirty content, the destination file, supported encoding and line endings, and external changes.
- Git changes are user-reviewed; batch actions skip ineligible operations and report results. Media and Markdown previews are usable without discarding editor or browsing context.
- Keep navigation independent of presentation so future vertical layouts do not require a second navigation engine.

These criteria establish the core experience, not full Windows Explorer or IDE compatibility.

