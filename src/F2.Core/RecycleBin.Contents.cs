using System.Runtime.InteropServices;

namespace F2.Core;

public sealed record RecycleBinEntry(RecycledItem Item, string Name, string OriginalFolder, DateTime? DeletedAt)
{
    public string DeletedLabel => DeletedAt is { } date ? $"Deleted {date:g}" : "Deletion date unavailable";
}

public static partial class RecycleBin
{
    public static Task<RecycleBinEntry[]> ListAsync() => RunShell(ReadEntries);

    public static Task DeletePermanentlyAsync(RecycleBinEntry entry, nint owner) => RunShell(() =>
    {
        if (!ReadEntries().Contains(entry) || entry.Item.RecyclePath is not { } path)
        {
            throw new IOException("This item is no longer in the Recycle Bin. Refresh and try again.");
        }

        IFileOperation operation = OpenOperation(owner, NoConnectedElements | NoConfirmation);
        try
        {
            WithShellItem(path, item =>
            {
                operation.DeleteItem(item, null);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                if (aborted || ReadEntries().Any(current => current.Item.RecyclePath == path))
                {
                    throw new IOException("Windows did not permanently delete this item.");
                }
            });
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
        return true;
    });

    public static Task EmptyAsync(nint owner) => RunShell(() =>
    {
        const uint noConfirmation = 1;
        const uint noSound = 4;
        Marshal.ThrowExceptionForHR(SHEmptyRecycleBinW(owner, null, noConfirmation | noSound));
        return true;
    });

    private static RecycleBinEntry[] ReadEntries()
    {
        const int recycleBinFolder = 10;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        try
        {
            dynamic folder = shell.NameSpace(recycleBinFolder) ??
                throw new IOException("Windows could not open the Recycle Bin.");
            try
            {
                dynamic items = folder.Items();
                try
                {
                    var result = new List<RecycleBinEntry>();
                    int count = items.Count;
                    for (int index = 0; index < count; index++)
                    {
                        dynamic? item = items.Item(index);
                        if (item is null) continue;
                        try
                        {
                            if (ReadEntry(item) is RecycleBinEntry entry) result.Add(entry);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(item);
                        }
                    }
                    return result.OrderByDescending(item => item.DeletedAt)
                        .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                }
                finally
                {
                    Marshal.ReleaseComObject(items);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(folder);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    private static RecycleBinEntry? ReadEntry(dynamic item)
    {
        string? folder = item.ExtendedProperty("System.Recycle.DeletedFrom") as string;
        string? path = item.Path as string;
        string? name = item.Name as string;
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(path) ||
            string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(folder) || Path.GetFileName(name) != name)
        {
            return null;
        }

        object? timestamp = item.ExtendedProperty("System.Recycle.DateDeleted");
        string? fileName = item.ExtendedProperty("System.FileName") as string;
        if (!string.IsNullOrWhiteSpace(fileName) && Path.GetFileName(fileName) == fileName &&
            fileName.StartsWith(name, StringComparison.OrdinalIgnoreCase))
        {
            name = fileName;
        }
        else if (!(bool)item.IsFolder)
        {
            string extension = Path.GetExtension(path);
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
        }
        DateTime? deleted = timestamp is DateTime date
            ? DateTime.SpecifyKind(date, DateTimeKind.Utc).ToLocalTime()
            : null;
        return new RecycleBinEntry(new RecycledItem(Path.Combine(folder, name), path), name, folder, deleted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHEmptyRecycleBinW(nint owner, string? root, uint flags);
}
