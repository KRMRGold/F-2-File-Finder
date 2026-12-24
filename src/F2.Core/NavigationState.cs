namespace F2.Core;

public enum HistoryMove { Navigate, Back, Forward }

public sealed class ColumnNavigation
{
    private readonly List<string> history;
    private readonly HashSet<string> expanded = new(LocalPaths.Comparer);
    private int index;

    internal ColumnNavigation(string path) => history = [path];

    public string Path => history[index];
    public FolderSort Sort { get; set; } = FolderSort.Newest;
    public string? Parent => System.IO.Path.GetDirectoryName(Path);
    public string? Back => index > 0 ? history[index - 1] : null;
    public string? Forward => index + 1 < history.Count ? history[index + 1] : null;

    public void Visit(string folder, HistoryMove move = HistoryMove.Navigate)
    {
        if (move == HistoryMove.Back && LocalPaths.Comparer.Equals(folder, Back))
        {
            index--;
        }
        else if (move == HistoryMove.Forward && LocalPaths.Comparer.Equals(folder, Forward))
        {
            index++;
        }
        else if (move == HistoryMove.Navigate && !LocalPaths.Comparer.Equals(folder, Path))
        {
            history.RemoveRange(index + 1, history.Count - index - 1);
            history.Add(folder);
            index++;
        }
    }

    internal void ApplyRemoval(string source, string parent)
    {
        if (LocalPaths.Chain(source, Path).Count > 0)
        {
            history[index] = parent;
        }
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (LocalPaths.Chain(source, history[i]).Count > 0)
            {
                history.RemoveAt(i);
                if (i < index)
                {
                    index--;
                }
            }
        }
        for (int i = history.Count - 1; i > 0; i--)
        {
            if (LocalPaths.Comparer.Equals(history[i], history[i - 1]))
            {
                history.RemoveAt(i);
                if (i <= index)
                {
                    index--;
                }
            }
        }
        expanded.RemoveWhere(path => LocalPaths.Chain(source, path).Count > 0);
    }

    public bool IsExpanded(string path) => expanded.Contains(path);

    public void SetExpanded(string path, bool open)
    {
        if (open)
        {
            expanded.Add(path);
        }
        else
        {
            expanded.Remove(path);
        }
    }

    internal void ApplyMove(string source, string destination)
    {
        for (int i = 0; i < history.Count; i++)
        {
            history[i] = LocalPaths.RebaseMovedPath(history[i], source, destination);
        }

        var movedExpansions = expanded.Select(path => LocalPaths.RebaseMovedPath(path, source, destination)).ToArray();
        expanded.Clear();
        expanded.UnionWith(movedExpansions);
    }
}

public sealed class NavigationState
{
    private readonly List<ColumnNavigation> columns = [];
    private readonly HashSet<string> selected = new(LocalPaths.Comparer);

    public IReadOnlyList<ColumnNavigation> Columns => columns;
    public ColumnNavigation? Active { get; private set; }
    public string? FocusedItem { get; private set; }
    public IReadOnlySet<string> Selected => selected;

    public ColumnNavigation OpenColumn(string path, ColumnNavigation? after = null, bool activate = true,
        bool reuseAdjacent = true)
    {
        int index = after is null ? columns.Count : columns.IndexOf(after) + 1;
        if (reuseAdjacent && index < columns.Count && LocalPaths.Comparer.Equals(path, columns[index].Path))
        {
            if (activate)
            {
                Active = columns[index];
            }
            return columns[index];
        }

        var column = new ColumnNavigation(path);
        columns.Insert(index, column);
        if (activate || Active is null)
        {
            Active = column;
        }

        return column;
    }

    /// <summary>Replaces the whole column set (workspace switch). Selection and focus reset.</summary>
    public void Replace(IReadOnlyList<(string Path, FolderSort Sort)> layout, int activeIndex)
    {
        columns.Clear();
        selected.Clear();
        FocusedItem = null;
        foreach (var (path, sort) in layout)
        {
            columns.Add(new ColumnNavigation(path) { Sort = sort });
        }
        Active = columns.Count == 0 ? null : columns[Math.Clamp(activeIndex, 0, columns.Count - 1)];
    }

    public void Activate(ColumnNavigation column)
    {
        if (columns.Contains(column))
        {
            Active = column;
        }
    }

    public bool Reorder(ColumnNavigation column, int index)
    {
        int previous = columns.IndexOf(column);
        if (previous < 0 || index < 0 || index >= columns.Count || previous == index)
        {
            return false;
        }

        columns.RemoveAt(previous);
        columns.Insert(index, column);
        return true;
    }

    public bool Close(ColumnNavigation column)
    {
        int index = columns.IndexOf(column);
        if (index < 0 || columns.Count == 1)
        {
            return false;
        }

        columns.RemoveAt(index);
        if (Active == column)
        {
            Active = columns[Math.Max(0, index - 1)];
        }
        return true;
    }

    public void ApplyMove(string source, string destination)
    {
        foreach (ColumnNavigation column in columns)
        {
            column.ApplyMove(source, destination);
        }
    }

    public void ApplyRemoval(string source)
    {
        string parent = System.IO.Path.GetDirectoryName(source)!;
        foreach (ColumnNavigation column in columns)
        {
            column.ApplyRemoval(source, parent);
        }
        selected.RemoveWhere(path => LocalPaths.Chain(source, path).Count > 0);
        if (FocusedItem is { } focused && LocalPaths.Chain(source, focused).Count > 0)
        {
            FocusedItem = null;
        }
    }

    public void Focus(string path) => FocusedItem = path;

    public void UpdateSelection(IEnumerable<string> added, IEnumerable<string> removed)
    {
        selected.ExceptWith(removed);
        selected.UnionWith(added);
    }

    public void ForgetEntry(string path)
    {
        selected.Remove(path);
        if (LocalPaths.Comparer.Equals(FocusedItem, path))
        {
            FocusedItem = null;
        }
    }
}
