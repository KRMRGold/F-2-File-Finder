using F2.Core;

namespace F2.App;

internal sealed class FolderListing : IDisposable
{
    private readonly CancellationTokenSource work = new();
    private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Dictionary<FolderSort, BrowserEntry[]> sortedEntries = [];
    public List<BrowserEntry> Entries { get; } = [];

    public BrowserEntry[] SortedEntries(FolderSort sort)
    {
        if (!sortedEntries.TryGetValue(sort, out var entries))
        {
            entries = FolderSorting.Order(Entries, sort);
            sortedEntries.Add(sort, entries);
        }
        return entries;
    }
    public Task<bool> Ready => ready.Task;
    public bool IsLoading { get; private set; } = true;
    public bool ShowLoading { get; private set; }
    public string? Error { get; private set; }

    public FolderListing(string path, Action<FolderListing, bool> changed)
    {
        _ = ReportSlowLoadAsync(changed, work.Token);
        _ = LoadAsync(path, changed);
    }

    private async Task ReportSlowLoadAsync(Action<FolderListing, bool> changed, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(180), token);
            if (IsLoading)
            {
                ShowLoading = true;
                changed(this, true);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task LoadAsync(string path, Action<FolderListing, bool> changed)
    {
        var token = work.Token;
        try
        {
            await foreach (var batch in FolderReader.ReadAsync(path, token))
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                Entries.AddRange(batch);
                sortedEntries.Clear();
                bool firstBatch = ready.TrySetResult(true);
                changed(this, firstBatch);
            }
            ready.TrySetResult(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ready.TrySetCanceled(token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = error.Message;
            ready.TrySetResult(false);
        }
        finally
        {
            bool publish = !token.IsCancellationRequested;
            IsLoading = false;
            ShowLoading = false;
            work.Cancel();
            work.Dispose();
            if (publish)
            {
                changed(this, true);
            }
        }
    }

    public void Dispose()
    {
        if (IsLoading)
        {
            work.Cancel();
            ready.TrySetCanceled();
        }
    }
}
