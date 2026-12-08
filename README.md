# F-2 — Different Windows File Explorer

> **Project status:** Prototype candidate
>
> **Design version:** 0.13.0
>
> **Target platform:** Windows 11 x64
>
> **Development workflow:** Development State Machine Workflow, initially adopted at **v1.9.2**
>
> **Implementation status:** WinUI prototype candidate 0.21.0. See §11 for build and verification results.

## Quick start

Run the F-2 v0.18.0 x64 setup, then open **F-2 File Explorer** from the Start menu or the optional desktop shortcut. Setup runs for the current Windows user and includes .NET 10 and the Windows App SDK. Install Git for Windows separately if you want to use the Git panel. The current setup is unsigned. See [Install on Windows](#install-on-windows) for setup and build details.

- **Browse.** Click a folder to expand it in place. Double-click it to open a new column. Drag column headers to reorder them and use each column’s sort button to change its order.
- **Find files.** Press **Ctrl+F** to search the active folder and its subfolders. Pin frequently used folders from the right-click menu.
- **Review Git changes.** Open **Git**, enable it for a repository you trust, and select a changed file to see its diff. You can stage changes, commit, and resolve text conflicts in F-2.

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
- **Separate presentation from layout.** Tree/column mode and horizontal/vertical arrangement are independent choices.
- **Let the user choose the layout.** The hierarchy should work in horizontal and vertical arrangements rather than assuming one screen shape.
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
- Select a file to focus it. Double-click or press Enter to open a supported file in the editor.

### 3.3 Selection and moving

Drag files or folders onto a folder row or into a destination column. The drop target highlights and the pointer label shows where the items will move or copy. Hold **Ctrl** while dragging to copy. Use **Ctrl+C**, **Ctrl+X**, and **Ctrl+V** to transfer local files and folders within F-2 or through the Windows clipboard. Right-click a folder to paste directly into it, or use **Paste** in a column’s empty space. Cut items appear dimmed until pasted or canceled with **Esc**. Open columns and editor tabs follow moved and renamed items.

Moves use a same-drive Windows rename. If the destination already has a matching name, **Keep both** gives the incoming item an available name. A destination inside the source or an unavailable path stops the operation. If Windows blocks an item during a batch, F-2 reports how many moved and leaves the remaining items in their source folders.

## 4. Layout and Orientation

The current layout places independent columns left to right. Within a column, the tree expands downward. The strip scrolls horizontally, and dividers resize individual columns. A future stacked layout can reuse the same navigation behavior.

#### Vertical Miller behavior

Vertical columns need an explicit space-management policy because height is more constrained than width:

- Each level should have a readable minimum size and a sensible maximum size.
- The active level and selected path should remain easy to locate.
- When space is insufficient, ancestor levels may switch to compact headers that preserve their identity and allow the user to reopen or focus them.
- Compacting an ancestor is a presentation change, not a navigation change; it must not alter the active path or selection.
- Scrolling should make the active level accessible without unexpectedly losing the user's place in other levels.
- Resizing boundaries should be draggable where practical.

The exact compacting and scrolling behavior should be validated with a prototype. The design does not require every ancestor listing to remain fully expanded on screen at all window sizes; it does require the ancestor chain to remain understandable and recoverable.

The initial implementation should establish a reliable default layout before adding elaborate window management. Horizontal Miller Columns are the simplest initial column baseline; vertical mode can follow once the shared navigation model is proven.

## 5. Shared File-Browser Behavior and Performance

The following capabilities are useful to the overall design, but should be introduced in a practical order:

- Clear current-folder and selected-item indication.
- A readable path or breadcrumb for orientation and direct navigation.
- Back and forward navigation.
- Keyboard navigation and common file-selection behavior.
- Move, copy, rename, and delete local files and folders. Windows handles deletion through the Recycle Bin. Existing items are protected from overwrites.
- Select an image to preview it below the columns and see its dimensions.
- Resizable panes and columns.
- Sensible handling of long names, hidden files, inaccessible folders, and large directories.

Previewing a file should not require opening it in its associated application. Opening a file should remain a distinct, explicit action.

### 5.1 Incremental Enumeration and Responsive Rendering

A large directory tree must not cause the interface to freeze or require F-2 to enumerate the entire filesystem before it can be used.

Design requirements:

- **On-demand enumeration:** read a folder's entries when that folder is first needed, not by recursively scanning every descendant in advance.
- **Reparse-point policy:** make navigation through symbolic links, junctions, and other reparse points explicit. The user may intentionally navigate through a link, but F-2 must identify the resolved target where practical, detect cycles during any traversal, and avoid silently treating a link target as a child physically contained by the browsing root. The browsing root alone does not confine navigation. No recursive traversal is needed for the initial prototype.
- **Lazy expansion:** expanding a folder requests that folder's contents. Deeper folders are not enumerated until they are themselves needed.
- **Asynchronous work:** filesystem enumeration must not block the UI thread. Long-running requests should be cancellable when the user changes location or no longer needs the result.
- **Incremental display:** show entries as they become available where practical, rather than waiting for an entire large listing before displaying anything.
- **Virtualized rendering:** prefer a UI approach that can render large lists without creating a full UI element for every entry at once. Verify the actual virtualization behavior of each selected control; lazy data loading is not the same as UI virtualization. WinUI 3's built-in `TreeView` is not virtualized, so it is a prototype candidate rather than an assumed solution for very large trees. Measure it against representative directories and evaluate a virtualized custom tree if it fails the responsiveness requirement.
- **Visible status:** show loading, partial results, and recoverable errors clearly. An inaccessible folder should not freeze or invalidate the rest of the browsing context.
- **Stale-result protection:** if the user navigates away while enumeration is in progress, late results must not overwrite the newer location's contents.
- **No arbitrary hidden truncation:** if a practical limit is required, make it visible and provide a clear way to continue or refine the listing.

Virtualization is a preferred capability to evaluate in the UI toolkit, not a reason to impose an arbitrary result cap. The implementation should be measured with representative large directories before performance claims are made.

Filesystem enumeration and UI virtualization are separate concerns. Incremental enumeration can populate a collection progressively, but a control may still create one UI element per realized entry. The prototype must measure both data-loading responsiveness and rendering responsiveness. If a synchronous filesystem API is used on a background worker, cancellation may only be observed between filesystem calls; do not promise immediate interruption of an operating-system call already in progress.

## 6. Initial Scope

### First implementation target

Establish the core browsing experience before expanding into a full Explorer replacement:

1. Open a chosen starting directory.
2. Display its folders and files.
3. Expand folders inline in any column.
4. Navigate using horizontal Miller Columns mode.
5. Preserve existing columns when opening a folder beside them or moving up within a column.
6. Establish the shared state model so vertical layout can be added without a second navigation engine.
7. Handle ordinary navigation errors without crashing or losing the current browsing state.
8. Keep enumeration and rendering responsive for large folders.

### Later possibilities

These are not commitments for the first implementation:

- **External drag-and-drop compatibility.** Basic cross-application copy drag-and-drop is implemented (see the 0.6.0 and 0.8.0 records in §11). Future work: verify and, where necessary, improve outbound drag-and-drop into applications such as Discord, web browser file-upload targets, and other apps that accept local files. Drag a file or image directly from its name/icon in a column, including multiple selected files, and preserve the original files. Use the existing Windows drag-and-drop implementation; investigate standard file-drop interoperability and the custom-to-native drag handoff if a target rejects the drop. Test single images, ordinary files, multi-file selection, canceled/rejected drops, and regression of internal moves/copies and external File Explorer drops. A drop should only hand files to the destination application; sending or uploading remains under that application's normal user controls. Discord compatibility is not yet verified.

- Vertical Miller Columns and more advanced responsive layouts.
- Tabs or saved browsing sessions.
- **Subtle column resizing.** Hide the gray divider at rest. Make a small area in the gap between columns draggable, with a resize cursor on hover. Give the last column a similar grab area at its outer right edge.
- **Select the address on click.** On the first click into the address bar, highlight the full active folder path so it is ready to copy or replace. Allow normal cursor placement on subsequent clicks.

- Additional file previews and metadata panels.
- Multiple independent browsing panes.
- Customizable keyboard shortcuts.
- Search and filtering.
- Bookmarks or favorite locations.
- Detachable or independently movable panels.
- **Live Markdown editing.** Render Markdown automatically as it is edited. Explore inline rendering or a live preview beside the editor so the document can stay editable without switching modes.
- **Context-aware Git navigation.** While the Git panel is open, explicitly selecting an open folder column should show the repository containing that column's folder (including when the folder is a subdirectory of a repository). Keep the existing repository selector and overview available; a manual repository selection remains active until the user deliberately selects a column again, including reselecting the already-active column. A non-repository folder should show a clear no-repository state rather than leave another repository's actions active. Reuse the existing active-column and repository discovery logic, preserve per-repository Git enablement and explicit write confirmations, and cancel or ignore stale status reads when switching quickly. Do not switch the action target during an in-progress Git operation. Verify switching between two repository columns, within one repository, to a non-repository column, and back from manual selection. This is planned work, not implemented.

Add these only when the core navigation model is working and the feature has a clear benefit.

## 7. Prior Art and Design References

F-2 should learn from established implementations while keeping its own implementation and scope deliberate.

| Reference | Useful idea | What to investigate |
|---|---|---|
| [GNU Emacs Dired](https://www.gnu.org/software/emacs/manual/html_node/emacs/Dired.html) | Directory listings as a navigable buffer; inserting subdirectory listings | How parent context and directory contents coexist |
| [dired-subtree](https://github.com/Fuco1/dired-hacks/blob/master/dired-subtree.el) | Expand and collapse a directory inline | Indentation, expansion state, and tree interaction |
| [SPAN Finder](https://lumibearstudio.github.io/) | Windows-oriented Miller Columns file browser | Column navigation and how a modern Windows app presents it |
| [OneCommander](https://www.onecommander.com/) | Windows file browsing with multiple layouts and panes | Layout flexibility and preview integration |
| [Dirwise](https://github.com/arcly-studio/dirwise) | Column-oriented Windows file browsing | Keyboard-first navigation and pane behavior |

These references are research material, not dependencies. F-2 does not need to install or incorporate their code to learn from the interaction patterns. If code is ever considered for reuse, inspect its provenance, license, dependencies, and security implications first.

## 8. Technical Direction — Selected for Prototype

A prototype stack has been selected (§8.1). The criteria below describe the capabilities the stack must satisfy and the conditions that would justify revisiting the decision.

Evaluate the selected stack against these criteria as the prototype is built. Reconsider alternatives only if evidence reveals a material mismatch:

- **Filesystem access:** reliable enumeration and navigation; asynchronous operations; cancellation; recoverable handling of inaccessible, removed, or changing paths.
- **Large-directory rendering:** support for incremental updates and list virtualization; no full-directory UI construction or blocking filesystem work on the UI thread.
- **State management:** a clear way to represent one shared navigation model and project it into both tree and column views.
- **Input:** a first-class keyboard focus model with predictable keyboard and pointer behavior for selection, expansion, and navigation.
- **Accessibility:** usable Windows accessibility support, including an accessible UI Automation (UIA) tree for controls and file entries. Avoid custom-drawn controls that cannot expose their structure and state.
- **Windows integration:** native filesystem behavior and platform integration where useful, without coupling the design unnecessarily to one framework.
- **Dependency hygiene:** minimal, maintained, auditable dependencies. Review provenance, license compatibility, update history, permissions, and security implications before adoption.
- **Safety boundary:** browsing and previewing must not execute files. Opening a file is a separate, explicit user action handled through a clear platform boundary.
- **Maintainability:** the simplest approach that meets the requirements, with a testable separation between filesystem operations, shared navigation state, document buffers, and presentation.

Do not add a dependency merely because a reference project uses it. Keep the selected stack minimal; introduce a dependency only when it materially helps satisfy these criteria, and explain the trade-off.


### 8.1 Technology decision

**Selected prototype stack: WinUI 3 + C# + .NET 10 LTS + Windows App SDK.**

This is a Windows-only project, and the priorities are balanced performance, maintainability, and good Windows integration. WinUI 3 is Microsoft's recommended native UI framework for new Windows desktop applications. C#/.NET offers a practical application architecture and direct access to Windows APIs without introducing a separate web frontend and native backend.

Use **.NET 10 LTS** as the prototype target rather than copying SPAN Finder's current .NET 8 target. As of this decision (2026-11-16), .NET 8 reached end of support on 2026-11-10, while .NET 10 LTS is supported through 2028-11-14. .NET 11 is newer but is a Standard Term Support release; .NET 10 LTS is the more conservative baseline for this project. Microsoft's current WinUI documentation lists C# with .NET 8 or later as supported.

At the time of this design revision (November 2026), Microsoft's developer documentation identified Windows App SDK 2.6.5 as the latest stable release. Treat that as a dated reference, not a version pin: confirm the latest stable release and its compatibility with the actual project template, controls, deployment model, and package configuration when scaffolding. Record the exact Windows App SDK and Windows SDK versions selected.

**Prior-art reference:** SPAN Finder is a close implementation reference for WinUI 3 file browsing and Miller Columns. Its published project configuration uses .NET 8 and Windows App SDK 1.8, and its feature reference documents MVVM, asynchronous directory loading, cancellation, and multiple folder views. Treat it as evidence that this UI approach is practical—not as a dependency or a version template. Its .NET 8 target is now out of support, and its GPL-3.0 license means its source must not be copied into F-2 without a deliberate license review.

**Alternatives retained for comparison, not active candidates:**
- **Qt 6:** strong model/view architecture and filesystem model; reconsider only if the WinUI prototype reveals a concrete limitation that outweighs C++ and Qt deployment/licensing costs.
- **Avalonia:** capable .NET UI framework, but cross-platform support is not a current requirement.
- **Tauri:** credible Rust + web UI approach, demonstrated by Dirwise, but adds a frontend/native boundary that provides little value for this Windows-only prototype.

This is a **prototype technology decision**, not a claim that performance, accessibility, or deployment suitability has already been proven. Revisit it only if the prototype produces specific evidence against the criteria in this section.

References:
- [Microsoft — WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui)
- [Microsoft — Windows app development](https://learn.microsoft.com/en-us/windows/apps/)
- [Microsoft — .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy)
- [Microsoft — Windows developer updates](https://learn.microsoft.com/en-us/windows/apps/whats-new/whats-new-for-developers)
- [SPAN Finder source repository](https://github.com/LumiBearStudio/SpanFinder)
- [Dirwise source repository](https://github.com/arcly-studio/dirwise)

### 8.2 Architecture boundaries for the prototype

Keep four responsibilities separate:

1. **Filesystem service:** enumerate immediate children of a directory, return stable path-based entries and metadata needed by the views, report recoverable errors, and honor cancellation. Provide the underlying filesystem operations used by navigation and document I/O. Define how reparse points are identified and how their targets are handled; do not assume the browsing root is a containment boundary.
2. **Shared navigation state:** own the browsing root, active folder path, focus, selection, expanded-folder set, and navigation history. Derive the Miller column chain from this state. The editor must not own or redefine the file browser's active folder path.
3. **Document/buffer service:** own open document buffers, per-buffer content, associated file paths, dirty state, and save/close lifecycle. Coordinate document loading, saving, external-change detection, and unsaved-change protection. Expose clear open, save, and close operations with change notifications. Keep document state independent of navigation state.
4. **Presentation:** render the tree, horizontal Miller view, and integrated editor from their respective state models. Store view-specific scroll positions, column sizing, and other presentation details separately. Presentation changes must not silently mutate navigation or document state.

Neither browser presentation should own filesystem navigation state, and neither the editor nor its buffers should become a second source of truth for the active browsing location.

### 8.3 Integrated editing direction

F-2 also includes a lightweight, Emacs-inspired text-editing workspace inside the same application window. The intent is to make browsing and editing parts of one continuous workflow—not to build a full IDE or reproduce all of Emacs.

**Initial editing model:**
- Opening a supported text file creates or focuses a document buffer in the editor area.
- Keep the file browser available alongside the editor, with a layout that can be resized or temporarily collapsed.
- Opening a file must not discard the current browsing location, tree expansions, or column context.
- Support multiple open buffers in the initial design, with a clear way to switch between them.
- Track whether each buffer has unsaved changes and identify the associated file path.
- Provide basic text editing, selection, clipboard operations, undo/redo, and save.
- Wrap long lines to the visible editor width while retaining the file's original line breaks.
- Provide an explicit close action and protect unsaved changes with a clear save/discard/cancel decision.
- Opening a file is an explicit action; merely selecting or previewing a file must not execute it or launch an associated application.
- Initially support ordinary text files only. Treat binary, very large, or unsupported files as non-editable and explain why rather than interpreting arbitrary bytes as text.
- Preserve line endings and encoding where practical; detect and report unsupported or ambiguous encodings rather than silently corrupting content.
- Define and test an initial supported text baseline before implementation: UTF-8 with and without BOM, and LF and CRLF line endings. Mixed line endings and other encodings must be detected and either preserved deliberately or reported as unsupported; never silently normalize them.
- Establish a conservative maximum editable file size through prototype measurements. Files exceeding the supported limit must remain available to browse but must not be loaded into the editor as if they were ordinary small text files.
- Saving should use a safe replacement strategy appropriate to Windows filesystem semantics. A failed or interrupted save must not silently destroy the prior on-disk file or the in-memory buffer.
- Detect when a file changes externally after it was opened, including replacement of the file at the same path. Compare more than a timestamp where practical (for example, file identity and a content/version fingerprint). Before overwriting an externally changed file, surface the conflict and let the user decide how to proceed.
- Saving writes to the original file path. Save As can be considered after the basic open/edit/save path is reliable.

**Emacs-inspired, but not Emacs scope:** buffers, keyboard-oriented navigation, direct file opening, and keeping multiple pieces of work available are the useful concepts. A Lisp environment, extensible command system, packages, macros, terminals, language servers, and full Emacs keybinding compatibility are not part of the initial target.

**WinUI control note:** Microsoft's WinUI guidance distinguishes a plain multiline `TextBox` for plain text from `RichEditBox` for formatted documents. Start by evaluating `TextBox` for the plain-text editing prototype; do not choose `RichEditBox` just because its name sounds more capable. Validate large-file behavior, undo/redo, keyboard handling, and encoding/newline preservation before committing to the editor control.

References:
- [Microsoft — TextBox](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.textbox)
- [Microsoft — RichEditBox](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.richeditbox)
- [GNU Emacs — Buffers](https://www.gnu.org/software/emacs/manual/html_node/emacs/Buffers.html)
- [GNU Emacs — Visiting Files](https://www.gnu.org/software/emacs/manual/html_node/emacs/Visiting.html)

Avoid adding a database, indexing service, file-operation engine, shell extension layer, or third-party file-manager dependency to prove the navigation and editing design.


## 9. Prototype Scope and Verification

The first candidate is a focused navigation-and-editing prototype, not a complete file manager or IDE.

### 9.1 Included

1. Start at a user-selected ordinary filesystem directory.
2. Enumerate that directory's immediate children and display folders and files.
3. Provide an expand-in-place tree presentation.
4. Provide horizontal Miller Columns, where a single click expands inline and activation opens the next column.
5. Drive both presentations from one shared navigation state.
6. Keep the current folder and inline expansion independent across all open columns.
7. Load directory contents on demand, asynchronously, and with cancellation.
8. Prevent stale enumeration results from replacing the contents of a newer active location.
9. Show loading and recoverable access/error states without losing the last valid navigation context.
10. Open a supported text file inside the same application window.
11. Edit and save the text file at its original path.
12. Keep the browser's navigation context intact while editing.
13. Open more than one text-file buffer and switch between them.
14. Track unsaved changes and protect them when closing a buffer or the application.
15. Detect an external file modification before saving over a changed on-disk version.
16. Preserve supported text encoding and line endings and surface unsupported formats.
17. Move files and folders from the tree into a selected destination in Columns, with name-conflict protection.

### 9.2 After the functional prototype

The first prototype is scoped in §9.1. The following features are planned for subsequent milestones.

- ZIP creation and extraction.
- Previews, thumbnails, search, bookmarks, remote filesystems, cloud-provider integration, shell context menus, and custom file icons.
- Vertical Miller layout, syntax highlighting, language servers, terminal integration, plugin systems, and broader workspace/session persistence.

### 9.3 Verification plan

Build the smallest useful verification set after inspecting the scaffold and available test tooling:

- **Navigation-state tests:** active path remains authoritative; column levels derive from the root-to-active path; Columns navigation retains expanded tree branches; focus and selection are reconciled by path; presentation changes do not mutate navigation state.
- **Filesystem-service tests:** immediate-child enumeration, empty folders, inaccessible or removed paths, cancellation, and late-result/stale-request protection. Use isolated temporary directories where practical.
- **UI smoke checks:** open a chosen folder, navigate several levels, keep two folders visible, return to an ancestor, and move disposable items between the panes.
- **Responsiveness check:** exercise a representative large directory and observe whether input remains responsive and entries appear without waiting for a full recursive scan. Record the test conditions; do not claim a performance threshold until it has been measured.
- **Editor/document tests:** establish the basic open/edit/save/switch lifecycle; verify that opening loads expected content, editing marks the buffer dirty, saving writes the expected content, closing a dirty buffer requires an explicit decision, switching buffers preserves each buffer's content and dirty state, external modifications are detected before overwrite, and unsupported/binary input is not silently saved as text. These checks prove the intended prototype loop; they do not establish comprehensive editor compatibility.
- **Basic text-safety checks:** use representative fixtures for UTF-8 with and without BOM and LF/CRLF line endings. Verify open/edit/save fidelity, explicit handling of mixed line endings and unsupported encodings, and safe behavior for oversized files. Defer a broader encoding and newline compatibility matrix until after the first prototype. Record limitations and formats not supported.
- **Tree rendering check:** measure built-in WinUI `TreeView` with a representative large directory, separately from enumeration timing. If responsiveness or memory use is unacceptable, evaluate a virtualized custom tree before expanding scope.

Do not choose or add a separate test framework before inspecting the actual project scaffold. Record commands and results only after they have been run on the candidate.

### 9.4 Prototype completion gate

The prototype is successful when:

- Every column uses the same inline tree controls and keeps its own path and history.
- Browsing in either pane keeps the other pane available. The user can move files and folders between them.
- Filesystem enumeration remains responsive and stale results cannot overwrite the current location.
- A user can open, edit, save, and switch between ordinary text-file buffers without losing browser context.
- Unsaved changes are protected, and external modifications are detected before overwriting.
- The supported baseline text format can be saved without silent encoding or line-ending corruption.

The gate establishes the core navigation and editing workflows, not comprehensive file-manager or text-editor compatibility. Broader encoding compatibility, advanced editor features, and vertical Miller layout remain future work.

## 10. Acceptance Criteria for the Core Experience

The first usable version should demonstrate all of the following:

- [ ] The user can open a starting directory.
- [ ] The folder hierarchy is understandable at a glance.
- [ ] Tree mode expands and collapses folders inline.
- [ ] Clicking a tree folder row selects it and toggles expansion without changing the active folder.
- [ ] Ctrl/Shift selection leaves branches alone, and Left/Right control expansion from the keyboard.
- [ ] Double-clicking a tree folder row or pressing Enter while it is focused activates that folder and changes the active folder path.
- [ ] Expanding a child does not remove its parent or siblings from view.
- [ ] Column mode shows the ancestor chain alongside the active folder's contents.
- [ ] Opening a folder in an earlier column replaces the deeper columns. Up opens the physical parent, including above the current root.
- [ ] A single click expands a Columns folder inline. Double-click or Enter opens it in the next column.
- [ ] Selecting a file in Miller Columns changes focus/selection without changing the active folder.
- [ ] Multi-selecting sibling folders never creates multiple active paths or parallel column chains.
- [ ] Up replaces only the folder in the column whose arrow was clicked. Opening or closing a column preserves its neighbors.
- [ ] Name collisions preserve source and destination items.
- [ ] Horizontal tree and horizontal Miller layouts are usable.
- [ ] The shared navigation model can support future vertical arrangements without requiring a separate navigation engine. This is a model-design requirement, not a requirement to implement a vertical Miller view in the prototype.
- [ ] Expanding a folder in a large directory keeps the interface responsive.
- [ ] Loading, partial results, cancellation, and inaccessible-folder errors are handled visibly and safely.
- [ ] Long paths and changing or removed filesystem entries are handled gracefully.
- [ ] Symbolic links, junctions, and other reparse points have an explicit navigation policy; the browsing root is not mistakenly treated as a security boundary.
- [ ] Focus, selection, activation, and active-folder changes behave consistently, including multi-selection.
- [ ] Explicitly collapsed tree branches are not immediately reopened by automatic active-path revelation.
- [ ] Tree enumeration and tree UI rendering are measured separately; the chosen tree control meets the prototype's responsiveness needs.
- [ ] Navigation does not depend on downloading or executing third-party file-manager projects.
- [ ] A supported text file can be opened inside the F-2 window.
- [ ] The browser remains available while a document is being edited.
- [ ] Opening a document does not change the active folder path or discard navigation context.
- [ ] Multiple document buffers can remain open and be switched between.
- [ ] Unsaved changes are clearly indicated and protected when closing a buffer.
- [ ] Saving writes to the intended file path and reports failures without losing the buffer's content.
- [ ] External modifications are detected before an overwrite.
- [ ] Unsupported or binary files are not silently treated as editable text.

These criteria describe intended behavior. They are not evidence that any feature has been implemented or tested. Vertical Miller layout has a design direction but remains a later implementation target, not a first-release acceptance requirement.

## 11. Development and Change Record

Use the project's adopted Development State Machine Workflow for substantial implementation work. Keep this README as the canonical living design document and update it in place. Use Git history for prior revisions; do not create version-suffixed copies.

The project should establish its implementation baseline, technology choices, test approach, and maintenance record when implementation begins. Until then, keep design decisions and open questions here rather than inventing implementation status.

### Workflow adoption and project-specific application

F-2 initially adopted **Development State Machine Workflow v1.9.2**. This records the version used when the project adopted the workflow; it is not a permanent historical pin. Follow the current canonical workflow in Meta-Modules by default unless a deliberate deviation is recorded here.

Apply the workflow proportionately:

- **S1–S3 — Design and readiness:** maintain this README as the single canonical design; define observable acceptance checks; resolve scope and architecture contradictions before implementation; identify the current accepted baseline and the exact repository branch before writing.
- **S4 — Implementation:** create a scoped scaffold/candidate on the existing branch, preserve the baseline, and assign a separate SemVer sequence to the application code/build artifact. Record exact .NET SDK, Windows App SDK, Windows SDK, project template, and deployment configuration actually selected.
- **S5–S7 — Review, verification, and acceptance:** inspect the candidate diff; run the applicable tests and build/runtime checks; record PASS, FAIL, BLOCKED, or NOT RUN against the exact candidate. Do not treat a scaffold build as proof of navigation or editor behavior.
- **S8–S10 — Repair, maintenance, and next decision:** preserve failed candidate evidence, repair in a new code version, and update a single canonical maintenance record only after the agreed acceptance gate passes.
- **Pause/resume:** use the workflow's §10 checkpoint procedure and the Context Continuity module. Update this design or the future maintenance/test record that best fits the state; do not create per-session checkpoint files.

Load these supporting Meta-Modules at the corresponding development stages rather than duplicating their procedures here:

- Testing and Verification — derive the behavior-to-test map, choose the smallest useful test layers, and record actual execution evidence.
- Code Review and Change Assurance — review candidate diffs, data flow, architecture, scope, failure behavior, and security findings before acceptance.
- Cybersecurity and Secure Engineering — threat-model filesystem access, untrusted filenames/content, path and symbolic-link handling, file writes, dependency provenance, and application boundaries before implementation.
- Sandboxing and Safe Execution — classify and constrain commands, generated code, dependency installation, and test execution before running them.

These are stage-specific supporting modules, not additional workflow versions or permanent pins. Retrieve their current canonical contents when the relevant stage begins.

### Current state

- **Application candidate 0.21.0** targets Windows 11 x64. The existing installer is for 0.18.0.
- Each column has an inline tree, independent history, and an Up button. The workspace uses shared selection and cancellable reads to populate virtualized WinUI lists.
- The browser supports local drive paths. Folder links are labeled and can be activated explicitly to open their resolved target as a new browsing root. To edit a linked file, browse to the original.
- The editor supports multiple buffers and UTF-8 with or without BOM. It wraps lines to fit the resizable pane and prompts before closing a buffer with unsaved changes. Existing LF or CRLF is preserved. Mixed line endings, binary content, and files over the provisional 1 MiB limit are declined. Files without existing line breaks use LF when edited. A save compares Windows file identity and a content fingerprint and stages a same-directory replacement. A concurrent rename in the interval between the final check and replacement remains a limitation.
- The build used .NET SDK 10.0.404, Windows targeting references 10.0.19041.57, installed Windows SDK 10.0.26100.0, Windows SDK Build Tools 10.0.26100.4654, and Windows App SDK 2.7.0. The project is a minimal WinUI desktop scaffold adapted from the installed C# template. The unpackaged Debug build uses the installed .NET 10 runtime. The installer bundles .NET 10 and the Windows App SDK.

### Install on Windows

Run the x64 setup on Windows 11. Setup installs for the current user, adds a Start menu entry, and offers an optional desktop shortcut. Close F-2 before running setup to update it. Uninstall from **Settings → Apps → Installed apps**. Folder history and pins stay in the current Windows user’s local app data. The installer bundles .NET and the Windows App SDK. Install a current Git for Windows separately to use the Git panel.

To rebuild setup, publish the WinUI project as a self-contained Windows x64 Release and build the installer with NSIS 3.13 or newer. From the project folder in PowerShell 7:

```powershell
dotnet publish .\src\F2.App\F2.App.csproj -c Release -r win-x64 --self-contained true -o .\src\F2.App\bin\publish -p:DebugType=None -p:DebugSymbols=false -p:IncludeSourceRevisionInInformationalVersion=false
.\packaging\Build-Installer.ps1 -PublishDirectory .\src\F2.App\bin\publish -MakeNsis (Get-Command makensis.exe).Source -OutputDirectory .\src\F2.App\bin\setup
```

The script copies the compiled WinUI resources from the matching Release build, includes dependency notices, and writes a SHA-256 checksum alongside setup. Sign both the application executable and setup before general distribution. If the application was signed after publish, keep its build output and release payload from the same build.

### Build and run

On Windows, open **Run → F-2.exe** from the project folder. F-2 restores your open folders, column order, active column, and sort settings after a normal close. On first launch or when none of those folders are available, it opens your Windows user folder. Close F-2 before rebuilding. Each default Debug build updates the executable and its companion files in the same Run folder, so the launch path stays the same.

To build or run checks, use the repository root with the .NET 10 SDK and Windows SDK installed.

~~~powershell
dotnet build .\src\F2.App\F2.App.csproj
dotnet run --project .\src\F2.App\F2.App.csproj
dotnet run --project .\tests\F2.Checks\F2.Checks.csproj
~~~

Use the folder button or enter a full local path to browse in the active column. Right-click a folder and choose **Pin this folder**, or use the toolbar pin button to pin the active folder. Click a folder in the **Pinned folders** menu to open it in a new column. Pins are saved for the Windows user across launches. Use **Open folder in new column** to choose a folder and open it to the right of the active column. Use **+** to create an empty file or folder in the active column, or right-click empty space in the destination column and choose **New file** or **New folder**. Single-click a folder to expand it inline or double-click it to open a column to its right. Use the **Up** arrow in a column header to browse its parent in place. Drag items to a folder row or destination column. To copy or cut, select items and use **Ctrl+C** or **Ctrl+X**, then open or click the destination column and press **Ctrl+V**. Right-click for file actions. Press **Ctrl+Shift+N** to create a folder, **F2** to rename, or **Delete** to send the selection to the Recycle Bin. Press **Ctrl+Z** in the browser to undo a move, rename, copy, new file, new empty folder, or recoverable deletion during the current session. Close any affected editor tabs before deleting. Enter or double-click opens supported text files in the editor, launches executables, and opens other files with their Windows association. Right-click a file for **Open with…** or **Open in default app**. Right-click a folder or blank column space to open that folder in File Explorer or a terminal. The file menu can open Terminal or Git Bash in the containing folder. The folder menu can open Git Bash directly in that folder when Git for Windows is installed. Ctrl+S saves the highlighted tab.

File rows show **↓** for incoming changes, **↑** for outgoing changes, **M** for modified, **?** for untracked, **S** for staged, and **!** for conflicts. A folder gets a single dot when it contains affected files, including while collapsed. Hover over a marked row for details. The arrows use the latest fetched Git information.

Use the **Recycle Bin** toolbar button to open a column that shows deleted items, their original folders, and deletion dates. Select one or more items and choose **Restore** to put them back, or use **Delete permanently** to remove the selection. **Empty bin** clears the Windows Recycle Bin across all drives. Both permanent actions ask for confirmation.

Click **Git** in the toolbar to see remembered repositories and repositories found in the open columns or pinned folders. Use **Scan folder…** to find repositories under a projects folder. F-2 remembers the scan locations and shows pending work first. Use **Filter repositories** to narrow the list by name, path, branch, or status. The refresh button updates local status. **Check remotes** fetches tracked remotes for enabled repositories so incoming counts can catch up. The overview stays idle between checks. Scans skip directory links and report when a location is too large or partly inaccessible. Use **Pull** or **Push** beside a repository when a direct sync is available, or **Review** for diffs, staging, commits, and diverged branches.

New repositories show an **Enable Git** option inside **Set up**. F-2 remembers approval across launches. Use the detail view’s repository selector to browse to a repository or follow the active column. **Forget this repository** removes its saved approval. Git writes commits with the identity configured in Git. **Changes** shows collapsible Conflicts, Staged, and Unstaged groups. Each row has its own action. A file with both staged and unstaged edits appears in both groups. The commit button shows how many staged files will be included. Stage resolved conflicts individually before using **Stage all**. Enter a message to commit the staged changes. **Outgoing** and **Incoming** show filenames changed by commits on either side of the tracked branch. In **Sync**, **Fetch** updates the comparison and **Pull** fast-forwards a clean working tree. When both branches have new commits, **Merge incoming** merges the tracked branch into a clean working tree and pauses before committing. Use **Sync → Pull with rebase** to replay local commits onto the already fetched upstream. After resolving and staging conflicts, choose **Continue rebase** or use **Sync → Abort rebase**. Pull, merge, rebase, and push show a summary before they start. **Push** sends the reviewed commit position to the tracked branch. Git for Windows must be installed. Remote authentication uses the existing Git configuration.

Press **Ctrl+F** or click the toolbar search button to search the active folder and its subfolders by name. Results show their paths relative to that folder. Press **Esc** to return to the tree. Open and expanded folders refresh automatically when their contents change, and active search results also update.

Select an image, then scroll over the preview to browse images in that folder in the column’s sort order.

Select a file in **Changes**, **Staged**, **Incoming**, or **Outgoing** to see its read-only patch in the editor pane. **Changes** compares the saved working file with the index, and **Staged** shows what will go into the next commit. Changed images can show Before and After side by side. Close the preview to return to any open editor tabs. Drag the gap above Git or the image preview to resize the panel vertically. Double-click the image in the browser preview to open it in the Windows default app.

Conflicted files appear first in **Changes**. Double-click one or select **Resolve in editor**. Use **Next conflict** to jump between blocks, choose **Keep first**, **Keep second**, or **Keep both**, or edit the text directly. Use **Save and stage** after clearing the markers, then **Commit merge** when all conflicts have been staged. For a binary file or deletion you have resolved in the working tree, right-click the file and choose **Stage working resolution**.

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
- **Privacy and security review.** GitHub’s current main history uses a neutral author and committer identity in the rewritten commits. Copies of the original public commits may still be accessible by old links or from existing clones. Gitleaks found no recognized secrets in the 15 audited commits or the checked working files. A targeted scan of the 550-file release payload found no matches for the known identifying details or local build paths. NuGet’s advisory data matched none of the 20 package versions checked.
# F-2-File-Finder

### Verification for 0.20.0

- The Git panel uses visible change groups and direct row actions. References: [Zed Git integration](https://zed.dev/docs/git) and [VS Code staging](https://code.visualstudio.com/docs/sourcecontrol/staging-commits).
- Core checks exercised an in-progress rebase, abort, continued resolution, and reading both sides of an image diff from Git.

### Verification for 0.21.0

- **PASS — Build and checks.** The Windows x64 Debug build completed with zero warnings and errors. The checks passed with 111 standard cases and five additional sync cases using two disposable clones of a local remote.
- **PASS — Windows UI smoke.** Opened the repository overview, inspected a remembered repository in Review, and returned to the cached overview.
- **Scope of verification.** The remote checks used a local Git remote. The existing installer is for 0.18.0.
