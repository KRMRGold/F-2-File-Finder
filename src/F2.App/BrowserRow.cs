using System.ComponentModel;
using F2.Core;
using Microsoft.UI.Xaml;

namespace F2.App;

internal sealed class BrowserRow(BrowserEntry entry, int depth, string? relativePath = null) : INotifyPropertyChanged
{
    public BrowserEntry Entry { get; } = entry;
    public int Depth { get; } = depth;
    public string? RelativePath { get; } = relativePath;
    public Thickness Indent => new(Math.Min(Depth, 32) * 15, 0, 0, 0);
    public string Label => (RelativePath ?? Entry.Name) + (Entry.IsLink ? " (link)" : "");
    public string Icon => Entry.IsFolder ? IsExpanded ? "\uE838" : "\uE8B7" : "\uE8A5";
    public bool IsExpanded { get; private set; }
    public double ContentOpacity { get; private set; } = 1;
    public Visibility DropHighlight { get; private set; } = Visibility.Collapsed;
    public string GitMarker { get; private set; } = "";
    public int LabelSpan => GitMarker.Length == 0 ? 2 : 1;
    public string RowToolTip { get; private set; } = (relativePath ?? entry.Name) + (entry.IsLink ? " (link)" : "");
    private GitPathState gitState;

    public override string ToString() => Label;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetGitState(GitPathState state)
    {
        if (gitState == state)
        {
            return;
        }

        gitState = state;
        GitMarker = state == GitPathState.None ? "" : Entry.IsFolder ? "•" : FileMarker(state);
        var labels = new List<string>();
        if (state.HasFlag(GitPathState.Conflict)) labels.Add("Merge conflict");
        if (state.HasFlag(GitPathState.Modified)) labels.Add("Unstaged changes");
        if (state.HasFlag(GitPathState.Untracked)) labels.Add("Untracked");
        if (state.HasFlag(GitPathState.Staged)) labels.Add("Staged");
        if (state.HasFlag(GitPathState.Incoming)) labels.Add("Incoming changes to pull");
        if (state.HasFlag(GitPathState.Outgoing)) labels.Add("Outgoing changes to push");
        RowToolTip = labels.Count == 0 ? Label : Label + "\nGit · " + string.Join(" · ", labels);

        PropertyChanged?.Invoke(this, new(nameof(GitMarker)));
        PropertyChanged?.Invoke(this, new(nameof(LabelSpan)));
        PropertyChanged?.Invoke(this, new(nameof(RowToolTip)));
    }

    private static string FileMarker(GitPathState state)
    {
        string local = state.HasFlag(GitPathState.Conflict) ? "!"
            : state.HasFlag(GitPathState.Untracked) ? "?"
            : state.HasFlag(GitPathState.Modified) ? "M"
            : state.HasFlag(GitPathState.Staged) ? "S" : "";
        string incoming = state.HasFlag(GitPathState.Incoming) ? "↓" : "";
        string outgoing = state.HasFlag(GitPathState.Outgoing) ? "↑" : "";
        return local + incoming + outgoing;
    }

    public void SetCut(bool cut)
    {
        double opacity = cut ? 0.44 : 1;
        if (ContentOpacity != opacity)
        {
            ContentOpacity = opacity;
            PropertyChanged?.Invoke(this, new(nameof(ContentOpacity)));
        }
    }

    public void SetDropTarget(bool target)
    {
        DropHighlight = target ? Visibility.Visible : Visibility.Collapsed;
        PropertyChanged?.Invoke(this, new(nameof(DropHighlight)));
    }

    public void SetExpanded(bool isExpanded)
    {
        if (IsExpanded != isExpanded)
        {
            IsExpanded = isExpanded;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
        }
    }
}
