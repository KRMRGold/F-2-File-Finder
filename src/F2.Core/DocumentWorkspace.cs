namespace F2.Core;

public sealed class DocumentWorkspace
{
    private readonly List<TextDocument> buffers = [];

    public IReadOnlyList<TextDocument> Buffers => buffers;
    public TextDocument? Active { get; private set; }

    public async Task<TextDocument> OpenAsync(string path, bool reloadClean = false)
    {
        var existing = buffers.Find(buffer => LocalPaths.Comparer.Equals(buffer.Path, path));
        if (existing is not null)
        {
            if (reloadClean && !existing.IsDirty)
            {
                TextDocument latest = await Task.Run(() => TextDocument.OpenAsync(path));
                if (!existing.IsDirty)
                {
                    existing.ReloadFrom(latest);
                }
            }
            return Activate(existing);
        }

        var document = await Task.Run(() => TextDocument.OpenAsync(path));
        buffers.Add(document);
        return Activate(document);
    }

    public TextDocument Activate(TextDocument document) => Active = document;

    public void ApplyMove(string source, string destination)
    {
        foreach (TextDocument buffer in buffers)
        {
            buffer.MoveTo(LocalPaths.RebaseMovedPath(buffer.Path, source, destination));
        }
    }

    public void Close(TextDocument document)
    {
        int index = buffers.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        buffers.RemoveAt(index);
        if (Active == document)
        {
            Active = buffers.Count == 0 ? null : buffers[Math.Min(index, buffers.Count - 1)];
        }
    }
}
