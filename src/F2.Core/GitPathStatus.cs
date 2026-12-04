namespace F2.Core;

[Flags]
public enum GitPathState
{
    None = 0,
    Modified = 1,
    Untracked = 2,
    Staged = 4,
    Conflict = 8,
    Incoming = 16,
    Outgoing = 32,
}

public sealed class GitPathStatus
{
    private readonly Dictionary<string, GitPathState> files = new(LocalPaths.Comparer);
    private readonly Dictionary<string, GitPathState> folders = new(LocalPaths.Comparer);

    public GitPathState Get(string path, bool isFolder)
    {
        GitPathState state = files.GetValueOrDefault(path);
        return isFolder ? state | folders.GetValueOrDefault(path) : state;
    }

    public void Add(string root, GitStatus status)
    {
        foreach (GitChange file in status.Files)
        {
            GitPathState state = file.Conflict ? GitPathState.Conflict
                : file.Worktree == '?' ? GitPathState.Untracked : GitPathState.None;
            if (file.IsChanged && state == GitPathState.None)
            {
                state |= GitPathState.Modified;
            }
            if (file.IsStaged)
            {
                state |= GitPathState.Staged;
            }
            AddPath(root, file.Path, state);
        }

        foreach (string path in status.Incoming)
        {
            AddPath(root, path, GitPathState.Incoming);
        }
        foreach (string path in status.Outgoing)
        {
            AddPath(root, path, GitPathState.Outgoing);
        }
    }

    private void AddPath(string root, string relativePath, GitPathState state)
    {
        if (state == GitPathState.None)
        {
            return;
        }

        string path = Path.Join(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        files[path] = files.GetValueOrDefault(path) | state;
        for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            GitPathState previous = folders.GetValueOrDefault(parent);
            if ((previous & state) == state)
            {
                break;
            }
            folders[parent] = previous | state;
        }
    }
}
