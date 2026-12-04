using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace F2.App;

public sealed partial class BrowserPane
{
    private ColumnNavigation? searchColumn;
    private string? searchRoot;
    private CancellationTokenSource? searchWork;
    private BrowserEntry[] searchEntries = [];
    private string? searchSummary;

    private bool ShowingSearch(ColumnNavigation column) => searchColumn == column && searchSummary is not null;

    private void OpenSearch(object sender, RoutedEventArgs args) => OpenSearch();

    private void OpenSearch()
    {
        if (navigation.Active is not { } active || IsTransferring)
        {
            return;
        }
        if (searchColumn != active || !LocalPaths.Comparer.Equals(searchRoot, active.Path))
        {
            CloseSearch();
        }
        searchColumn = active;
        searchRoot = active.Path;
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.PlaceholderText = $"Search {FolderName(active.Path)}";
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void CloseSearch(object sender, RoutedEventArgs args) => CloseSearch(focusColumn: true);

    private void CloseSearch(bool focusColumn = false)
    {
        if (searchColumn is not { } column)
        {
            return;
        }
        searchColumn = null;
        searchRoot = null;
        searchWork?.Cancel();
        searchEntries = [];
        searchSummary = null;
        SearchBox.Text = "";
        SearchBar.Visibility = Visibility.Collapsed;
        if (focusColumn)
        {
            panes.GetValueOrDefault(column)?.Heading.Focus(FocusState.Programmatic);
            ScheduleRender(immediate: true);
        }
    }

    private void SearchKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CloseSearch(focusColumn: true);
        }
        else if (args.Key == VirtualKey.Enter && searchColumn is { } column)
        {
            args.Handled = true;
            if (ShowingSearch(column) && panes[column].Rows.FirstOrDefault() is { RelativePath: not null } row)
            {
                var pane = panes[column];
                SelectOnly(pane, row);
                navigation.Focus(row.Entry.Path);
                pane.List.ScrollIntoView(row);
                pane.List.Focus(FocusState.Keyboard);
                (pane.List.ContainerFromItem(row) as ListViewItem)?.Focus(FocusState.Keyboard);
                ScheduleRender();
            }
        }
    }

    private void SearchTextChanged(object sender, TextChangedEventArgs args) => _ = SearchAsync(clearResults: true);

    private async Task SearchAsync(bool clearResults)
    {
        if (searchColumn is null || searchRoot is not { } root)
        {
            return;
        }

        searchWork?.Cancel();
        string query = SearchBox.Text.Trim();
        if (clearResults || query.Length == 0)
        {
            searchEntries = [];
            searchSummary = query.Length == 0 ? null : "Searching…";
            ScheduleRender(immediate: true);
        }
        if (query.Length == 0)
        {
            return;
        }

        using var work = new CancellationTokenSource();
        searchWork = work;
        try
        {
            await Task.Delay(200, work.Token);
            const int limit = 500;
            FolderSearchResult result = await Task.Run(() => FolderReader.Search(root, query, limit, work.Token), work.Token);
            if (!work.IsCancellationRequested)
            {
                searchEntries = result.Entries.ToArray();
                searchSummary = result.Limited ? $"Showing {limit} matches. Narrow your search to see others."
                    : result.Entries.Count switch
                    {
                        0 => "No matches",
                        1 => "1 match",
                        int count => $"{count:N0} matches",
                    };
                if (result.SkippedFolders)
                {
                    searchSummary += " · Some folders could not be read";
                }
                ScheduleRender(immediate: true);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error))
        {
            if (!work.IsCancellationRequested)
            {
                searchEntries = [];
                searchSummary = $"Could not search. {error.Message}";
                ScheduleRender(immediate: true);
            }
        }
        finally
        {
            if (searchWork == work)
            {
                searchWork = null;
            }
        }
    }
}
