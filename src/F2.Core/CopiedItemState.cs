namespace F2.Core;

public sealed class CopiedItemState
{
    private readonly Dictionary<string, EntryState> entries;

    public CopiedItemState(string path) => entries = ReadTree(path);

    public void RequireUnchanged(string path)
    {
        Dictionary<string, EntryState> current = ReadTree(path);
        if (entries.Count != current.Count || entries.Any(entry =>
            !current.TryGetValue(entry.Key, out EntryState state) || state != entry.Value))
        {
            throw new IOException($"“{Path.GetFileName(path)}” has changed since it was created.");
        }
    }

    private static Dictionary<string, EntryState> ReadTree(string root)
    {
        var states = new Dictionary<string, EntryState>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? path))
        {
            LocalFileIdentity identity = LocalFileIdentity.Read(path);
            FileAttributes attributes = File.GetAttributes(path);
            bool folder = attributes.HasFlag(FileAttributes.Directory);
            DateTime written = File.GetLastWriteTimeUtc(path);
            long size = folder ? 0 : new FileInfo(path).Length;
            states.Add(Path.GetRelativePath(root, path), new EntryState(identity, attributes, written, size));
            if (folder)
            {
                foreach (string child in Directory.EnumerateFileSystemEntries(path))
                {
                    pending.Push(child);
                }
            }
        }
        return states;
    }

    private readonly record struct EntryState(LocalFileIdentity Identity, FileAttributes Attributes, DateTime Written, long Size);
}
