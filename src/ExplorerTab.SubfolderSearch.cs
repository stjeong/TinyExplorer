using System.IO.Enumeration;
using System.Threading.Channels;

namespace TinyExplorer;

// Enter in the search box searches the folder and every folder below it. The files found are listed under a
// "Search Results" node at the top of the tree, with a column for the folder each one is in.
internal sealed partial class ExplorerTab
{
    internal const string SearchResultsTitle = "Search Results";
    // Not a path, so everything that works on the selected node's folder leaves the results alone.
    private static readonly object SearchResultsTag = new();
    private TreeNode? searchResultsNode;
    private CancellationTokenSource? subfolderSearch;
    private (string Root, string Pattern, string Term, bool Contents)? subfolderQuery;
    private ColumnHeader? locationColumn;

    internal bool IsSearchResults => searchResultsNode is not null && tree.SelectedNode == searchResultsNode;

    // The folder the shown results were searched in.
    internal string? SearchResultsRoot => subfolderQuery?.Root;

    // A name matches a term with * or ? as a whole; any other term anywhere in the name.
    internal static bool NameMatches(string term, string name) =>
        term.AsSpan().IndexOfAny('*', '?') >= 0
            ? FileSystemName.MatchesSimpleExpression(term, name, ignoreCase: true)
            : name.Contains(term, StringComparison.OrdinalIgnoreCase);

    // From the search box's Enter: searches the folder shown, or again the folder of the results shown.
    internal void SearchSubfolders(string pattern, string term, bool contents)
    {
        string? root = IsSearchResults ? SearchResultsRoot : CanSearch ? CurrentPath : null;
        if (root is null)
            return;
        pattern = pattern.Trim() is "" or "*.*" ? "*" : pattern.Trim();
        term = term.Trim();
        if (term.Length == 0 && pattern == "*")
        {
            ShowNotice("검색어나 필터 조건을 입력하세요.");
            return;
        }

        subfolderQuery = (root, pattern, term, contents);
        if (searchResultsNode is null)
        {
            searchResultsNode = new TreeNode(SearchResultsTitle) { Tag = SearchResultsTag };
            searchResultsNode.ImageKey = searchResultsNode.SelectedImageKey = FolderImageKey;
            tree.Nodes.Insert(0, searchResultsNode);
        }
        if (tree.SelectedNode == searchResultsNode)
            ShowSearchResults();
        else
            tree.SelectedNode = searchResultsNode;
        searchResultsNode.EnsureVisible();
        FocusFileList();
    }

    private void ShowSearchResults()
    {
        if (subfolderQuery is not { } query)
            return;
        CancelFolderLoad();
        CancelSubfolderSearch();
        selectFirstAfterLoad = false;
        notice = null;
        mediaTimer.Stop();
        mediaInfo = mediaPath = null;
        Text = SearchResultsTitle;
        files.Visible = true;
        driveOverview.Visible = false;
        BeginFileRows();
        ShowLocationColumn(true);
        ApplyLayout(ListLayout.Details);
        Status = "검색 중…";
        FolderChanged?.Invoke(this, EventArgs.Empty);
        _ = SearchSubfoldersAsync(query);
    }

    private void CancelSubfolderSearch()
    {
        subfolderSearch?.Cancel();
        subfolderSearch = null;
    }

