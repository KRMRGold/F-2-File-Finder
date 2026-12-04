
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace F2.Core;

public enum FileTransferKind { Copy, Move }

public sealed record TransferredItem(string Source, string Destination);

public sealed record FileTransferResult(IReadOnlyList<TransferredItem> Completed, string? Error)
{
    public IReadOnlyList<string> CompletedSources => Completed.Select(item => item.Source).ToArray();
}

public sealed class FileNameConflictException(string name)
    : IOException($"The destination already has an item named “{name}”.")
{
    public string ItemName { get; } = name;
}

public static class FileTransfers
{
    public static FileTransferResult IntoFolder(IEnumerable<string> selections, string folder, FileTransferKind kind,
        bool keepBoth = false)
    {
        bool move = kind == FileTransferKind.Move;
        string destination = LocalPaths.Normalize(folder);
        LocalPaths.RequireOrdinaryPath(destination);
        if (!Directory.Exists(destination))
        {
            throw new IOException("The destination is not an available folder.");
        }

        var selected = selections.Select(LocalPaths.Normalize).ToHashSet(LocalPaths.Comparer);
        var targets = new HashSet<string>(LocalPaths.Comparer);
        var transfers = new List<(string Source, string Target)>();
        foreach (string source in selected)
        {
            string? parent = Path.GetDirectoryName(source);
            if (parent is null)
            {
                throw new IOException("Select files or folders inside the drive.");
            }
            if (LocalPaths.Chain(Path.GetPathRoot(source)!, parent).Any(selected.Contains))
            {
                continue;
            }
            if (LocalPaths.Chain(source, destination).Count > 0)
            {
                throw new IOException("Choose a destination outside the selected folder.");
            }
            if (move && LocalPaths.Comparer.Equals(parent, destination))
            {
                continue;
            }
            if (move && !LocalPaths.Comparer.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination)))
            {
                throw new IOException("Choose a destination on the same drive.");
            }

            LocalPaths.RequireOrdinaryPath(source);
            string target = Path.Combine(destination, Path.GetFileName(source));
            if (targets.Contains(target) || Path.Exists(target))
            {
                if (keepBoth || (!move && LocalPaths.Comparer.Equals(parent, destination)))
                {
                    target = AvailableCopyName(source, destination, targets);
                }
                else
                {
                    throw new FileNameConflictException(Path.GetFileName(source));
                }
            }
            targets.Add(target);
            transfers.Add((source, target));
        }

        var completed = new List<TransferredItem>();
        foreach (var (source, target) in transfers)
        {
            try
            {
                if (move)
                {
                    MoveWithoutReplacing(source, target);
                }
                else
                {
                    CopyItem(source, target, destination);
                }
                completed.Add(new TransferredItem(source, target));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                string verb = move ? "move" : "copy";
                return new FileTransferResult(completed, $"Could not {verb} “{Path.GetFileName(source)}”. {error.Message}");
            }
        }
        return new FileTransferResult(completed, null);
    }

    private static string AvailableCopyName(string source, string destination, HashSet<string> targets)
    {
        string name = Path.GetFileName(source);
        string extension = Directory.Exists(source) ? "" : Path.GetExtension(name);
        string stem = name[..(name.Length - extension.Length)];
        for (int copy = 1; ; copy++)
        {
            string suffix = copy == 1 ? " - Copy" : $" - Copy ({copy})";
            string candidate = Path.Combine(destination, stem + suffix + extension);
            if (!targets.Contains(candidate) && !Path.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void CopyItem(string source, string target, string destination)
    {
        // Publish only after copying the full item. The final rename refuses to replace a concurrent arrival.
        string staging = Path.Combine(destination, $".f2-copy-{Guid.NewGuid():N}");
        if (!CreateDirectory(staging, IntPtr.Zero))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        }

        var copiedFiles = new List<string>();
        bool published = false;
        try
        {
            string stagedItem = Path.Combine(staging, "item");
            var pending = new Stack<(string Source, string Target)>();
            pending.Push((source, stagedItem));
            while (pending.TryPop(out var item))
            {
                FileAttributes attributes = File.GetAttributes(item.Source);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException($"“{Path.GetFileName(item.Source)}” is a link. Copy its original separately.");
                }
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    Directory.CreateDirectory(item.Target);
                    foreach (string child in Directory.EnumerateFileSystemEntries(item.Source))
                    {
                        pending.Push((child, Path.Combine(item.Target, Path.GetFileName(child))));
                    }
                }
                else
                {
                    copiedFiles.Add(item.Target);
                    File.Copy(item.Source, item.Target, overwrite: false);
                }
            }

            MoveWithoutReplacing(stagedItem, target);
            published = true;
        }
        finally
        {
            try
            {
                if (!published)
                {
                    foreach (string file in copiedFiles.Where(File.Exists))
                    {
                        FileAttributes attributes = File.GetAttributes(file);
                        if (attributes.HasFlag(FileAttributes.ReadOnly) && !attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                        }
                    }
                }
                Directory.Delete(staging, recursive: !published);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The published item, if any, is complete. An interrupted copy may leave a staging folder.
            }
        }
    }

    internal static void MoveWithoutReplacing(string source, string target)
    {
        if (!MoveFileEx(source, target, 0))
        {
            int code = Marshal.GetLastPInvokeError();
            throw new IOException(code == 17 ? "Choose a destination on the same drive."
                : new Win32Exception(code).Message);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existingPath, string newPath, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
}
