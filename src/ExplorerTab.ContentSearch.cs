using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace TinyExplorer;

// The search box's "내용" choice: lists the files whose contents have the search term, instead of those whose name
// has it. The contents are read in the background and the files join the list as found.
internal sealed partial class ExplorerTab
{
    private readonly record struct ContentResult(DateTime LastWriteTimeUtc, long Length, bool Matches);

    // Starts the reading once typing, or the folder being read, rests.
    private readonly System.Windows.Forms.Timer contentTimer = new() { Interval = 300 };
    // What was found for the current search term, by path; out of date once the file's time or size differs.
    private readonly Dictionary<string, ContentResult> contentResults = new(StringComparer.OrdinalIgnoreCase);
    private SearchTarget searchTarget;
    // For the "종류" choice: what the words name; null when a word names no kind, so nothing is listed.
    private Func<FileSystemInfo, bool>? searchKind;
    private CancellationTokenSource? contentSearch;

    // Shown after the result count while files are being read.
    internal string? ContentSearchProgress { get; private set; }

    private bool SearchesContents => searchTarget == SearchTarget.Contents && searchTerm.Length > 0;

    private bool SearchesKinds => searchTarget == SearchTarget.Kinds && searchTerm.Length > 0;

    private bool MatchesPattern(FileSystemInfo entry) =>
        FileSystemName.MatchesSimpleExpression(searchPattern, entry.Name, ignoreCase: true);

    // With * or ?, the whole name has to match the term; otherwise the term is anywhere in it.
    private bool MatchesName(FileInfo file) => NameMatches(searchTerm, file.Name);

    // Folders are listed only by the "종류" search.
    private bool MatchesSearch(FileSystemInfo entry) => MatchesPattern(entry) &&
        (SearchesKinds ? searchKind?.Invoke(entry) == true
            : entry is FileInfo file &&
              (SearchesContents ? FindContentResult(file) is { Matches: true } : MatchesName(file)));

    private ContentResult? FindContentResult(FileInfo file) =>
        contentResults.TryGetValue(file.FullName, out ContentResult result) &&
        result.LastWriteTimeUtc == file.LastWriteTimeUtc && result.Length == file.Length ? result : null;

    private void QueueContentSearch()
    {
        if (!SearchesContents || IsDisposed)
            return;
        contentTimer.Stop();
        contentTimer.Start();
    }

    private void CancelContentSearch()
    {
        contentTimer.Stop();
        contentSearch?.Cancel();
        contentSearch = null;
        ContentSearchProgress = null;
    }

    private async Task SearchContentsAsync()
    {
        // A search still running for this term finishes first; the timer comes back for the files added since.
        if (contentSearch is not null)
            return;
        contentTimer.Stop();
        if (!SearchesContents)
            return;

        FileInfo[] unread = folderRows.Select(row => row.Tag).OfType<FileInfo>()
            .Where(file => MatchesPattern(file) && FindContentResult(file) is null).ToArray();
        if (unread.Length == 0)
        {
            // A changed file read before may have to leave the list.
            ShowContentResults();
            return;
        }

        using var search = new CancellationTokenSource();
        contentSearch = search;
        CancellationToken token = search.Token;
        string term = searchTerm;
        var found = new ConcurrentQueue<(FileInfo File, bool Matches)>();
        Task reading = Task.Run(() => Parallel.ForEach(unread,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount), CancellationToken = token },
            file => found.Enqueue((file, FileContentSearch.CanRead(file) &&
                FileContentSearch.Contains(file.FullName, term, token)))));
        try
        {
            int done = 0;
            bool finished;
            do
            {
                ContentSearchProgress = $"내용 검색 중… ({done:N0}/{unread.Length:N0})";
                FolderProgressChanged?.Invoke();
                await Task.WhenAny(reading, Task.Delay(200, token));
                if (token.IsCancellationRequested)
                    break;
                finished = reading.IsCompleted;
                while (found.TryDequeue(out var result))
                {
                    contentResults[result.File.FullName] =
                        new ContentResult(result.File.LastWriteTimeUtc, result.File.Length, result.Matches);
                    done++;
                }
                ShowContentResults();
            }
            while (!finished);
            await reading;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (contentSearch == search)
            {
                contentSearch = null;
                ContentSearchProgress = null;
                FolderProgressChanged?.Invoke();
            }
        }
    }

    // Adds the rows whose file was found to match, and drops those that no longer do; the others stay as they
    // are, with the selection and scroll position.
    private void ShowContentResults()
    {
        var added = new List<ListViewItem>();
        var removed = new List<ListViewItem>();
        foreach (ListViewItem row in folderRows)
        {
            if (row.Tag is not FileInfo file)
                continue;
            bool listed = row.ListView == files;
            bool matches = MatchesSearch(file);
            if (matches && !listed)
                added.Add(row);
            else if (listed && !matches)
                removed.Add(row);
        }
        if (added.Count == 0 && removed.Count == 0)
            return;

        files.BeginUpdate();
        try
        {
            foreach (ListViewItem row in removed)
                row.Remove();
            if (added.Count > 0)
            {
                AddVisibleRows(added);
                if (files.ListViewItemSorter is not null)
                    files.Sort();
            }
        }
        finally
        {
            files.EndUpdate();
        }
        FolderProgressChanged?.Invoke();
    }
}