    private async Task SearchSubfoldersAsync((string Root, string Pattern, string Term, bool Contents) query)
    {
        using var search = new CancellationTokenSource();
        subfolderSearch = search;
        CancellationToken token = search.Token;
        var channel = Channel.CreateBounded<FileInfo[]>(4);
        FileAttributes skip = enumeration.AttributesToSkip;
        int foldersRead = 0;
        _ = Task.Run(() => FindFiles(query, skip, channel.Writer, () => Interlocked.Increment(ref foldersRead), token));
        string title = Text;
        Text = $"{title} ⌛";
        try
        {
            await foreach (FileInfo[] batch in channel.Reader.ReadAllAsync(token))
            {
                var rows = batch.Select(CreateResultRow).ToArray();
                folderRows.AddRange(rows);
                AddVisibleRows(rows, filtered: false);
                Status = $"검색 중… {folderRows.Count:N0}개 찾음 · 폴더 {Volatile.Read(ref foldersRead):N0}개 확인";
                FolderProgressChanged?.Invoke();
                await Task.Delay(1, token);
            }
            Status = $"{query.Root} 및 하위 폴더에서 {folderRows.Count:N0}개 찾음 · 폴더 {foldersRead:N0}개 확인";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"검색하지 못했습니다: {ex.Message}";
        }
        finally
        {
            if (subfolderSearch == search)
                subfolderSearch = null;
            if (!IsDisposed && Text == $"{title} ⌛")
                Text = title;
        }
        if (!IsDisposed && IsSearchResults)
            FolderProgressChanged?.Invoke();
    }

    // Walks the folders without following symbolic links or junctions, so a link to a folder above cannot loop.
    // Folders that cannot be read are passed over.
    private static void FindFiles((string Root, string Pattern, string Term, bool Contents) query, FileAttributes skip,
        ChannelWriter<FileInfo[]> writer, Action folderRead, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = skip, ReturnSpecialDirectories = false
        };
        var batch = new List<FileInfo>();
        long lastSent = Environment.TickCount64;
        try
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(query.Root));
            while (pending.TryPop(out DirectoryInfo? folder))
            {
                token.ThrowIfCancellationRequested();
                IEnumerable<FileSystemInfo> entries;
                try
                {
                    entries = folder.EnumerateFileSystemInfos("*", options).ToArray();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                folderRead();
                var subfolders = new List<DirectoryInfo>();
                foreach (FileSystemInfo entry in entries)
                {
                    if (entry is DirectoryInfo directory)
                    {
                        if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            subfolders.Add(directory);
                    }
                    else if (entry is FileInfo file && Matches(file, query, token))
                    {
                        batch.Add(file);
                    }
                }
                // Visited in name order, as the tree shows them.
                foreach (DirectoryInfo subfolder in subfolders.OrderByDescending(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
                    pending.Push(subfolder);

                if (batch.Count >= 200 || (batch.Count > 0 && Environment.TickCount64 - lastSent > 150))
                {
                    writer.WriteAsync([.. batch], token).AsTask().GetAwaiter().GetResult();
                    batch.Clear();
                    lastSent = Environment.TickCount64;
                }
            }
            if (batch.Count > 0)
                writer.WriteAsync([.. batch], token).AsTask().GetAwaiter().GetResult();
            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private static bool Matches(FileInfo file, (string Root, string Pattern, string Term, bool Contents) query,
        CancellationToken token)
    {
        if (!FileSystemName.MatchesSimpleExpression(query.Pattern, file.Name, ignoreCase: true))
            return false;
        if (query.Term.Length == 0)
            return true;
        if (!query.Contents)
            return NameMatches(query.Term, file.Name);
        try
        {
            return FileContentSearch.CanRead(file) && FileContentSearch.Contains(file.FullName, query.Term, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private ListViewItem CreateResultRow(FileInfo file)
    {
        ListViewItem row = CreateRow(file, file);
        ListViewItem.ListViewSubItem location = row.SubItems.Add(file.DirectoryName ?? "");
        location.ForeColor = ExplorerColors.SecondaryText;
        return row;
    }

    // The "위치" column is there only while results are shown.
    private void ShowLocationColumn(bool shown)
    {
        if (shown && locationColumn is null)
        {
            locationColumn = files.Columns.Add("위치", ColumnWidth(320));
        }
        else if (!shown && locationColumn is not null)
        {
            files.Columns.Remove(locationColumn);
            locationColumn.Dispose();
            locationColumn = null;
        }
    }
}
