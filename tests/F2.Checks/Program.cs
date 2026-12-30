using System.Diagnostics;
using System.Text;
using F2.Core;

string root = Directory.CreateTempSubdirectory("F2-checks-").FullName;
try
{
    string branch = Directory.CreateDirectory(Path.Combine(root, "branch")).FullName;
    string leaf = Directory.CreateDirectory(Path.Combine(branch, "leaf")).FullName;
    string sibling = Directory.CreateDirectory(Path.Combine(root, "sibling")).FullName;
    string note = Path.Combine(leaf, "note.txt");

    var state = new NavigationState();
    ColumnNavigation left = state.OpenColumn(root);
    ColumnNavigation right = state.OpenColumn(sibling, left);
    ColumnNavigation middle = state.OpenColumn(leaf, left);
    Check(state.Columns.SequenceEqual(new[] { left, middle, right }) && state.Active == middle,
        "Opening beside a column preserves the columns already on its right");
    Check(state.Reorder(right, 0) && state.Columns.SequenceEqual(new[] { right, left, middle }) && state.Active == middle,
        "Reordering a column preserves its identity and the active column");
    Check(state.Reorder(right, 2) && !state.Reorder(right, 2) && !state.Reorder(middle, -1) &&
          state.Columns.SequenceEqual(new[] { left, middle, right }),
        "A column can move back without invalid or unchanged indices altering the order");
    Check(state.OpenColumn(leaf, left) == middle && state.Columns.Count == 3,
        "Opening the same adjacent folder reuses its column");
    ColumnNavigation duplicateColumn = state.OpenColumn(leaf, left, reuseAdjacent: false);
    Check(state.Active == duplicateColumn && state.Columns.SequenceEqual(new[] { left, duplicateColumn, middle, right }),
        "Explicitly opening a new column keeps the existing adjacent column even for the same folder");
    state.Close(duplicateColumn);

    left.Sort = FolderSort.Oldest;
    Check(middle.Sort == FolderSort.Newest && right.Sort == FolderSort.Newest,
        "Every column starts with newest first and keeps its own sort");
    left.SetExpanded(branch, true);
    Check(left.IsExpanded(branch) && !middle.IsExpanded(branch), "Inline expansion belongs to one column");
    left.Visit(branch);
    right.Visit(leaf);
    left.Visit(left.Parent!);
    Check(left.Path == root && right.Path == leaf && middle.Path == leaf && left.Sort == FolderSort.Oldest,
        "Up changes the target column in place and preserves its sorting and neighboring paths");
    left.Visit(left.Back!, HistoryMove.Back);
    Check(left.Path == branch && left.Forward == root && right.Back == sibling, "Back and Forward history is per column");
    left.Visit(left.Forward!, HistoryMove.Forward);
    Check(left.Path == root && right.Path == leaf, "Forward leaves other columns alone");
    left.Visit(left.Back!, HistoryMove.Back);
    left.Visit(leaf);
    Check(left.Forward is null, "New navigation clears only that column's forward history");

    state.Focus(note);
    state.UpdateSelection([note, sibling], []);
    Check(state.FocusedItem == note && state.Selected.Count == 2, "Selection remains available across columns");
    state.ForgetEntry(note);
    Check(state.FocusedItem is null && !state.Selected.Contains(note), "Missing entries clear stale selection and focus");

    string movedBranch = Path.Combine(sibling, "moved branch");
    state.ApplyMove(branch, movedBranch);
    string movedLeaf = Path.Combine(movedBranch, "leaf");
    Check(left.Path == movedLeaf && left.Back == movedBranch && right.Path == movedLeaf &&
          middle.Path == movedLeaf && left.IsExpanded(movedBranch),
        "Columns, their histories, and their expanded paths follow a moved folder");

    state.Activate(middle);
    Check(state.Close(middle) && state.Columns.SequenceEqual(new[] { left, right }) && state.Active == left,
        "Closing a column keeps the others in place and selects a neighbor");
    Check(state.Close(right) && !state.Close(left), "The last column stays open");

    state.Focus(Path.Combine(movedLeaf, "note.txt"));
    state.UpdateSelection([Path.Combine(movedLeaf, "note.txt")], []);
    state.ApplyRemoval(movedBranch);
    Check(left.Path == sibling && left.Back == root && !left.IsExpanded(movedBranch) &&
          state.FocusedItem is null && state.Selected.SetEquals([sibling]),
        "Deleting a folder returns affected columns to its parent and removes stale history and selection");

    Check(LocalPaths.Chain(branch, sibling).Count == 0, "Sibling paths are outside the ancestor chain");
    Expect<ArgumentException>(() => LocalPaths.Normalize(@"C:\test.txt:alternate"), "Alternate data streams are rejected");

    List<BrowserEntry> entries = await ListAsync(root);
    Check(entries.Select(x => x.Path).ToHashSet(LocalPaths.Comparer).SetEquals(new[] { branch, sibling }) &&
          entries.All(x => x.IsFolder), "Enumeration returns immediate entries only");
    Check((await ListAsync(leaf)).Count == 0, "An empty folder returns zero entries");
    string earlyFolder = Directory.CreateDirectory(Path.Combine(leaf, "Early folder")).FullName;
    string lateFolder = Directory.CreateDirectory(Path.Combine(leaf, "Late folder")).FullName;
    string small = Path.Combine(leaf, "file2.txt");
    string big = Path.Combine(leaf, "file10.png");
    await File.WriteAllBytesAsync(small, new byte[3]);
    await File.WriteAllBytesAsync(big, new byte[12]);
    var early = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    Directory.SetLastWriteTimeUtc(earlyFolder, early);
    Directory.SetLastWriteTimeUtc(lateFolder, early.AddDays(1));
    File.SetLastWriteTimeUtc(small, early.AddDays(2));
    File.SetLastWriteTimeUtc(big, early.AddDays(3));
    var sortable = await ListAsync(leaf);
    string[] Sorted(FolderSort sort) => FolderSorting.Order(sortable, sort).Select(entry => entry.Path).ToArray();
    Check(Sorted(FolderSort.Newest).SequenceEqual([lateFolder, earlyFolder, big, small]) &&
          Sorted(FolderSort.Oldest).SequenceEqual([earlyFolder, lateFolder, small, big]),
        "Modified dates sort folders and files independently with folders first");
    Check(Sorted(FolderSort.NameAscending).SequenceEqual([earlyFolder, lateFolder, small, big]) &&
          Sorted(FolderSort.NameDescending).SequenceEqual([lateFolder, earlyFolder, big, small]),
        "Name sorting compares numeric file names in both directions");
    Check(Sorted(FolderSort.Largest).SequenceEqual([earlyFolder, lateFolder, big, small]) &&
          Sorted(FolderSort.Smallest).SequenceEqual([earlyFolder, lateFolder, small, big]) &&
          Sorted(FolderSort.Type).SequenceEqual([earlyFolder, lateFolder, big, small]),
        "File size and extension sorts keep folders first in name order");
    await ExpectAsync<IOException>(() => ListAsync(Path.Combine(root, "missing")),
        "A missing folder reports a recoverable error");
    using (var work = new CancellationTokenSource())
    {
        await using var listing = FolderReader.ReadAsync(root, work.Token).GetAsyncEnumerator();
        Check(await listing.MoveNextAsync() && listing.Current.Count == entries.Count, "A small directory arrives in one batch");
        work.Cancel();
        await ExpectAsync<OperationCanceledException>(() => listing.MoveNextAsync().AsTask(),
            "An obsolete listing yields no more batches after cancellation");
    }

    string metadata = Directory.CreateDirectory(Path.Combine(leaf, ".git")).FullName;
    await File.WriteAllTextAsync(Path.Combine(metadata, "fileMetadata.txt"), "");
    FolderSearchResult search = FolderReader.Search(root, "FILE", 10);
    Check(search.Entries.Select(entry => entry.Path).ToHashSet(LocalPaths.Comparer).SetEquals([small, big]) &&
          !search.Limited, "Folder search finds nested names case-insensitively and skips Git metadata contents");
    FolderSearchResult limited = FolderReader.Search(root, "file", 1);
    Check(limited.Limited && limited.Entries.Count == 1, "Folder search reports when more results match its limit");
    Check(FolderReader.Search(root, "Late folder", 10).Entries is [{ IsFolder: true }],
        "Folder search includes matching directory names");
    using (var searchCancellation = new CancellationTokenSource())
    {
        searchCancellation.Cancel();
        Expect<OperationCanceledException>(() => FolderReader.Search(root, "file", 10, searchCancellation.Token),
            "Folder search responds to cancellation");
    }

    string largeFolder = Directory.CreateDirectory(Path.Combine(root, "large")).FullName;
    for (int i = 0; i < 10_000; i++)
    {
        File.Create(Path.Combine(largeFolder, $"entry-{i:D5}.txt")).Dispose();
    }
    var timing = Stopwatch.StartNew();
    int total = 0;
    long firstBatch = -1;
    await foreach (var batch in FolderReader.ReadAsync(largeFolder))
    {
        if (total == 0)
        {
            firstBatch = timing.ElapsedMilliseconds;
        }
        total += batch.Count;
    }
    Check(total == 10_000 && firstBatch >= 0, $"Enumerated all 10,000 entries ({firstBatch} ms first batch, {timing.ElapsedMilliseconds} ms total)");

    string moveSource = Directory.CreateDirectory(Path.Combine(root, "move-source")).FullName;
    string moveDestination = Directory.CreateDirectory(Path.Combine(root, "move-destination")).FullName;
    string movePicture = Path.Combine(moveSource, "art.png");
    byte[] pictureBytes = [0x89, 0x50, 0x4e, 0x47, 0xff];
    await File.WriteAllBytesAsync(movePicture, pictureBytes);
    string moveFolder = Directory.CreateDirectory(Path.Combine(moveSource, "assets")).FullName;
    string moveChild = Path.Combine(moveFolder, "nested.txt");
    await File.WriteAllTextAsync(moveChild, "payload");
    Expect<IOException>(() => FileTransfers.IntoFolder([moveFolder], moveFolder, FileTransferKind.Move), "A folder cannot move into itself");
    string descendant = Directory.CreateDirectory(Path.Combine(moveFolder, "descendant")).FullName;
    Expect<IOException>(() => FileTransfers.IntoFolder([moveFolder], descendant, FileTransferKind.Move), "A folder cannot move into a descendant");

    string collision = Path.Combine(moveDestination, "art.png");
    await File.WriteAllTextAsync(collision, "existing");
    Expect<IOException>(() => FileTransfers.IntoFolder([moveFolder, movePicture], moveDestination, FileTransferKind.Move),
        "A name conflict blocks the batch before any move");
    Check(Directory.Exists(moveFolder) && File.Exists(movePicture) &&
          await File.ReadAllTextAsync(collision) == "existing", "A conflict preserves both locations");
    File.Delete(collision);
    FileTransferResult moved = FileTransfers.IntoFolder([movePicture, moveFolder, moveChild], moveDestination, FileTransferKind.Move);
    Check(moved.Error is null && moved.CompletedSources.Count == 2 && !File.Exists(movePicture) && !Directory.Exists(moveFolder),
        "Files and folders move once, including when a selected folder contains a selected file");
    Check(Enumerable.SequenceEqual(pictureBytes, await File.ReadAllBytesAsync(collision)) &&
          await File.ReadAllTextAsync(Path.Combine(moveDestination, "assets", "nested.txt")) == "payload",
        "Moved binary and nested files retain their bytes");

    string assets = Path.Combine(moveDestination, "assets");
    string copyDestination = Directory.CreateDirectory(Path.Combine(root, "copy-destination")).FullName;
    FileTransferResult copied = FileTransfers.IntoFolder([collision, assets, Path.Combine(assets, "nested.txt")],
        copyDestination, FileTransferKind.Copy);
    Check(copied.Error is null && copied.CompletedSources.Count == 2 && File.Exists(collision) && Directory.Exists(assets),
        "Copy leaves the originals and copies a selected folder only once");
    Check(Enumerable.SequenceEqual(pictureBytes, await File.ReadAllBytesAsync(Path.Combine(copyDestination, "art.png"))) &&
          await File.ReadAllTextAsync(Path.Combine(copyDestination, "assets", "nested.txt")) == "payload" &&
          Directory.Exists(Path.Combine(copyDestination, "assets", "descendant")) &&
          Directory.GetFileSystemEntries(copyDestination).Length == 2,
        "Copy preserves bytes, nested empty folders, and removes completed staging folders");
    Expect<IOException>(() => FileTransfers.IntoFolder([assets], Path.Combine(assets, "descendant"), FileTransferKind.Copy),
        "Copy into a descendant is rejected");
    Expect<IOException>(() => FileTransfers.IntoFolder([collision], copyDestination, FileTransferKind.Copy),
        "Copy refuses to overwrite an existing destination");

    FileTransferResult duplicate = FileTransfers.IntoFolder([collision, assets], moveDestination, FileTransferKind.Copy);
    FileTransferResult secondDuplicate = FileTransfers.IntoFolder([collision], moveDestination, FileTransferKind.Copy);
    Check(duplicate.Error is null && secondDuplicate.Error is null &&
          Enumerable.SequenceEqual(pictureBytes, await File.ReadAllBytesAsync(Path.Combine(moveDestination, "art - Copy.png"))) &&
          Enumerable.SequenceEqual(pictureBytes, await File.ReadAllBytesAsync(Path.Combine(moveDestination, "art - Copy (2).png"))) &&
          Directory.Exists(Path.Combine(moveDestination, "assets - Copy", "descendant")),
        "Same-folder paste generates unused copy names for files and folders");

    string renamedPicture = FileEdits.Rename(collision, "renamed.png");
    string upperPicture = FileEdits.Rename(renamedPicture, "RENAMED.png");
    string renamedFolder = FileEdits.Rename(assets, "website assets");
    Check(Directory.EnumerateFiles(moveDestination).Contains(upperPicture, StringComparer.Ordinal) &&
          !File.Exists(collision) && File.ReadAllBytes(upperPicture).SequenceEqual(pictureBytes) &&
          !Directory.Exists(assets) && File.ReadAllText(Path.Combine(renamedFolder, "nested.txt")) == "payload",
        "Renaming a folder, a file, or its letter case preserves contents");
    Expect<IOException>(() => FileEdits.Rename(upperPicture, @"..\escape.png"), "Rename stays in the same folder");
    Expect<IOException>(() => FileEdits.Rename(upperPicture, "COM¹.txt"), "Rename rejects Windows device names");
    Expect<IOException>(() => FileEdits.Rename(upperPicture, "art - Copy.png"), "Rename cannot replace a different file");

    string keepSource = Path.Combine(moveSource, "same.txt");
    string keepExisting = Path.Combine(moveDestination, "same.txt");
    await File.WriteAllTextAsync(keepSource, "incoming");
    await File.WriteAllTextAsync(keepExisting, "existing");
    Expect<FileNameConflictException>(() => FileTransfers.IntoFolder([keepSource], moveDestination, FileTransferKind.Move),
        "A move conflict is reported before any files change");
    FileTransferResult kept = FileTransfers.IntoFolder([keepSource], moveDestination, FileTransferKind.Move, keepBoth: true);
    TransferredItem keptItem = kept.Completed.Single();
    Check(kept.Error is null && keptItem.Destination == Path.Combine(moveDestination, "same - Copy.txt") &&
          await File.ReadAllTextAsync(keptItem.Destination) == "incoming" && await File.ReadAllTextAsync(keepExisting) == "existing",
        "Keep both preserves an existing file and reports the moved file's actual name");
    LocalFileIdentity moveIdentity = LocalFileIdentity.Read(keptItem.Destination);
    await File.WriteAllTextAsync(keepSource, "replacement");
    Expect<IOException>(() => FileEdits.UndoMove(keptItem.Destination, keepSource, moveIdentity),
        "Undo cannot overwrite an item that now occupies the original path");
    File.Delete(keepSource);
    FileEdits.UndoMove(keptItem.Destination, keepSource, moveIdentity);
    Check(await File.ReadAllTextAsync(keepSource) == "incoming" && !File.Exists(keptItem.Destination),
        "Undo restores a moved file from its conflict-adjusted destination");
    string unrelated = Path.Combine(moveDestination, "unrelated.txt");
    await File.WriteAllTextAsync(unrelated, "unrelated");
    Expect<IOException>(() => FileEdits.UndoMove(unrelated, keepSource, moveIdentity),
        "Undo rejects an unrelated file at the recorded destination");

    string newFolder = FileEdits.CreateFolder(moveDestination, "New Folder");
    LocalFileIdentity folderIdentity = LocalFileIdentity.Read(newFolder);
    Expect<IOException>(() => FileEdits.CreateFolder(moveDestination, "New Folder"),
        "New Folder refuses an existing name");
    Expect<IOException>(() => FileEdits.CreateFolder(moveDestination, @"..\escape"),
        "New Folder cannot escape the selected folder");
    string newFile = FileEdits.CreateFile(newFolder, "keep.txt");
    Check(newFile == Path.Combine(newFolder, "keep.txt") && new FileInfo(newFile).Length == 0,
        "New File creates an empty file with the requested name");
    await File.WriteAllTextAsync(newFile, "keep");
    Expect<IOException>(() => FileEdits.CreateFile(newFolder, "keep.txt"), "New File refuses an existing name");
    Check(await File.ReadAllTextAsync(newFile) == "keep", "New File preserves the contents of an existing file");
    Expect<IOException>(() => FileEdits.UndoNewFolder(newFolder, folderIdentity), "Undo preserves nonempty folders");
    File.Delete(newFile);
    FileEdits.UndoNewFolder(newFolder, folderIdentity);
    Check(!Directory.Exists(newFolder), "Undo removes a newly created empty folder");

    string draftFolder = Directory.CreateDirectory(Path.Combine(moveSource, "drafts")).FullName;
    string draftPath = Path.Combine(draftFolder, "draft.txt");
    await File.WriteAllTextAsync(draftPath, "before");
    string stampedPath = Path.Combine(copyDestination, "assets");
    var copiedState = new CopiedItemState(stampedPath);
    copiedState.RequireUnchanged(stampedPath);
    await File.AppendAllTextAsync(Path.Combine(stampedPath, "nested.txt"), "edited after copying");
    Expect<IOException>(() => copiedState.RequireUnchanged(stampedPath),
        "Undo Copy protects nested files modified after copying");

    var moveWorkspace = new DocumentWorkspace();
    TextDocument draft = await moveWorkspace.OpenAsync(draftPath);
    draft.Edit("unsaved while moving");
    FileTransferResult movedDrafts = FileTransfers.IntoFolder([draftFolder], moveDestination, FileTransferKind.Move);
    string newDraftFolder = Path.Combine(moveDestination, "drafts");
    moveWorkspace.ApplyMove(draftFolder, newDraftFolder);
    Check(movedDrafts.Error is null && draft.IsDirty && draft.Path == Path.Combine(newDraftFolder, "draft.txt"),
        "An open buffer keeps its edits and follows its moved folder");
    await draft.SaveAsync();
    Check(!File.Exists(draftPath) && await File.ReadAllTextAsync(draft.Path) == "unsaved while moving",
        "Saving an open document after its folder moves writes to the new path");

    Check(MediaDisplay.PlaybackTime(TimeSpan.Zero, TimeSpan.Zero) == "0:00 / --:--" &&
        MediaDisplay.PlaybackTime(TimeSpan.FromSeconds(61.9), TimeSpan.FromSeconds(195)) == "1:01 / 3:15",
        "Playback time shows elapsed and total minutes with a placeholder while loading");
    Check(MediaDisplay.PlaybackTime(TimeSpan.FromSeconds(3723), TimeSpan.FromSeconds(7350)) == "1:02:03 / 2:02:30" &&
        MediaDisplay.PlaybackTime(TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(10)) == "0:10 / 0:10",
        "Playback clocks retain hours and cap the final position at the duration");
    Check(MediaDisplay.FileSize(0) == "0 B" && MediaDisplay.FileSize(1023) == "1023 B" &&
        MediaDisplay.FileSize(1536) == "1.5 KB" && MediaDisplay.FileSize(1048576) == "1 MB" &&
        MediaDisplay.FileSize(4294967296L) == "4 GB", "Media file sizes cover bytes through large videos");

    // The preview wheel is one mixed sequence: media and text together, in
    // folder list order, skipping anything not previewable.
    string[] mixed = ["song.mp3", "notes.md", "cover.png", "readme.txt", "clip.mp4", "archive.zip", "guide.markdown"];
    Check(PreviewFiles.Classify("notes.MD") == PreviewKind.Text &&
          PreviewFiles.Classify("guide.markdown") == PreviewKind.Text &&
          PreviewFiles.Classify("readme.txt") == PreviewKind.Text &&
          PreviewFiles.Classify("song.mp3") == PreviewKind.Audio &&
          PreviewFiles.Classify("cover.png") == PreviewKind.Image &&
          PreviewFiles.Classify("clip.mp4") == PreviewKind.Video &&
          PreviewFiles.Classify("manual.PDF") == PreviewKind.Pdf &&
          PreviewFiles.Classify("archive.zip") is null &&
          PreviewFiles.Classify("folder.md") == PreviewKind.Text,
        "Preview classification mixes text with images, audio and video");
    Check(PreviewFiles.Classify("Program.cs") == PreviewKind.Text &&
          PreviewFiles.Classify("F2.App.csproj") == PreviewKind.Text &&
          PreviewFiles.Classify("app.tsx") == PreviewKind.Text &&
          PreviewFiles.Classify("data.json") == PreviewKind.Text &&
          PreviewFiles.Classify("style.scss") == PreviewKind.Text &&
          PreviewFiles.Classify("deploy.ps1") == PreviewKind.Text &&
          PreviewFiles.Classify("run.sh") == PreviewKind.Text &&
          PreviewFiles.Classify("query.sql") == PreviewKind.Text &&
          PreviewFiles.Classify("table.csv") == PreviewKind.Text &&
          PreviewFiles.Classify(".env.example") == PreviewKind.Text &&
          PreviewFiles.Classify("README") == PreviewKind.Text &&
          PreviewFiles.Classify("LICENSE-MIT") == PreviewKind.Text &&
          PreviewFiles.Classify("Makefile") == PreviewKind.Text &&
          PreviewFiles.Classify("Dockerfile") == PreviewKind.Text &&
          PreviewFiles.Classify(".gitignore") == PreviewKind.Text &&
          PreviewFiles.Classify(".editorconfig") == PreviewKind.Text &&
          PreviewFiles.Classify(".env") is null &&
          PreviewFiles.Classify("setup.exe") is null &&
          PreviewFiles.Classify("photo.png") == PreviewKind.Image,
        "Inline editing covers code/config extensions and extensionless text names, not .env or binaries");
    List<int> forward = [];
    int atForward = 0;
    while (PreviewFiles.Step(mixed, atForward, 1, 1) is int nextForward && nextForward >= 0)
    {
        forward.Add(nextForward);
        atForward = nextForward;
    }
    Check(forward.SequenceEqual([1, 2, 3, 4, 6]),
        "Wheel forward goes song.mp3, notes.md, cover.png, readme.txt, clip.mp4, guide.markdown, skipping the zip");
    List<int> backward = [];
    int atBackward = 6;
    while (PreviewFiles.Step(mixed, atBackward, -1, 1) is int nextBackward && nextBackward >= 0)
    {
        backward.Add(nextBackward);
        atBackward = nextBackward;
    }
    Check(backward.SequenceEqual([4, 3, 2, 1, 0]),
        "Wheel backward walks the same mixed sequence in reverse");
    Check(PreviewFiles.Step(mixed, 6, 1, 1) == -1 && PreviewFiles.Step(mixed, 0, -1, 1) == -1 &&
          PreviewFiles.Step(mixed, 0, 1, 3) == 3 && PreviewFiles.Step(mixed, 0, 1, 99) == 6 &&
          PreviewFiles.Step(["a.zip", "", "b.md"], 0, 1, 1) == 2,
        "Preview stepping stops at the ends, counts notches and skips blanked entries");
    Check(PreviewFiles.Step(["a.png", "b.pdf", "c.md"], 0, 1, 1) == 1 &&
          PreviewFiles.Step(["a.png", "b.pdf", "c.md"], 1, 1, 1) == 2 &&
          PreviewFiles.Step(["a.png", "b.pdf", "c.md"], 2, -1, 1) == 1,
        "PDFs sit in the same mixed wheel sequence as media and text");

    Check(TextPreview.Decode(Encoding.UTF8.GetBytes("one\ntwo\r\nthree"), truncated: false) ==
          "one\r\ntwo\r\nthree", "Text preview normalizes line endings for display");
    Check(TextPreview.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("bom")], truncated: false) == "bom",
        "Text preview strips a UTF-8 BOM");
    byte[] splitCharacter = [.. Encoding.UTF8.GetBytes("caf"), 0xC3];
    Check(TextPreview.Decode(splitCharacter, truncated: true) == "caf",
        "Text preview drops a character split by the preview cap");
    Expect<InvalidDataException>(() => TextPreview.Decode(splitCharacter, truncated: false),
        "Text preview rejects invalid UTF-8 when not truncated");
    Expect<InvalidDataException>(() => TextPreview.Decode([0x61, 0, 0x62], truncated: false),
        "Text preview rejects binary control characters");
    Expect<InvalidDataException>(() =>
        TextPreview.Decode([.. Encoding.UTF8.GetBytes("ok"), 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], truncated: true),
        "Text preview does not trim its way past real binary content");

    Check(TerminalText.StripAnsi("\u001b[32mready\u001b[0m in \u001b[1m333 ms\u001b[22m") == "ready in 333 ms" &&
          TerminalText.StripAnsi("\u001b]0;window title\aoutput") == "output" &&
          TerminalText.StripAnsi("plain") == "plain",
        "Terminal output strips color and title escape sequences");
    Check(TerminalText.FindLocalhostUrl("  Local:   http://localhost:5173/") == "http://localhost:5173/" &&
          TerminalText.FindLocalhostUrl("ready at http://127.0.0.1:8080/app.") == "http://127.0.0.1:8080/app" &&
          TerminalText.FindLocalhostUrl("see https://example.org:5173/ and http://localhost") == "http://localhost" &&
          TerminalText.FindLocalhostUrl("no server here") is null,
        "Terminal finds localhost URLs and ignores remote ones");
    Check(TerminalShells.Candidates(TerminalShellKind.GitBash, "PF", "PF86", "Local", "System32")
              .Select(path => path.Replace('\\', '/')).SequenceEqual(
              ["PF/Git/usr/bin/bash.exe", "PF/Git/bin/bash.exe",
               "PF86/Git/usr/bin/bash.exe", "PF86/Git/bin/bash.exe",
               "Local/Programs/Git/usr/bin/bash.exe", "Local/Programs/Git/bin/bash.exe"]) &&
          TerminalShells.Candidates(TerminalShellKind.PowerShell, "PF", "PF86", "Local", "System32")
              .Select(path => path.Replace('\\', '/')).SequenceEqual(
              ["System32/WindowsPowerShell/v1.0/powershell.exe"]),
        "Terminal shell candidates prefer Git Bash usr/bin and built-in PowerShell");

    const string marker = "\u001fF2PROMPT-test\u001f";
    var terminalLog = new TerminalLog(marker);
    Check(terminalLog.Append("bash: cannot set terminal process group (-1): Inappropriate ioctl for device\n" +
                             "bash: no job control in this shell\n").Count == 0 &&
          terminalLog.Text == "", "Terminal log hides bash job-control warnings from piped stdin");
    var prompts = terminalLog.Append($"\u001b[32mVITE ready\u001b[0m\n  Local: http://localhost:5173/\n{marker}C:\\Projects\\SoundThing{marker}\n");
    Check(prompts.SequenceEqual(["C:\\Projects\\SoundThing"]) &&
          terminalLog.Text == "VITE ready\n  Local: http://localhost:5173/\n",
        "Terminal log strips ANSI, removes the prompt sentinel and reports the working directory");
    terminalLog.Append("building 10%\rbuilding 90%\rbuilding done\n");
    Check(terminalLog.Text.EndsWith("building done\n", StringComparison.Ordinal) &&
          !terminalLog.Text.Contains("10%", StringComparison.Ordinal),
        "Terminal log collapses carriage-return progress lines");
    terminalLog.Append("split escape \u001b[3");
    terminalLog.Append("2mgreen\u001b[0m\n");
    Check(terminalLog.Text.EndsWith("split escape green\n", StringComparison.Ordinal),
        "Terminal log handles escape sequences split across chunks");
    var glued = new TerminalLog(marker);
    Check(glued.Append($"done{marker}C:\\work{marker}\n").SequenceEqual(["C:\\work"]) &&
          glued.Text == "done\n", "Terminal log keeps output that shares the sentinel line");
    var capped = new TerminalLog(marker);
    capped.Append(new string('x', TerminalLog.MaximumCharacters + 5000) + "\nlast line\n");
    Check(capped.Length <= TerminalLog.MaximumCharacters &&
          capped.Text.EndsWith("last line\n", StringComparison.Ordinal),
        "Terminal log caps scrollback from the top");
    capped.TruncateTo(4);
    Check(capped.Text == "xxxx", "Terminal log truncates back to a startup mark");
    var blanks = new TerminalLog(marker);
    blanks.Append("one\n\n\n\ntwo\n\n");
    blanks.Append($"\n{marker}C:\\work{marker}\n\n\nthree\n");
    Check(blanks.Text == "one\n\ntwo\n\nthree\n",
        "Terminal log collapses blank-line runs to one, across chunks and around the sentinel");

    TerminalTabState terminalTabs = TerminalTabStore.Deserialize(TerminalTabStore.Serialize(
        [
            new TerminalTabEntry(TerminalShellKind.GitBash, "C:\\Projects\\SoundThing", "npm run dev"),
            new TerminalTabEntry(TerminalShellKind.PowerShell, "C:\\Projects\\SoundThing", null),
            new TerminalTabEntry(TerminalShellKind.GitBash, "C:\\Users\\Alex", "  git status  "),
        ], activeIndex: 2));
    Check(terminalTabs.Tabs.Count == 3 && terminalTabs.ActiveIndex == 2 &&
          terminalTabs.Tabs[0].Kind == TerminalShellKind.GitBash &&
          terminalTabs.Tabs[0].LastCommand == "npm run dev" &&
          terminalTabs.Tabs[1].Kind == TerminalShellKind.PowerShell &&
          terminalTabs.Tabs[1].LastCommand is null &&
          terminalTabs.Tabs[2].LastCommand == "git status",
        "Terminal tabs round-trip shell, folder, last command and active tab, duplicates kept");
    Check(TerminalTabStore.Deserialize("not json").Tabs.Count == 0 &&
          TerminalTabStore.Deserialize(null).Tabs.Count == 0 &&
          TerminalTabStore.Deserialize("{\"nope\":1}").Tabs.Count == 0 &&
          TerminalTabStore.Deserialize("not json").ActiveIndex == -1,
        "Corrupt terminal tab state yields no tabs instead of throwing");
    TerminalTabState messyTabs = TerminalTabStore.Deserialize(
        "{\"Tabs\":[{\"Kind\":\"powershell\",\"Folder\":\"C:\\\\work\",\"LastCommand\":\"  \"}," +
        "{\"Kind\":\"fish\",\"Folder\":\"C:\\\\other\"}," +
        "{\"Kind\":\"git-bash\"}," +
        "42]," +
        "\"ActiveIndex\":9}");
    Check(messyTabs.Tabs.Count == 2 && messyTabs.ActiveIndex == 1 &&
          messyTabs.Tabs[0].LastCommand is null &&
          messyTabs.Tabs[1].Kind == TerminalShellKind.GitBash,
        "Terminal tab state skips folderless entries, defaults unknown shells and clamps the active tab");
    IReadOnlyList<TerminalTabEntry> cappedTabs = TerminalTabStore.Deserialize(TerminalTabStore.Serialize(
        Enumerable.Range(0, TerminalTabStore.MaximumTabs + 5)
            .Select(i => new TerminalTabEntry(
                TerminalShellKind.GitBash, $"C:\\work{i}", new string('x', 5000)))
            .ToList(), activeIndex: 0)).Tabs;
    Check(cappedTabs.Count == TerminalTabStore.MaximumTabs &&
          cappedTabs[0].LastCommand!.Length == TerminalTabStore.MaximumCommandLength,
        "Terminal tab state caps remembered tabs and command length");

    string markdown = Path.Combine(root, "README.md");
    var clip = MarkdownMedia.Resolve(markdown, "media/short%20clip.MP4#intro");
    Check(clip is { Kind: MediaKind.Video, Remote: null } &&
        clip.Location == Path.Combine(root, "media", "short clip.MP4"), "Markdown resolves relative video paths and escaped spaces");
    Check(MarkdownMedia.Resolve(markdown, "./cover.gif")?.Kind == MediaKind.Image &&
          MarkdownMedia.Resolve(markdown, "art/vector.svg")?.Kind == MediaKind.Image &&
          MarkdownMedia.Resolve(markdown, "track.FLAC")?.Kind == MediaKind.Audio,
          "Markdown shares file preview formats for artwork, animations and audio");
    const string attachment = "https://github.com/user-attachments/assets/99100000-1000-4000-8000-111111111111";
    Check(MarkdownMedia.Resolve(markdown, attachment) is { Kind: MediaKind.Video, Remote: not null } &&
        MarkdownMedia.Resolve(markdown, "https://example.org/music.wav?test") is { Kind: MediaKind.Audio, Remote: not null },
        "GitHub attachment URLs and direct HTTPS media require explicit remote loading");
    Check(new[] { "../private.mp4", "%2e%2e/private.gif", @"\\server\video.mp4", "//host/image.jpg",
        @"C:\local.mp3", "file:///C:/local.gif", "http://example.org/test.mp4", "javascript:foo.mp4",
        "track:stream.wav", "https://github.com.evil.test/user-attachments/assets/abc", "text.md",
        "https://github.com/user-attachments/assets/not-an-id" }.All(x => MarkdownMedia.Resolve(markdown, x) == null),
        "Markdown rejects path escapes, unsupported URLs, false attachments and nonmedia");
    Check(MarkdownMedia.AcceptRedirect(new Uri(attachment), new Uri("https://private-user-images.githubusercontent.com/file")) &&
        !MarkdownMedia.AcceptRedirect(new Uri(attachment), new Uri("https://githubusercontent.com.example.org/file")) &&
        !MarkdownMedia.AcceptRedirect(new Uri(attachment), new Uri("http://github.com/file")),
        "GitHub media redirects cannot downgrade or change to an unrelated host");

    var log = new GitBatchLog();
    var outcomes = new List<GitBatchResult>
    {
        new("one", GitBatchState.Succeeded, "Pulled one."),
        new("two", GitBatchState.Skipped, "Repository missing"),
        new("three", GitBatchState.Failed, "Fetch failed"),
    };
    log.Add("Pull", outcomes);
    outcomes.Clear();
    var report = log.Reports.Single();
    var problems = report.Describe(true);
    Check(report.Summary == "Pull finished. 1 succeeded, 1 skipped, 1 failed." &&
        problems.Contains("Repository missing") && problems.Contains("Fetch failed") &&
        problems.IndexOf("Fetch failed") < problems.IndexOf("Repository missing") &&
        !problems.Contains("Pulled one.") && report.Describe(false).Contains("Pulled one."),
        "Batch log preserves counts, shows failures first and filters successes");
    for (int i = 0; i < 11; i++) log.Add("Push", [new($"repo{i}", GitBatchState.Skipped, "No outgoing commits")]);
    Check(log.Reports.Count == 10 && log.Reports[0].Results.Single().Root == "repo10" &&
        log.Reports[^1].Results.Single().Root == "repo1", "Batch log retains the ten latest runs including all-skipped batches");

    string approvals = Path.Combine(root, "approvals");
    string project = Directory.CreateDirectory(Path.Combine(root, "approval-project")).FullName;
    string markerPath = Directory.CreateDirectory(Path.Combine(project, ".git")).FullName;
    var store = new GitApprovalStore(approvals);
    Check(store.Check(project) == GitApproval.New, "New repositories require approval");
    store.Remember(project);
    File.WriteAllText(Path.Combine(markerPath, "FETCH_HEAD"), "changed");
    var reopened = new GitApprovalStore(approvals);
    Check(reopened.Check(project.ToUpperInvariant() + "\\") == GitApproval.Approved,
        "Reopening with changed path casing or a trailing separator preserves Git approval after a fetch");
    using (File.Open(store.RecordPath(project), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Expect<IOException>(() => reopened.Check(project), "Locked approvals surface a read error instead of requiring setup");
    Check(reopened.Check(project) == GitApproval.Approved, "Approval recovers after a temporary lock");
    Directory.Move(markerPath, markerPath + "-old");
    Directory.CreateDirectory(markerPath);
    Check(reopened.Check(project) == GitApproval.Replaced, "Replacement metadata never inherits approval");
    File.WriteAllText(store.RecordPath(project), "{");
    Check(store.Check(project) == GitApproval.Invalid, "Corrupt approval is distinguished from an unknown repository");

    string gitRoot = Path.Combine(root, "status");
    var gitPaths = new GitPathStatus();
    gitPaths.Add(gitRoot, new GitStatus("main", "origin/main", 1, 1, "fixture",
        [new GitChange("site/images/logo.png", 'M', 'M'), new GitChange("draft.txt", '?', '?')],
        ["site/index.html"], ["site/images/logo.png", "site/images/new.png"]));
    Check(gitPaths.Get(Path.Combine(gitRoot, "site", "images", "logo.png"), false) ==
          (GitPathState.Modified | GitPathState.Staged | GitPathState.Incoming),
        "File markers retain simultaneous local, staged, and incoming changes");
    Check(gitPaths.Get(Path.Combine(gitRoot, "site"), true) ==
          (GitPathState.Modified | GitPathState.Staged | GitPathState.Incoming | GitPathState.Outgoing),
        "Collapsed folders inherit Git changes from nested paths");
    Check(gitPaths.Get(Path.Combine(gitRoot, "other"), true) == GitPathState.None &&
          gitPaths.Get(Path.Combine(gitRoot, "draft.txt"), false) == GitPathState.Untracked,
        "Git marks stay on affected paths and distinguish untracked files");

    string projects = Directory.CreateDirectory(Path.Combine(root, "projects")).FullName;
    string firstRepo = Directory.CreateDirectory(Path.Combine(projects, "first")).FullName;
    string gitMetadata = Directory.CreateDirectory(Path.Combine(firstRepo, ".git")).FullName;
    Directory.CreateDirectory(Path.Combine(gitMetadata, "ignored", ".git"));
    string secondRepo = Directory.CreateDirectory(Path.Combine(projects, "second")).FullName;
    Directory.CreateDirectory(Path.Combine(secondRepo, ".git"));
    string nestedRepo = Directory.CreateDirectory(Path.Combine(firstRepo, "nested")).FullName;
    File.WriteAllText(Path.Combine(nestedRepo, ".git"), "gitdir: disposable-test-marker");
    Check(GitRepositoryDiscovery.Inspect(firstRepo) == GitLocationState.Present,
        "Cleanup protects repositories with a Git marker");
    string returning = Path.Combine(root, "returning");
    Check(GitRepositoryDiscovery.Inspect(returning) == GitLocationState.Missing,
        "Cleanup recognizes a missing folder on an accessible drive");
    Directory.CreateDirectory(returning);
    Check(GitRepositoryDiscovery.Inspect(returning) == GitLocationState.Missing,
        "Cleanup recognizes a folder without Git metadata");
    File.WriteAllText(Path.Combine(returning, ".git"), "gitdir: ../worktree");
    Check(GitRepositoryDiscovery.Inspect(returning) == GitLocationState.Present,
        "A returning worktree with a Git file is protected on recheck");
    Check(GitRepositoryDiscovery.Inspect("invalid") == GitLocationState.Unavailable,
        "An invalid location is never classified as missing");
    var discovered = GitRepositoryDiscovery.Scan([projects, firstRepo]);
    Check(!discovered.Incomplete && discovered.Roots.ToHashSet(LocalPaths.Comparer).SetEquals([firstRepo, secondRepo, nestedRepo]),
        "Git discovery finds directory and file markers, skips Git metadata, and deduplicates overlapping locations");
    Check(GitRepositoryDiscovery.Scan([projects], directoryLimit: 1) is { Incomplete: true, Roots.Count: 0 },
        "Git discovery reports an incomplete scan when it reaches the directory limit");
    var partial = GitRepositoryDiscovery.Scan([projects], directoryLimit: 3);
    Check(partial.Incomplete && partial.Roots.ToHashSet(LocalPaths.Comparer).SetEquals([firstRepo, secondRepo]),
        "A bounded Git scan prioritizes nearby sibling repositories over deeper folders");

    if (args.Length == 1)
    {
        GitRepository repository = await GitRepository.FindAsync(args[0]) ??
            throw new InvalidOperationException("Expected a Git fixture.");
        const string path = "[literal] staged.txt";
        const string untouched = "l unstaged.txt";
        GitStatus before = await repository.StatusAsync();
        Check(LocalPaths.Comparer.Equals(repository.Root, Path.TrimEndingDirectorySeparator(args[0])) &&
              before.Files.Any(file => file.Path == path && file.IsChanged && !file.IsStaged),
            "Git detects the worktree and reports untracked paths literally");
        await repository.StageAsync(path);
        GitStatus staged = await repository.StatusAsync();
        Check(staged.Files.Any(file => file.Path == path && file.IsStaged && !file.IsChanged) &&
              staged.Files.Any(file => file.Path == untouched && !file.IsStaged),
            "Stage affects the selected literal filename only");
        await repository.UnstageAsync(path, staged.HasHead);
        GitStatus unstaged = await repository.StatusAsync();
        Check(unstaged.Files.Any(file => file.Path == path && !file.IsStaged) &&
              File.Exists(Path.Combine(repository.Root, path)),
            "Unstage preserves the working file");
        await repository.StageAllAsync();
        GitStatus allStaged = await repository.StatusAsync();
        Check(allStaged.Files.Any(file => file.Path == path && file.IsStaged) &&
              allStaged.Files.Any(file => file.Path == untouched && file.IsStaged) &&
              allStaged.Files.All(file => !file.IsChanged) &&
              before.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal)
                  .SetEquals(allStaged.Files.Select(file => file.Path)),
            "Stage all stages every working tree change, including untracked files and tracked deletions");
    }

    if (args is ["--commit-review", "--local"])
    {
        string fixture = Path.Combine(root, "commit-review");
        string remote = Path.Combine(root, "review.git");
        async Task GitFixture(params string[] arguments)
        {
            var start = new ProcessStartInfo("git.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
            foreach (var name in new[] { "GIT_DIR", "GIT_INDEX_FILE", "GIT_WORK_TREE", "GIT_COMMON_DIR" })
                start.Environment.Remove(name);
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException("Could not prepare a local Git fixture.");
        }
        await GitFixture("init", "--bare", "--initial-branch=main", remote);
        await GitFixture("init", "--initial-branch=main", fixture);
        await GitFixture("-C", fixture, "config", "user.name", "Fixture");
        await GitFixture("-C", fixture, "config", "user.email", "test@example.invalid");
        await GitFixture("-C", fixture, "config", "commit.gpgSign", "false");
        await GitFixture("-C", fixture, "config", "core.hooksPath", ".git/no-hooks");
        await GitFixture("-C", fixture, "commit", "--allow-empty", "-m", "First");
        await GitFixture("-C", fixture, "remote", "add", "origin", remote);
        await GitFixture("-C", fixture, "push", "-u", "origin", "main");
        var repo = await GitRepository.FindAsync(fixture) ?? throw new IOException("Expected a disposable review fixture.");
        GitStatus initial = await repo.StatusAsync();
        Check(initial is { Ahead: 0, Behind: 0, Files.Count: 0 } && initial.Upstream is not null, "Review starts on a clean tracked fixture");
        const string stagedPath = "staged.txt", addedPath = "[add] me.txt", remainingPath = "keep.txt";
        await File.WriteAllTextAsync(Path.Combine(repo.Root, stagedPath), "staged");
        await repo.StageAsync(stagedPath);
        await File.WriteAllTextAsync(Path.Combine(repo.Root, stagedPath), "later edits");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, addedPath), "selected");
        var stale = await repo.StatusAsync();
        await File.WriteAllTextAsync(Path.Combine(repo.Root, remainingPath), "unselected");
        var request = new GitCommitRequest("Review changes", [addedPath], false);
        bool rejected = false;
        try { await repo.CommitReviewedAsync(stale, request); }
        catch (IOException) { rejected = true; }
        var reviewed = await repo.StatusAsync();
        Check(rejected && reviewed.Head == initial.Head && reviewed.Files.Count(f => f.IsStaged) == 1,
            "Changed review is refused before staging");
        await repo.CommitReviewedAsync(reviewed, request);
        var local = await repo.StatusAsync();
        Check(local.Ahead == 1 && local.Files.All(f => !f.IsStaged) &&
            local.Files.Select(f => f.Path).ToHashSet().SetEquals([stagedPath, remainingPath]) &&
            (await repo.OutgoingCommitsAsync(local)).Contains(request.Message),
            "Local commit preserves later edits, includes selected paths and lists outgoing commits");
        await repo.CommitReviewedAsync(local, new GitCommitRequest("Publish changes", [remainingPath], true));
        var published = await repo.StatusAsync();
        Check(published.Ahead == 0 && published.Head != local.Head && published.Files.Single().Path == stagedPath,
            "Commit and push sends both commits to the disposable remote and leaves unselected changes");
        foreach (string fixtureFolder in new[] { fixture, remote })
            foreach (string file in Directory.EnumerateFiles(fixtureFolder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
    }

    if (args is ["--overview-sync", var projectsFixture])
    {
        var outgoing = await GitRepository.FindAsync(Path.Combine(projectsFixture, "outgoing")) ??
            throw new IOException("Expected the outgoing Git fixture.");
        var incoming = await GitRepository.FindAsync(Path.Combine(projectsFixture, "incoming")) ??
            throw new IOException("Expected the incoming Git fixture.");
        GitStatus local = await outgoing.StatusAsync();
        Check(local is { Ahead: 1, Behind: 0, Files.Count: 0 }, "An unpushed local commit shows as outgoing");
        Check(await outgoing.SyncReviewedAsync(local with { Head = "stale" }, GitSyncDirection.Push) is not null &&
              await outgoing.StatusAsync() is { Ahead: 1, Behind: 0 }, "A stale review cannot push another commit");
        Check(await outgoing.SyncReviewedAsync(local, GitSyncDirection.Push) is null &&
              await outgoing.StatusAsync() is { Ahead: 0, Behind: 0 }, "Reviewed push clears the outgoing count");
        Check((await outgoing.StatusAsync()).SyncSkipReason(GitSyncDirection.Push) is not null,
            "A branch with no outgoing commits is skipped");
        GitStatus cached = await incoming.StatusAsync();
        Check(cached is { Ahead: 0, Behind: 0 }, "Status uses existing tracking refs before an explicit fetch");
        await incoming.FetchAsync(cached.Branch);
        GitStatus fetched = await incoming.StatusAsync();
        Check(fetched is { Ahead: 0, Behind: 1, Files.Count: 0 } && fetched.Head == cached.Head &&
              !File.Exists(Path.Combine(incoming.Root, "update.txt")),
            "Fetch reveals incoming commits without changing working files or the current commit");
        string dirty = Path.Combine(incoming.Root, "dirty.txt");
        await File.WriteAllTextAsync(dirty, "unsaved work in a disposable repository");
        Check(await incoming.SyncReviewedAsync(fetched, GitSyncDirection.Pull) is not null && File.Exists(dirty) &&
              !File.Exists(Path.Combine(incoming.Root, "update.txt")), "A reviewed pull skips a newly dirty working tree");
        File.Delete(dirty);
        Check(await incoming.SyncReviewedAsync(fetched, GitSyncDirection.Pull) is null &&
              await incoming.StatusAsync() is { Ahead: 0, Behind: 0, Files.Count: 0 } &&
              File.Exists(Path.Combine(incoming.Root, "update.txt")),
            "Reviewed pull fast-forwards and clears the incoming count");
        Check(await incoming.SyncReviewedAsync(await incoming.StatusAsync(), GitSyncDirection.Pull) is null,
            "Batch pull can check a clean branch with no known incoming commits");
    }

    if (args is ["--diff", var diffFixture])
    {
        var repository = await GitRepository.FindAsync(diffFixture) ?? throw new IOException("Expected the Git diff fixture.");
        string working = await repository.DiffAsync("site.txt", GitDiffView.Changes, untracked: false);
        Check(working.Contains("-staged value\n") && working.Contains("+working value\n") &&
              !working.Contains("-committed value\n"), "Working diff compares the index with the saved working file");
        string staged = await repository.DiffAsync("site.txt", GitDiffView.Staged, untracked: false);
        Check(staged.Contains("-committed value\n") && staged.Contains("+staged value\n") &&
              !staged.Contains("+working value\n"), "Staged diff shows the next commit independently of working edits");
        string outgoing = await repository.DiffAsync("outgoing.txt", GitDiffView.Outgoing, untracked: false);
        string incoming = await repository.DiffAsync("incoming.txt", GitDiffView.Incoming, untracked: false);
        Check(outgoing.Contains("+outgoing version\n") && incoming.Contains("+incoming version\n"),
            "Incoming and outgoing diffs each compare their own branch to the common ancestor");
        string added = await repository.DiffAsync("[draft] new.txt", GitDiffView.Changes, untracked: true);
        Check(added.Contains("--- /dev/null") && added.Contains("+first\n") && added.Contains("+second\n"),
            "An untracked file with a literal bracketed path appears as an addition");
        string binary = await repository.DiffAsync("binary.bin", GitDiffView.Changes, untracked: true);
        Check(binary.Contains("Binary files") && !binary.Contains('\0'),
            "Binary entries display a Git summary");
        string large = Path.Combine(diffFixture, "large.txt");
        await File.WriteAllTextAsync(large, new string('x', 60_000));
        string preview = await repository.DiffAsync("large.txt", GitDiffView.Changes, untracked: true);
        Check(preview.Length < 49_000 && preview.EndsWith("[Diff preview truncated]", StringComparison.Ordinal),
            "Large patches have a bounded preview with a truncation notice");
    }

    if (args is ["--rebase", var rebaseFixture])
    {
        var repository = await GitRepository.FindAsync(rebaseFixture) ?? throw new IOException("Expected a rebase fixture.");
        GitStatus initial = await repository.StatusAsync();
        Check(initial is { Ahead: 1, Behind: 1, UpstreamTip: not null }, "Rebase preview has a pinned incoming tip and commit counts");
        GitImagePair stagedImage = await repository.ImageDiffAsync("asset.png", GitDiffView.Outgoing, CancellationToken.None);
        Check(stagedImage.Before is [1, 2, 3] && stagedImage.After is [4, 5, 6],
            "Image comparisons preserve bytes in both Git revisions");
        await repository.RebaseIncomingAsync(initial);
        GitStatus firstConflict = await repository.StatusAsync();
        Check(firstConflict.IsRebasing && firstConflict.Files.Any(file => file.Conflict), "A conflicted rebase remains open for resolution");
        await repository.AbortRebaseAsync();
        GitStatus aborted = await repository.StatusAsync();
        Check(!aborted.IsRebasing && aborted.Head == initial.Head, "Aborting a rebase restores the original branch tip");
        await repository.RebaseIncomingAsync(aborted);
        string filePath = Path.Combine(repository.Root, "sample.txt");
        await File.WriteAllTextAsync(filePath, "Resolved");
        await repository.StageResolutionAsync(filePath);
        await repository.ContinueRebaseAsync();
        GitStatus finished = await repository.StatusAsync();
        Check(!finished.IsRebasing && finished is { Ahead: 1, Behind: 0 } && finished.Files.Count == 0,
            "Continuing a resolved rebase completes without a terminal editor");
    }

    if (args is ["--conflict", var mergeFixture])
    {
        var repository = await GitRepository.FindAsync(mergeFixture) ?? throw new IOException("Expected the Git merge fixture.");
        GitStatus diverged = await repository.StatusAsync();
        Check(diverged is { Ahead: 1, Behind: 1, IsMerging: false, Files.Count: 0 }, "The fixture starts on a clean diverged branch");
        await repository.MergeIncomingAsync(diverged);
        GitStatus merging = await repository.StatusAsync();
        string relative = "website/conflict.txt";
        string path = Path.Combine(repository.Root, relative);
        Check(merging.IsMerging && merging.Files.Any(file => file.Path == relative && file.Conflict),
            "Merge incoming stops before committing and lists the conflicted file");
        var conflicted = await TextDocument.OpenAsync(path);
        await ExpectAsync<IOException>(() => repository.StageResolutionAsync(path, conflicted.Text),
            "Git refuses to stage an editor resolution with markers");
        await ExpectAsync<IOException>(() => repository.StageResolutionAsync(path),
            "Staging a working resolution checks supported text for markers");
        await ExpectAsync<IOException>(repository.StageAllAsync, "Stage all refuses unresolved conflicts");
        var resolved = new StringBuilder(conflicted.Text);
        foreach (var hunk in MergeConflicts.Parse(conflicted.Text).Hunks.Reverse())
        {
            resolved.Remove(hunk.Start, hunk.Length).Insert(hunk.Start, hunk.Current);
        }
        conflicted.Edit(resolved.ToString());
        await conflicted.SaveAsync();
        await ExpectAsync<IOException>(() => repository.StageResolutionAsync(path, "out of date"),
            "Staging verifies the saved content matches the editor");
        await repository.StageResolutionAsync(path, conflicted.Text);
        GitStatus ready = await repository.StatusAsync();
        Check(ready.IsMerging && ready.Files.Count == 0,
            "A resolution matching HEAD still leaves Git ready for a merge commit");
        await repository.CommitAsync("Resolve fixture merge");
        GitStatus committed = await repository.StatusAsync();
        Check(!committed.IsMerging && committed.Files.Count == 0 && committed.Behind == 0,
            "The merge commit includes both histories and clears merge state");
    }

    foreach (string newline in new[] { "\n", "\r\n", "\r" })
    {
        string block = string.Join(newline, "<<<<<<<< HEAD", "current", "|||||||| base", "old",
            "========", "incoming", ">>>>>>>> other", "");
        string text = $"before{newline}{block}{block}after";
        MergeConflicts conflicts = MergeConflicts.Parse(text);
        Check(conflicts.HasMarkers && !conflicts.Incomplete && conflicts.Hunks.Count == 2 &&
            conflicts.Hunks[0] is { } firstBlock && firstBlock.Start == ("before" + newline).Length &&
            firstBlock.Length == block.Length && firstBlock.Current == "current" + newline &&
            firstBlock.Incoming == "incoming" + newline && conflicts.Hunks[1].Start == firstBlock.Start + block.Length,
            $"Conflict parser finds both diff3 blocks and preserves their offsets for {Convert.ToHexString(Encoding.UTF8.GetBytes(newline))}");
    }
    Check(MergeConflicts.Parse("<<<<<<< HEAD\nunfinished\n=======\n").Incomplete &&
          MergeConflicts.Parse("orphaned\n>>>>>>> other").Incomplete &&
          !MergeConflicts.Parse("Markdown title\n=======\n").HasMarkers,
        "Incomplete Git markers require review while Markdown headings remain ordinary text");

    foreach (bool bom in new[] { false, true })
    {
        foreach (string newline in new[] { "\n", "\r\n" })
        {
            var encoding = new UTF8Encoding(bom);
            await File.WriteAllTextAsync(note, $"café{newline}original{newline}", encoding);
            byte[] original = await File.ReadAllBytesAsync(note);
            var document = await TextDocument.OpenAsync(note);
            Check(document.Text == "café\noriginal\n" && !document.IsDirty, $"Open UTF-8 ({Describe(bom, newline)})");
            await document.SaveAsync();
            Check(Enumerable.SequenceEqual(original, await File.ReadAllBytesAsync(note)), "An untouched buffer preserves all bytes");

            document.Edit("café\r\nedited\r\n");
            Check(document.IsDirty, "Editing marks the buffer dirty");
            await document.SaveAsync();
            Check(!document.IsDirty && original.AsSpan(0, bom ? 3 : 0).SequenceEqual(encoding.GetPreamble()) &&
                  encoding.GetPreamble().Concat(encoding.GetBytes($"café{newline}edited{newline}"))
                      .SequenceEqual(await File.ReadAllBytesAsync(note)),
                $"Save retains UTF-8 bytes, BOM and line endings ({Describe(bom, newline)})");
            document.Edit("a second save\n");
            await document.SaveAsync();
            Check(!document.IsDirty, "The next save uses the updated file identity");
        }
    }

    string other = Path.Combine(root, "other.txt");
    await File.WriteAllTextAsync(other, "second buffer");
    var workspace = new DocumentWorkspace();
    var first = await workspace.OpenAsync(note);
    first.Edit("unsaved first");
    var second = await workspace.OpenAsync(other);
    second.Edit("unsaved second");
    Check(workspace.Buffers.Count == 2 && workspace.Active == second, "Opening two files creates two active-switchable buffers");
    Check(await workspace.OpenAsync(note) == first && workspace.Active == first && first.IsDirty &&
          second.IsDirty && second.Text == "unsaved second", "Reopening focuses the existing buffer and retains both edits");
    workspace.Close(first);
    Check(workspace.Active == second && workspace.Buffers.Count == 1, "Closing a buffer selects its neighbor");
    await File.WriteAllTextAsync(other, "new on disk");
    Check(await workspace.OpenAsync(other, reloadClean: true) == second && second.Text == "unsaved second",
        "Reloading a conflicted file preserves an existing unsaved editor buffer");
    var clean = await workspace.OpenAsync(note);
    await File.WriteAllTextAsync(note, "updated on disk");
    Check(await workspace.OpenAsync(note, reloadClean: true) == clean && clean.Text == "updated on disk" && !clean.IsDirty,
        "Reloading a clean conflicted file refreshes the existing editor buffer");

    var conflict = await TextDocument.OpenAsync(note);
    conflict.Edit("pending");
    await File.WriteAllTextAsync(note, "external change");
    await ExpectAsync<DocumentConflictException>(conflict.SaveAsync, "External edits prevent overwrite");
    Check(await File.ReadAllTextAsync(note) == "external change" && conflict.Text == "pending" && conflict.IsDirty,
        "Conflict preserves disk content and the unsaved buffer");

    var replaced = await TextDocument.OpenAsync(note);
    replaced.Edit("pending");
    File.Copy(note, other, overwrite: true);
    File.Move(other, note, overwrite: true);
    await ExpectAsync<DocumentConflictException>(replaced.SaveAsync, "External replacement is detected even when bytes match");
    File.Delete(note);
    await ExpectAsync<DocumentConflictException>(replaced.SaveAsync, "Saving a removed file preserves the buffer and reports a conflict");

    string zipWork = FileEdits.CreateFolder(root, "outputs");
    string folder = FileEdits.CreateFolder(zipWork, "docs");
    string sample = FileEdits.CreateFile(folder, "note.txt");
    File.WriteAllText(sample, "test");
    FileEdits.CreateFolder(folder, "empty");
    string extraSource = FileEdits.CreateFile(zipWork, "extra.txt");
    string archive = FileOutputs.Compress([folder, sample, extraSource]);
    Check(FileOutputs.Compress([folder, extraSource]) != archive, "ZIP creation preserves previous archives");
    File.WriteAllText(archive + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
    string expanded = FileOutputs.Extract(archive);
    string unpacked = Path.Combine(expanded, "docs", "note.txt");
    Check(File.ReadAllText(unpacked) == "test" && Directory.Exists(Path.Combine(expanded, "docs", "empty"))
        && File.Exists(Path.Combine(expanded, "extra.txt")) && !File.Exists(Path.Combine(expanded, "note.txt")),
        "ZIP round trip preserves nested items, empty folders and independent files");
    Check(File.ReadAllText(unpacked + ":Zone.Identifier").Contains("ZoneId=3"), "Extraction keeps download provenance");
    Check(FileOutputs.Extract(archive) != expanded, "Repeated extraction leaves previous files alone");
    string malformed = Path.Combine(zipWork, "unsafe.zip");
    using (var zip = System.IO.Compression.ZipFile.Open(malformed, System.IO.Compression.ZipArchiveMode.Create))
    {
        zip.CreateEntry("valid.txt");
        zip.CreateEntry("../../escape.txt");
    }
    Expect<IOException>(() => FileOutputs.Extract(malformed), "Extraction refuses parent paths");
    Check(!File.Exists(Path.Combine(zipWork, "escape.txt")) && !Directory.Exists(Path.Combine(zipWork, "unsafe"))
        && !Directory.EnumerateDirectories(zipWork, ".f2-output-*").Any(), "Failed extraction leaves no output");
    if (OperatingSystem.IsWindows())
    {
        string shortcut = FileOutputs.Shortcut(sample);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        Check(LocalPaths.Comparer.Equals((string)shell.CreateShortcut(shortcut).TargetPath, sample),
            "Windows shortcut points to the selected file");
    }
    Check(!File.Exists(note) && replaced.IsDirty, "A removed file is left removed");
    Check(!Directory.EnumerateFiles(leaf, ".f2-*.tmp").Any(), "Save leaves no temporary files");

    foreach (var (bytes, label) in new (byte[], string)[]
    {
        (new byte[] { 0xff, 0x00 }, "binary bytes"),
        (new byte[] { 0x61, 0, 0x62 }, "NUL control characters"),
        (Encoding.UTF8.GetBytes("first\r\nsecond\n"), "mixed line endings"),
        (new byte[TextDocument.MaximumBytes + 1], "oversized files"),
    })
    {
        await File.WriteAllBytesAsync(note, bytes);
        await ExpectAsync<InvalidDataException>(() => TextDocument.OpenAsync(note), $"Opening rejects {label}");
        Check(Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(note)), $"Files with {label} retain their content");
    }
    // Workspaces: JSON round-trip, upsert/delete, missing-folder resolve.
    var savedWorkspaces = new[]
    {
        new Workspace("SoundThing",
            [new WorkspaceColumn(root, FolderSort.NameAscending),
             new WorkspaceColumn(leaf, FolderSort.Oldest)], ActiveIndex: 1),
        new Workspace("F-2", [new WorkspaceColumn(sibling, FolderSort.Newest)], ActiveIndex: 0),
    };
    var roundTripped = Workspaces.Deserialize(Workspaces.Serialize(savedWorkspaces));
    Check(roundTripped.Count == 2 && roundTripped[0].Name == "SoundThing" &&
          roundTripped[0].ActiveIndex == 1 &&
          roundTripped[0].Columns.SequenceEqual(savedWorkspaces[0].Columns),
        "Workspaces round-trip through JSON with columns, sorts, and active index");
    Check(Workspaces.Deserialize("not json").Count == 0 &&
          Workspaces.Deserialize(null).Count == 0 &&
          Workspaces.Deserialize("{\"nope\":1}").Count == 0 &&
          Workspaces.Deserialize("[{\"Name\":\"x\"}]").Count == 0,
        "Corrupt workspace JSON yields no workspaces instead of throwing");
    var updated = Workspaces.Upsert(roundTripped,
        new Workspace("soundthing", [new WorkspaceColumn(branch, FolderSort.Largest)], ActiveIndex: 0));
    Check(updated.Count == 2 && updated[^1].Columns[0].Path == branch,
        "Saving a workspace under an existing name updates it");
    Check(Workspaces.Remove(updated, "F-2").Count == 1 &&
          Workspaces.Remove(updated, "missing").Count == 2,
        "Deleting a workspace removes only that name");
    var (survivors, survivorActive) = Workspaces.Resolve(savedWorkspaces[0],
        path => !LocalPaths.Comparer.Equals(path, leaf));
    Check(survivors.Count == 1 && survivors[0].Path == root && survivorActive == 0,
        "Resolving a workspace skips missing folders and clamps the active index");
    var (noneLeft, _) = Workspaces.Resolve(savedWorkspaces[0], _ => false);
    Check(noneLeft.Count == 0, "A workspace whose folders are all gone resolves empty");
    Check(Workspaces.Matches(savedWorkspaces[0], savedWorkspaces[0].Columns, 1) &&
          !Workspaces.Matches(savedWorkspaces[0], savedWorkspaces[0].Columns, 0),
        "Workspace match needs the same columns, sorts, and active index");
    // Viewer tabs: paths + active index round-trip in order.
    var viewerTabPaths = new[] { note, other };
    ViewerTabState tabState = ViewerTabs.DeserializeTabs(
        ViewerTabs.SerializeTabs(viewerTabPaths, activeIndex: 1));
    Check(tabState.Paths.SequenceEqual(viewerTabPaths) && tabState.ActiveIndex == 1,
        "Viewer tabs and active index round-trip through JSON in order");
    // The pre-0.41 pinned-tabs format (bare array) still reads as tabs.
    ViewerTabState migrated = ViewerTabs.DeserializeTabs(
        System.Text.Json.JsonSerializer.Serialize(viewerTabPaths));
    Check(migrated.Paths.SequenceEqual(viewerTabPaths) && migrated.ActiveIndex == 0,
        "Old pinned-tab JSON migrates to normal tabs, first active");
    Check(ViewerTabs.DeserializeTabs("not json").Paths.Count == 0 &&
          ViewerTabs.DeserializeTabs(null).Paths.Count == 0 &&
          ViewerTabs.DeserializeTabs("{\"nope\":1}").Paths.Count == 0 &&
          ViewerTabs.DeserializeTabs("[1, \"\", null]").Paths.Count == 0 &&
          ViewerTabs.DeserializeTabs("not json").ActiveIndex == -1,
        "Corrupt viewer tab JSON yields no tabs instead of throwing");
    // Tabs are slots: the same file may sit in two tabs, and both the
    // current format and the old bare array keep the duplicates.
    string[] duplicateTabs = [note, note.ToUpperInvariant(), other];
    ViewerTabState duplicates = ViewerTabs.DeserializeTabs(
        ViewerTabs.SerializeTabs(duplicateTabs, activeIndex: 2));
    ViewerTabState migratedDuplicates = ViewerTabs.DeserializeTabs(
        System.Text.Json.JsonSerializer.Serialize(duplicateTabs));
    Check(duplicates.Paths.SequenceEqual(duplicateTabs) && duplicates.ActiveIndex == 2 &&
          migratedDuplicates.Paths.SequenceEqual(duplicateTabs) &&
          migratedDuplicates.ActiveIndex == 0,
        "Duplicate viewer tabs are preserved on read, in both formats");
    Check(ViewerTabs.DeserializeTabs(
              ViewerTabs.SerializeTabs(viewerTabPaths, activeIndex: 9)).ActiveIndex == 1 &&
          ViewerTabs.DeserializeTabs(
              ViewerTabs.SerializeTabs([], activeIndex: 0)).ActiveIndex == -1,
        "Viewer tab active index is clamped to the tabs that exist");
    // Clicking a file jumps to the tab already holding it (first match,
    // case-insensitive); empty tabs never match.
    string?[] openTabs = [note, null, other];
    Check(ViewerTabs.FindTabIndex(openTabs, other.ToUpperInvariant()) == 2 &&
          ViewerTabs.FindTabIndex(openTabs, note) == 0 &&
          ViewerTabs.FindTabIndex(openTabs, Path.Combine(root, "new.txt")) == -1 &&
          ViewerTabs.FindTabIndex([], note) == -1,
        "Finding an already-open viewer tab skips empty tabs");
    // Per-tab back/forward: in-tab changes push, back/forward walk,
    // a new push after going back drops the forward entries.
    var tabHistory = new ViewerTabHistory(note);
    tabHistory.Push(other);
    tabHistory.Push(other);
    string third = Path.Combine(root, "third.txt");
    tabHistory.Push(third);
    Check(tabHistory.Current == third && tabHistory.CanBack && !tabHistory.CanForward &&
          tabHistory.Move(-1) == other && tabHistory.Move(-1) == note &&
          tabHistory.Move(-1) is null && tabHistory.CanForward &&
          tabHistory.Move(1) == other,
        "Viewer tab history walks back and forward over in-tab changes");
    string fourth = Path.Combine(root, "fourth.txt");
    tabHistory.Push(fourth);
    Check(tabHistory.Current == fourth && !tabHistory.CanForward &&
          tabHistory.Move(1) is null && tabHistory.Move(-1) == other,
        "A new file after going back drops the forward history");
    tabHistory.Rebase(root, sibling);
    Check(tabHistory.Current == Path.Combine(sibling, Path.GetFileName(other)),
        "Viewer tab history follows a moved folder");
    var cappedHistory = new ViewerTabHistory();
    for (int i = 0; i < ViewerTabHistory.MaximumEntries + 10; i++)
    {
        cappedHistory.Push(Path.Combine(root, $"history{i}.txt"));
    }
    int backSteps = 0;
    while (cappedHistory.Move(-1) is not null)
    {
        backSteps++;
    }
    Check(backSteps == ViewerTabHistory.MaximumEntries - 1,
        "Viewer tab history is capped");
    // Text positions: round-trip, corrupt entries skipped, cap enforced.
    var positions = new[]
    {
        new ViewerTextPosition(note, 42, 120.5),
        new ViewerTextPosition(other, 0, 0),
    };
    Check(ViewerTabs.DeserializePositions(ViewerTabs.SerializePositions(positions))
              .SequenceEqual(positions),
        "Viewer text positions round-trip through JSON");
    Check(ViewerTabs.DeserializePositions("not json").Count == 0 &&
          ViewerTabs.DeserializePositions(null).Count == 0 &&
          ViewerTabs.DeserializePositions("[{\"Path\":\"x\"}, {\"Caret\":3}]").Count == 1,
        "Corrupt viewer position entries are skipped instead of throwing");
    var manyPositions = Enumerable.Range(0, ViewerTabs.MaximumPositions + 50)
        .Select(i => new ViewerTextPosition(Path.Combine(root, $"note{i}.md"), i, i))
        .ToArray();
    Check(ViewerTabs.DeserializePositions(ViewerTabs.SerializePositions(manyPositions)).Count ==
              ViewerTabs.MaximumPositions,
        "Viewer text positions are capped when read back");
    var upserted = ViewerTabs.UpsertPosition(positions,
        new ViewerTextPosition(other, 7, 9));
    Check(upserted.Count == 2 && upserted[0].Path == other && upserted[0].Caret == 7 &&
          upserted[1].Path == note,
        "Updating a viewer text position moves it to most-recent");
    var cappedUpsert = ViewerTabs.UpsertPosition(manyPositions,
        new ViewerTextPosition(note, 1, 1));
    Check(cappedUpsert.Count == ViewerTabs.MaximumPositions && cappedUpsert[0].Path == note,
        "Viewer text position upsert enforces the cap");
    var replacedNav = new NavigationState();
    replacedNav.OpenColumn(root);
    replacedNav.Replace([(sibling, FolderSort.Type), (leaf, FolderSort.Oldest)], activeIndex: 5);
    Check(replacedNav.Columns.Count == 2 && replacedNav.Active?.Path == leaf &&
          replacedNav.Columns[0].Sort == FolderSort.Type,
        "Replacing columns applies the layout and clamps the active index");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static string Describe(bool bom, string newline) =>
    $"{(bom ? "BOM" : "no BOM")}, {(newline == "\r\n" ? "CRLF" : "LF")}";

static async Task<List<BrowserEntry>> ListAsync(string path)
{
    List<BrowserEntry> all = [];
    await foreach (var batch in FolderReader.ReadAsync(path))
    {
        all.AddRange(batch);
    }
    return all;
}

static void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException(name);
    }
    Console.WriteLine($"PASS  {name}");
}

static void Expect<T>(Action action, string name) where T : Exception
{
    try { action(); }
    catch (T) { Check(true, name); return; }
    Check(false, name);
}

static async Task ExpectAsync<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { Check(true, name); return; }
    Check(false, name);
}
