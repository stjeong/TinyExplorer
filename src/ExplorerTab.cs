using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Channels;
using Microsoft.Win32;

namespace TinyExplorer;

// How the file list shows a folder: rows with details, or large previews of the images.
internal enum ListLayout { Details, Thumbnails }

internal sealed partial class ExplorerTab : TabPage
{
    private const string FolderImageKey = "folder";
    // Folder icons with badges: "folder:git" for a git working tree, "folder:shared" for a folder Syncthing shares,
    // "folder:git:shared" for both; a list row's folder link adds ":link" for the link arrow.
    private const string FolderKeyPrefix = "folder:";
    // Stands for the drive overview where a folder has its path, also in the saved session; ThisPcTitle is shown.
    private const string ThisPc = "This PC";
    internal static readonly string ThisPcTitle = $"{Environment.MachineName} PC";
    private const int FolderBatchSize = 200;
    private static readonly string[] FileSizeUnits = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
    private readonly EnumerationOptions enumeration = new();
    private readonly SplitContainer split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, TabStop = false };
    private readonly TreeView tree = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        LabelEdit = true,
        FullRowSelect = true,
        ShowLines = false,
        AccessibleName = "드라이브 및 폴더"
    };
    private readonly TreeNode thisPcNode = new(ThisPcTitle) { Tag = ThisPc };
    private TreeNode? directRoot;
    private readonly DriveOverview driveOverview = new() { Visible = false };
    private readonly ContextMenuStrip folderMenu = new();
    private readonly IconMenuItem toggleFavorite = new("", MenuIcons.Star);
    private readonly ToolStripMenuItem newFolder = new("새 폴더");
    private readonly ToolStripMenuItem newTextDocument = new("새 텍스트 문서");
    private readonly ToolStripMenuItem openWith = new("Open with");
    private readonly ToolStripMenuItem copyAsPath = new("Copy as path");
    private readonly ToolStripMenuItem properties = new("Properties");
    private readonly ToolStripMenuItem mountImage = new("드라이브로 마운트");
    private readonly ToolStripMenuItem ejectDrive = new("Eject");
    private readonly ToolStripMenuItem compressTo = new("Compress to");
    private readonly ToolStripMenuItem pinToStart = new("Pin to Start");
    private readonly ToolStripMenuItem gitMenu = new("git");
    private readonly ToolStripMenuItem syncthingShare = new("Syncthing 공유");
    private readonly ToolStripMenuItem syncthingProperties = new("Syncthing 속성");
    private readonly ToolStripMenuItem gitSync = new("sync");
    private readonly ToolStripMenuItem gitCommit = new("commit");
    private readonly ToolStripMenuItem extractAll = new("Extract All...");
    private readonly ToolStripMenuItem openFileLocation = new("Open file location");
    private bool archiving;
    private readonly ToolStripSeparator newFolderSeparator = new();
    private readonly ToolStripSeparator appSeparator = new();
    private IReadOnlyList<ToolStripItem> borrowedItems = [];
    private readonly IReadOnlySet<string> favorites;
    private ImageList? entryImages;
    // The large images of the thumbnail layout, for one folder: type icons, then previews as they load.
    private ImageList? thumbnailImages;
    private string? thumbnailFolder;
    private readonly HashSet<string> loadedThumbnails = new(StringComparer.Ordinal);
    private CancellationTokenSource? thumbnailLoad;
    private readonly Dictionary<string, ListLayout> folderLayouts;
    private readonly ListView files = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        LabelEdit = true,
        FullRowSelect = true,
        MultiSelect = true,
        AllowColumnReorder = true,
        AccessibleName = "파일 목록"
    };
    private readonly Label emptyFolder = new()
    {
        Text = EmptyFolderText,
        AutoSize = true,
        Visible = false
    };
    private readonly EntrySorter entrySorter = new();
    private readonly List<ListViewItem> folderRows = [];
    // The folder whose entries folderRows holds (all of them, or the start of a read that stopped).
    private string? rowsPath;
    private CancellationTokenSource? folderLoad;
    private FileSelection? selectionAfterLoad;
    private bool selectFirstAfterLoad;
    private string searchPattern = "*";
    private string searchTerm = "";
    private readonly Dictionary<string, FolderSort> folderSorts;
    private int dpi = 96;
    private int fontSize = ExplorerForm.DefaultFontSize;
    private int treeWidth = 245;
    private bool applyingLayout;
    private bool startingRename;
    private bool startingTreeRename;
    private bool reorderingTree;
    private const int MaxHistory = 100;
    private readonly LinkedList<string> history = new();
    private LinkedListNode<string>? historyCurrent;
    private bool movingInHistory;

    internal event EventHandler? FolderChanged;
    internal event Action? FolderProgressChanged;
    internal event Action<string>? OpenInNewTabRequested;
    internal event Action<string>? ToggleFavoriteRequested;
    internal event Action<FileSystemInfo, string>? EntryRenamed;
    internal event Action<string, FolderSort>? FolderSortChanged;
    // The columns' display order after the user dragged a header: element i is where column i shows.
    internal event Action<int[]>? ColumnOrderChanged;

    // Cuts the tab loose from the window that shows it, before another window takes it over.
    internal void ReleaseFromWindow()
    {
        FolderChanged = null;
        FolderProgressChanged = null;
        OpenInNewTabRequested = null;
        ToggleFavoriteRequested = null;
        EntryRenamed = null;
        FolderSortChanged = null;
        ColumnOrderChanged = null;
        HiddenColumnsChanged = null;
    }

    internal string? CurrentPath => tree.SelectedNode?.Tag as string;
    private string status = "드라이브를 선택하세요.";
    // The result of an action such as git sync, shown before the folder's own status until another folder is
    // shown, so a reload (git pull changing the folder) does not wipe it.
    private string? notice;
    internal string Status
    {
        get
        {
            string text = notice is null ? status : $"{notice}  |  {status}";
            return mediaInfo is null ? text : $"{text}  |  {mediaInfo}";
        }
        private set => status = value;
    }
    // Duration and codecs of the one video or audio file selected in the list; null for any other selection.
    private string? mediaInfo;
    private string? mediaPath;
    private readonly System.Windows.Forms.Timer mediaTimer = new() { Interval = 150 };

    // Called as the selection changes. The file is read once the selection rests, so moving through the list with
    // the arrow keys does not open every file on the way.
    private void QueueMediaInfo()
    {
        mediaTimer.Stop();
        FileInfo? file = SelectedMediaFile();
        if (file is not null && file.FullName == mediaPath)
            return;

        mediaPath = null;
        if (mediaInfo is not null)
        {
            mediaInfo = null;
            FolderProgressChanged?.Invoke();
        }
        if (file is not null)
            mediaTimer.Start();
    }

    private FileInfo? SelectedMediaFile() =>
        CanSearch && files.SelectedIndices.Count == 1 && files.SelectedItems[0].Tag is FileInfo file && MediaInfo.IsMedia(file)
            ? file : null;

    private async Task ShowMediaInfoAsync()
    {
        mediaTimer.Stop();
        if (SelectedMediaFile()?.FullName is not { } path)
            return;

        mediaPath = path;
        string? info = await Task.Run(() => MediaInfo.Read(path));
        if (Disposing || IsDisposed || mediaPath != path)
            return;
        mediaInfo = info;
        if (info is not null)
            FolderProgressChanged?.Invoke();
    }

    private readonly HashSet<string> busyRepositories = new(StringComparer.OrdinalIgnoreCase);
    internal bool CanSearch => tree.SelectedNode is { Tag: string } node && node != thisPcNode;
    internal bool IsThisPc => tree.SelectedNode == thisPcNode;
    internal bool IsTreeFocused => tree.Focused;
    internal bool CanPaste => CanSearch && (files.Focused || tree.Focused);
    internal int? FilteredFileCount => CanSearch && HasActiveSearch ? files.Items.Count : null;
    private bool HasActiveSearch => searchPattern != "*" || searchTerm.Length > 0;
    internal FileSystemInfo[] GetFocusedListSelection() => files.Focused
        ? GetSelectedListEntries().ToArray()
        : [];

    private IEnumerable<FileSystemInfo> GetSelectedListEntries() =>
        files.SelectedItems.OfType<ListViewItem>().Select(item => item.Tag)
            .OfType<FileSystemInfo>();

    private string[] GetSelectedListPaths() => GetSelectedListEntries().Select(entry => entry.FullName).ToArray();

    internal bool TryCopySelection()
    {
        string[] paths = files.Focused
            ? GetSelectedListPaths()
            : tree.Focused && !IsThisPc && CurrentPath is { } path ? [path] : [];
        return paths.Length > 0 && PutOnClipboard(paths, DragDropEffects.Copy, "복사");
    }

    // Cuts the list's selection, or the tree's selected folder (not a drive). Tabs showing a folder that is
    // moved away go to a neighbouring folder when it is pasted.
    internal bool TryCutSelection()
    {
        string[] paths = files.Focused
            ? GetSelectedListPaths()
            : tree.Focused && CanSearch && CurrentPath is { } path && Path.GetDirectoryName(path) is not null ? [path] : [];
        if (paths.Length == 0 || !PutOnClipboard(paths, DragDropEffects.Move, "잘라내기"))
            return paths.Length > 0;
        CutMarks.Set(paths);
        return true;
    }

    // Dims the icons of cut rows (LVIS_CUT), as Windows Explorer does; all rows when the cut paths changed,
    // or just the rows being added.
    private void MarkCutRows(IEnumerable<ListViewItem> rows, bool clearOthers)
    {
        if (!files.IsHandleCreated || (CutMarks.IsEmpty && !clearOthers))
            return;

        const uint Cut = 0x4; // LVIS_CUT
        foreach (ListViewItem row in rows)
        {
            bool cut = row.Tag is FileSystemInfo entry && CutMarks.Contains(entry.FullName);
            if (!cut && !clearOthers)
                continue;
            var state = new ListViewItemState { Mask = 0x8 /* LVIF_STATE */, State = cut ? Cut : 0, StateMask = Cut };
            SendMessage(files.Handle, 0x102B /* LVM_SETITEMSTATE */, row.Index, ref state);
        }
    }

    private void OnCutMarksChanged() => MarkCutRows(files.Items.Cast<ListViewItem>(), clearOthers: true);

    private bool PutOnClipboard(string[] paths, DragDropEffects dropEffect, string caption)
    {
        try
        {
            using var effect = new MemoryStream(BitConverter.GetBytes((int)dropEffect));
            // FileDrop alone, as Explorer puts it: the FileName and FileNameW formats .NET adds by default hold
            // local paths, which break the paste of the shell on the other side of a Remote Desktop connection.
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, autoConvert: false, paths);
            data.SetData("Preferred DropEffect", autoConvert: false, effect);
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(FindForm(), ex.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        return true;
    }

    internal ExplorerTab(bool hideHiddenItems, Dictionary<string, FolderSort> folderSorts, IReadOnlySet<string> favorites,
        Dictionary<string, ListLayout> folderLayouts)
    {
        this.folderSorts = folderSorts;
        this.folderLayouts = folderLayouts;
        this.favorites = favorites;
        CutMarks.Changed += OnCutMarksChanged;
        SyncthingFolders.Changed += UpdateFolderIcons;
        GitFolders.Changed += UpdateFolderIcons;
        StartMenuApp.Prefetch(UNote);
        Text = ThisPcTitle;
        SetColors();
        tree.HandleCreated += (_, _) => ExplorerColors.ApplyExplorerTheme(tree);
        files.HandleCreated += (_, _) =>
        {
            ExplorerColors.ApplyExplorerTheme(files);
            ListViewSortHeader.Set(files, files.ListViewItemSorter is null ? null : entrySorter.Sort);
        };
        files.SelectedIndexChanged += (_, _) => QueueMediaInfo();
        mediaTimer.Tick += (_, _) => _ = ShowMediaInfoAsync();
        contentTimer.Tick += (_, _) => _ = SearchContentsAsync();
        enumeration.AttributesToSkip = hideHiddenItems ? FileAttributes.Hidden : 0;
        InitializeColumns();
        files.ListViewItemSorter = entrySorter;
        // ColumnReordered comes before the header applies the new order, so read it afterwards.
        files.ColumnReordered += (_, _) => files.BeginInvoke(() =>
        {
            // The order saved is that of the usual columns, not with the search results' "위치".
            if (!files.IsDisposed && locationColumn is null)
                ColumnOrderChanged?.Invoke(ColumnOrder);
        });
        files.ColumnClick += (_, e) =>
        {
            if (CurrentPath is { } path && path != ThisPc)
                FolderSortChanged?.Invoke(path, GetSort(path).SelectColumn((EntryColumn)e.Column));
        };
        tree.TreeViewNodeSorter = new FolderNodeSorter();

        split.Panel1.Controls.Add(tree);
        split.Panel2.Controls.Add(files);
        split.Panel2.Controls.Add(driveOverview);
        driveOverview.DriveActivated += path =>
        {
            if (DriveNodes.FirstOrDefault(node =>
                string.Equals(node.Tag as string, path, StringComparison.OrdinalIgnoreCase)) is { } node)
            {
                bool keyboard = driveOverview.ContainsFocus;
                tree.SelectedNode = node;
                node.EnsureVisible();
                // The drives were in use, and are now hidden: the drive's files take the keyboard.
                if (keyboard)
                    FocusFileList();
            }
        };
        split.Panel2.Controls.Add(emptyFolder);
        emptyFolder.BringToFront();
        files.LocationChanged += (_, _) => PositionEmptyFolderMessage();
        emptyFolder.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && CanSearch)
                ShowFolderMenu(files, files.PointToClient(emptyFolder.PointToScreen(e.Location)), null);
        };
        Controls.Add(split);

        split.SizeChanged += (_, _) => ApplySplitter();
        split.SplitterMoved += (_, _) =>
        {
            if (!applyingLayout)
                treeWidth = (int)Math.Round(split.SplitterDistance * 96.0 / dpi);
        };

        tree.AfterSelect += (_, e) =>
        {
            if (!reorderingTree && e.Node is { Tag: string } node)
                ShowLocation(node, pendingSelection);
            else if (!reorderingTree && e.Node is { } results && results == searchResultsNode)
                ShowLocation(results);
        };
        tree.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;

            var hit = tree.HitTest(e.Location);
            if (hit.Location == TreeViewHitTestLocations.PlusMinus && hit.Node is { IsExpanded: false } node)
                tree.SelectedNode = node;
        };
        var openInNewTab = new ToolStripMenuItem("새 탭으로 띄우기");
        openInNewTab.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                OpenInNewTabRequested?.Invoke(path);
        };
        var openInExplorer = new ToolStripMenuItem("윈도우 탐색기로 열기");
        openInExplorer.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                OpenInWindowsExplorer(path);
        };
        var openInTerminal = new IconMenuItem("터미널에서 열기", MenuIcons.Terminal);
        openInTerminal.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                OpenInTerminal(path);
        };
        gitSync.Click += (_, _) =>
        {
            if (gitSync.Tag is string[] { Length: > 0 } repositories)
                _ = SyncRepositoriesAsync(repositories);
        };
        gitCommit.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                _ = CommitRepositoryAsync(path);
        };
        gitMenu.DropDownItems.AddRange([gitSync, gitCommit]);
        syncthingShare.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                _ = ShareWithSyncthingAsync(path);
        };
        syncthingProperties.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                _ = ShowSyncthingPropertiesAsync(path);
        };
        toggleFavorite.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                ToggleFavoriteRequested?.Invoke(Path.TrimEndingDirectorySeparator(path));
        };
        newFolder.Click += (_, _) => CreateEntry(textDocument: false);
        newTextDocument.Click += (_, _) => CreateEntry(textDocument: true);
        copyAsPath.Click += (_, _) =>
        {
            if (copyAsPath.Tag is not string itemPath)
                return;

            try
            {
                Clipboard.SetText(itemPath);
            }
            catch (ExternalException ex)
            {
                MessageBox.Show(FindForm(), ex.Message, "복사", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        properties.Click += (_, _) =>
        {
            if (properties.Tag is not string itemPath)
                return;

            const uint filePath = 0x00000002; // SHOP_FILEPATH
            var owner = FindForm();
            if (!SHObjectProperties(owner?.Handle ?? Handle, filePath, itemPath, null))
                MessageBox.Show(owner, $"속성 창을 열 수 없습니다.\n{itemPath}", "Properties",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        mountImage.Click += (_, _) =>
        {
            if (mountImage.Tag is string imagePath)
                MountImage(imagePath);
        };
        ejectDrive.Click += (_, _) =>
        {
            if (ejectDrive.Tag is string driveRoot)
                EjectDrive(driveRoot);
        };
        var zipFile = new ToolStripMenuItem("ZIP File");
        zipFile.Click += (_, _) => CompressSelection(Archives.Kind.Zip);
        var tarFile = new ToolStripMenuItem("TAR File");
        tarFile.Click += (_, _) => CompressSelection(Archives.Kind.Tar);
        compressTo.DropDownItems.AddRange([zipFile, tarFile]);
        pinToStart.Click += (_, _) =>
        {
            if (pinToStart.Tag is not (string path, string verb))
                return;
            try
            {
                ShellContextMenu.Invoke(path, verb, FindForm()?.Handle ?? Handle);
            }
            catch (UnauthorizedAccessException)
            {
                // Windows lets only its own Explorer menu pin to Start: the verb is refused in any other process,
                // and also when run in Explorer through its automation objects. So the user pins it there.
                string label = pinToStart.Text ?? "Pin to Start";
                MessageBox.Show(FindForm(),
                    "Windows는 탐색기 밖에서 시작 메뉴에 고정하거나 고정을 해제하는 것을 허용하지 않습니다.\n" +
                    $"윈도우 탐색기에서 이 파일을 선택해 열겠습니다. 파일을 오른쪽 클릭해 \"{label}\"을 눌러 주세요.\n\n{path}",
                    label, MessageBoxButtons.OK, MessageBoxIcon.Information);
                SelectInWindowsExplorer(path);
            }
            catch (Exception ex) when (ex is COMException or IOException)
            {
                MessageBox.Show(FindForm(), ex.Message, pinToStart.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        extractAll.Click += (_, _) =>
        {
            if (extractAll.Tag is string archive)
                ExtractArchive(archive);
        };
        openFileLocation.Click += (_, _) =>
        {
            if (openFileLocation.Tag is string located)
                OpenEntryLocation(located);
        };
        folderMenu.Items.AddRange([openFileLocation, openInNewTab, openInExplorer, openInTerminal, gitMenu, syncthingShare, syncthingProperties, new ToolStripSeparator(), toggleFavorite,
            openWith, pinToStart, mountImage, ejectDrive, compressTo, extractAll, copyAsPath, properties, newFolderSeparator, newFolder,
            newTextDocument]);
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.Node is not { Tag: string path } node || node == thisPcNode)
                return;

            tree.SelectedNode = node;
            ShowFolderMenu(tree, e.Location, path);
        };
        files.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && (CanSearch || IsSearchResults))
            {
                object? entry = files.HitTest(e.Location).Item?.Tag;
                // The results are no folder: only their entries have a menu.
                if (IsSearchResults && entry is not FileSystemInfo)
                    return;
                ShowFolderMenu(files, e.Location, (entry as DirectoryInfo)?.FullName, entry as FileInfo);
            }
        };
        tree.BeforeExpand += (_, e) =>
        {
            if (!reorderingTree && e.Node is { } node && node.FirstNode is { Tag: null } &&
                (node != tree.SelectedNode || folderLoad is null))
                e.Cancel = !TryPopulateTree(node);
        };
        tree.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Tab && (files.CanFocus || driveOverview.CanFocus))
                e.IsInputKey = true;
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Tab && (files.Focus() || driveOverview.Visible && driveOverview.CanFocus && Focus(driveOverview)))
            {
                e.SuppressKeyPress = true;
                return;
            }

            // The drives sit beside This PC at the top of the tree; Left on a collapsed one goes up to This PC, as
            // it goes up to the parent of any other folder.
            if (e.KeyData == Keys.Left && tree.SelectedNode is { IsExpanded: false } drive &&
                DriveNodes.Contains(drive))
            {
                e.Handled = e.SuppressKeyPress = true;
                tree.SelectedNode = thisPcNode;
                return;
            }

            // Left on a collapsed folder goes to its parent, as the tree does by itself, but the list there then
            // shows the folder just left selected, as going up does.
            if (e.KeyData == Keys.Left && tree.SelectedNode is { IsExpanded: false, Tag: string left, Parent: { Tag: string } up })
            {
                e.Handled = e.SuppressKeyPress = true;
                SelectNodeFrom(up, left);
                return;
            }
            // A folder opened on its own has no parent node; Left goes up from it as GoUp does.
            if (e.KeyData == Keys.Left && tree.SelectedNode is { IsExpanded: false } opened && opened == directRoot)
            {
                e.Handled = e.SuppressKeyPress = true;
                GoUp();
                return;
            }

            if (e.KeyData != Keys.F2 || tree.SelectedNode is not { Tag: string path } node ||
                node == thisPcNode || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is null)
                return;

            e.SuppressKeyPress = true;
            startingTreeRename = true;
            try
            {
                node.BeginEdit();
            }
            finally
            {
                startingTreeRename = false;
            }
        };
        tree.BeforeLabelEdit += (_, e) => e.CancelEdit = !startingTreeRename;
        tree.AfterLabelEdit += (_, e) =>
        {
            e.CancelEdit = true;
            if (e.Label is { } name && e.Node?.Tag is string path)
            {
                var entry = new DirectoryInfo(path);
                if (name != entry.Name)
                    BeginInvoke(() => RenameEntry(entry, name));
            }
        };
        files.ItemActivate += (_, _) => OpenSelectedEntry();
        // A drag with the right button lets the place it ends on offer a choice, as in Windows Explorer: the
        // desktop or an Explorer folder show their menu with "바로 가기 만들기", this list its own.
        files.ItemDrag += (_, e) =>
        {
            if (e.Button is not (MouseButtons.Left or MouseButtons.Right) ||
                e.Item is not ListViewItem { Tag: FileSystemInfo entry } item)
                return;

            string[] paths = item.Selected ? GetSelectedListPaths() : [entry.FullName];
            object? data = ShellDataObject.Create(paths);
            if (data is null)
            {
                var fileList = new DataObject();
                fileList.SetData(DataFormats.FileDrop, autoConvert: false, paths);
                data = fileList;
            }
            files.DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        };
        // Dropping files on a folder in the list moves them into it (Ctrl copies), as in Windows Explorer; after a
        // drag with the right button a menu asks what to do.
        files.AllowDrop = true;
        files.DragEnter += (_, e) => UpdateDropTarget(e);
        files.DragOver += (_, e) => UpdateDropTarget(e);
        files.DragLeave += (_, _) =>
        {
            SetDropHighlight(null);
            rightButtonDrag = false;
        };
        files.DragDrop += (_, e) =>
        {
            ListViewItem? target = dropHighlight;
            SetDropHighlight(null);
            if (target?.Tag is not DirectoryInfo folder || e.Data?.GetData(DataFormats.FileDrop) is not string[] sources)
                return;

            bool copy = (e.KeyState & ControlKey) != 0;
            bool askAfterDrop = rightButtonDrag;
            rightButtonDrag = false;
            // Run after the drag finishes, so the drag source (often this same list) is not held by the transfer.
            BeginInvoke(() =>
            {
                if (askAfterDrop)
                    ShowDropMenu(folder.FullName, sources);
                else
                    _ = TransferIntoAsync(folder.FullName, sources, copy);
            });
        };
        _ = new HangulTypeAhead(files);
        _ = new ImagePreview(files);
        files.KeyDown += (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.A) && files.Focused)
            {
                e.SuppressKeyPress = true;
                files.BeginUpdate();
                try
                {
                    foreach (ListViewItem item in files.Items)
                        item.Selected = true;
                }
                finally
                {
                    files.EndUpdate();
                }
                return;
            }

            if (e.KeyData == Keys.Back && files.Focused)
            {
                e.SuppressKeyPress = true;
                GoBack();
                return;
            }

            if (e.KeyData != Keys.F2 || files.SelectedItems.Count != 1)
                return;

            e.SuppressKeyPress = true;
            startingRename = true;
            try
            {
                files.SelectedItems[0].BeginEdit();
            }
            finally
            {
                startingRename = false;
            }
        };
        files.BeforeLabelEdit += (_, e) =>
        {
            e.CancelEdit = !startingRename;
            if (!e.CancelEdit && e.Item >= 0 && e.Item < files.Items.Count && files.Items[e.Item].Tag is FileInfo file)
                SelectNameWithoutExtension(file.Name);
        };
        files.AfterLabelEdit += FinishRename;
        tree.Nodes.Add(thisPcNode);
        LoadDrives();
    }

    // The tab header menu: the folder's items, then the app's menus (파일, 보기, 도움말) that replace the menu bar.
    // The app items are borrowed for this one showing and handed back after the menu closes.
    internal void ShowCurrentFolderMenu(Control source, Point location, IReadOnlyList<ToolStripItem> appItems)
    {
        string? path = CanSearch ? CurrentPath : null;
        borrowedItems = appItems;
        folderMenu.Items.Add(appSeparator);
        folderMenu.Items.AddRange(appItems.ToArray());
        folderMenu.Closed += ReturnBorrowedItems;
        ShowFolderMenu(source, location, path);
    }

    private void ReturnBorrowedItems(object? sender, ToolStripDropDownClosedEventArgs e)
    {
        folderMenu.Closed -= ReturnBorrowedItems;
        // Removed after the click that closed the menu has run.
        BeginInvoke(() =>
        {
            if (folderMenu.Visible)
                return;
            folderMenu.Items.Remove(appSeparator);
            foreach (ToolStripItem item in borrowedItems)
            {
                if (item.Owner == folderMenu)
                    folderMenu.Items.Remove(item);
            }
            borrowedItems = [];
        });
    }

    private async Task ShareWithSyncthingAsync(string path)
    {
        const string caption = "Syncthing 공유";
        Form? owner = FindForm();
        SyncthingShare.Setup setup;
        try
        {
            setup = await SyncthingShare.LoadAsync();
        }
        catch (Exception ex) when (IsSyncthingError(ex))
        {
            MessageBox.Show(owner, $"Syncthing에 연결할 수 없습니다.\n{ex.Message}", caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        // Added to Syncthing but shared with no other device yet: the devices are chosen in its own folder settings.
        if (setup.FindFolder(path) is { } existing)
        {
            if (MessageBox.Show(owner, $"이 폴더는 이미 Syncthing에 \"{existing}\"(으)로 등록되어 있습니다.\n{path}\n\n" +
                    "Syncthing 웹 화면을 열어 이 폴더의 속성을 바꾸시겠습니까?", caption,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                OpenSyncthingGui(setup, existing);
            return;
        }

        using var dialog = new SyncthingShareForm(path, setup.Devices, files.Font);
        if (dialog.ShowDialog(owner) != DialogResult.OK)
            return;
        try
        {
            await SyncthingShare.AddFolderAsync(setup, path, dialog.FolderLabel, dialog.SelectedDevices.ToArray());
        }
        catch (Exception ex) when (IsSyncthingError(ex))
        {
            MessageBox.Show(owner, $"Syncthing에 폴더를 등록할 수 없습니다.\n{ex.Message}", caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        SyncthingFolders.RefreshNow();
    }

    private async Task ShowSyncthingPropertiesAsync(string path)
    {
        SyncthingShare.Setup setup;
        try
        {
            setup = await SyncthingShare.LoadAsync();
        }
        catch (Exception ex) when (IsSyncthingError(ex))
        {
            MessageBox.Show(FindForm(), $"Syncthing에 연결할 수 없습니다.\n{ex.Message}", "Syncthing 속성",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        OpenSyncthingGui(setup, setup.FindFolder(path));
    }

    // Syncthing's web page cannot be opened on a folder's settings (the address carries only the language), so it opens
    // on its folder list and the notice says which folder to open there.
    private void OpenSyncthingGui(SyncthingShare.Setup setup, string? label)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(setup.Address.ToString()) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(FindForm(), $"웹 브라우저를 열 수 없습니다.\n{setup.Address}\n{ex.Message}", "Syncthing 속성",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (label is not null)
            ShowNotice($"Syncthing 웹 화면에서 \"{label}\" 폴더를 펼친 뒤 \"편집\"을 누르면 속성 창이 열립니다.");
    }

    private static bool IsSyncthingError(Exception ex) => ex is HttpRequestException or TaskCanceledException or IOException
        or UnauthorizedAccessException or System.Xml.XmlException or System.Text.Json.JsonException or InvalidOperationException;

    private void ShowFolderMenu(Control source, Point location, string? path, FileInfo? file = null)
    {
        folderMenu.Tag = path;
        bool fromList = source == files;
        foreach (ToolStripItem item in folderMenu.Items)
        {
            if (!borrowedItems.Contains(item))
                item.Available = item == newFolder || item == newTextDocument ? fromList : path is not null;
        }
        appSeparator.Available = path is not null && borrowedItems.Count > 0;
        openWith.Available = file is not null;
        // Offered on a folder, in the tree or in the list, that is a git working tree's root. In the list, sync takes
        // every selected folder that is one when the clicked row is among the selected; commit only the clicked one.
        // A tree folder that is not one offers sync for its child folders that are, if it has any.
        bool clickedRepository = path is not null && GitSync.IsRepositoryRoot(path);
        string[] toSync = (fromList && path is not null &&
                GetSelectedListEntries().OfType<DirectoryInfo>().Select(folder => folder.FullName).ToArray() is { Length: > 1 } folders &&
                folders.Contains(path, StringComparer.OrdinalIgnoreCase)
                ? folders
                : !fromList && path is not null && !clickedRepository ? ChildFolders(path)
                : path is not null ? [path] : [])
            .Where(GitSync.IsRepositoryRoot)
            .Select(Path.TrimEndingDirectorySeparator)
            .Where(repository => !busyRepositories.Contains(repository))
            .ToArray();
        gitSync.Tag = toSync;
        gitSync.Text = toSync.Length > 1 ? $"sync ({toSync.Length:N0}개)"
            : toSync.Length == 1 && !fromList && !clickedRepository ? $"sync ({RepositoryName(toSync[0])})" : "sync";
        gitSync.Enabled = toSync.Length > 0;
        gitCommit.Available = clickedRepository;
        gitCommit.Enabled = clickedRepository && !busyRepositories.Contains(Path.TrimEndingDirectorySeparator(path!));
        gitMenu.Available = clickedRepository || toSync.Length > 0;
        gitMenu.Enabled = true;
        // Offered on a tree folder while Syncthing runs: Share for a folder that neither it nor a folder above it is
        // shared, Properties for a shared folder itself.
        bool syncthingFolder = !fromList && path is not null && SyncthingShare.IsRunning;
        bool shared = path is not null && SyncthingFolders.Contains(path);
        syncthingShare.Available = syncthingFolder && !SyncthingFolders.ContainsOrIsInside(path!);
        syncthingProperties.Available = syncthingFolder && shared;
        // Compress takes the selected rows when the clicked row is one of them, else just the clicked row.
        string? clicked = fromList ? file?.FullName ?? path : null;
        string[] toCompress = clicked is null ? []
            : GetSelectedListPaths() is { Length: > 0 } selected && selected.Contains(clicked, StringComparer.OrdinalIgnoreCase)
                ? selected
                : [clicked];
        compressTo.Tag = toCompress;
        compressTo.Available = toCompress.Length > 0;
        // Pin to Start (or Unpin, once pinned) comes from the shell, which offers it for programs and shortcuts;
        // its own label is shown.
        var pin = file is null ? null : ShellContextMenu.FindVerb(file.FullName, "PinToStartScreen", "UnpinFromStartScreen");
        pinToStart.Available = pin is not null;
        pinToStart.Tag = pin is { } found ? (file!.FullName, found.Verb) : null;
        if (pin is { } shown)
            pinToStart.Text = shown.Label;
        extractAll.Tag = file?.FullName;
        extractAll.Available = file is not null && Archives.CanExtract(file.FullName);
        mountImage.Tag = file?.FullName;
        mountImage.Available = file is not null && VirtualDisk.IsDiskImage(file.FullName);
        // Eject is offered on the root of a drive mounted from a disk image.
        ejectDrive.Tag = path;
        ejectDrive.Available = file is null && path is not null && VirtualDisk.IsDriveRoot(path) &&
            VirtualDisk.FindImageFile(path) is not null;
        string? itemPath = file?.FullName ?? path;
        properties.Tag = copyAsPath.Tag = itemPath;
        properties.Available = copyAsPath.Available = itemPath is not null;
        // In the search results, each entry's menu leads to the folder it is in; elsewhere a symbolic link, of a
        // file or a folder, leads to the folder of what it points to, as a shortcut's does in Windows Explorer.
        FileSystemInfo? clickedEntry = !fromList ? null : file is not null ? file : path is null ? null : new DirectoryInfo(path);
        string? located = fromList && IsSearchResults ? file?.FullName ?? path
            : clickedEntry is not null && ShellIcons.IsSymbolicLink(clickedEntry) ? LinkTargetPath(clickedEntry) : null;
        openFileLocation.Tag = located;
        openFileLocation.Available = located is not null;
        if (fromList && IsSearchResults)
            newFolder.Available = newTextDocument.Available = false;
        newFolderSeparator.Available = fromList && !IsSearchResults && (path is not null || file is not null);
        PopulateOpenWith(file);
        if (path is not null)
            toggleFavorite.Text = favorites.Contains(Path.TrimEndingDirectorySeparator(path))
                ? "즐겨 찾기에서 제거" : "즐겨 찾기에 추가";
        MenuLayout.ApplyDpi(folderMenu, files.Font, dpi);
        MenuLayout.ShowAt(folderMenu, source.PointToScreen(location), dpi);
    }

    // Where a link ends, after any links it points to; null when that cannot be read.
    private static string? LinkTargetPath(FileSystemInfo link)
    {
        try
        {
            return link.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void CreateEntry(bool textDocument)
    {
        if (!CanSearch || CurrentPath is not { } parentPath || FindForm() is not { } owner)
            return;

        using var dialog = new NewEntryForm(parentPath, files.Font, textDocument);
        if (dialog.ShowDialog(owner) == DialogResult.OK && dialog.CreatedPath is { } createdPath)
            RefreshFolder(createdPath, expandParent: !textDocument);
    }

    private void PopulateOpenWith(FileInfo? file)
    {
        while (openWith.DropDownItems.Count > 0)
            openWith.DropDownItems[0].Dispose();
        if (file is null)
            return;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in ShellOpenWith.GetRecommended(file.Extension))
        {
            if (!names.Add(app.Name))
            {
                app.Dispose();
                continue;
            }
            var item = new ToolStripMenuItem(app.Name.Replace("&", "&&"));
            item.Click += (_, _) => OpenWith(() => app.Open(file.FullName));
            item.Disposed += (_, _) => app.Dispose();
            openWith.DropDownItems.Add(item);
        }

        // Solution and project files usually open in Visual Studio only, but are often edited as plain text.
        bool notepadListed = names.Contains("Notepad") || names.Contains("메모장");
        if (!notepadListed && openWith.DropDownItems.Count > 0 && NotepadExtensions.Contains(file.Extension))
        {
            openWith.DropDownItems.Add(CreateNotepadItem("Notepad", file));
            notepadListed = true;
        }

        bool hadRecommended = openWith.DropDownItems.Count > 0;
        // uNote, the text editor, is offered for every file once it is in the Start menu.
        if (!names.Contains(UNote) && StartMenuApp.Find(UNote) is { } uNote)
        {
            var item = new ToolStripMenuItem(UNote);
            item.Click += (_, _) => OpenWith(() => uNote.Open(file.FullName));
            openWith.DropDownItems.Add(item);
        }

        if (!hadRecommended)
        {
            var chooser = new ToolStripMenuItem("Choose another app");
            chooser.Click += (_, _) => OpenWith(() => ShellOpenWith.ChooseApp(file.FullName, FindForm()?.Handle ?? Handle));
            openWith.DropDownItems.Insert(0, chooser);
            if (!notepadListed)
                openWith.DropDownItems.Add(CreateNotepadItem("메모장", file));
        }
    }

    private const string UNote = StartMenuApp.UNote;

    private static readonly HashSet<string> NotepadExtensions = new([".sln", ".csproj", ".vcxproj"], StringComparer.OrdinalIgnoreCase);

    private ToolStripMenuItem CreateNotepadItem(string text, FileInfo file)
    {
        var notepad = new ToolStripMenuItem(text);
        notepad.Click += (_, _) => OpenWith(() =>
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
            start.ArgumentList.Add(file.FullName);
            using var process = Process.Start(start);
        });
        return notepad;
    }

    private void OpenWith(Action open)
    {
        try
        {
            open();
        }
        catch (Exception ex) when (ex is COMException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), ex.Message, "Open with", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenInWindowsExplorer(string path)
    {
        try
        {
            string windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var startInfo = new ProcessStartInfo(Path.Combine(windowsDirectory, "explorer.exe"));
            startInfo.ArgumentList.Add(path);
            using var process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Status = $"윈도우 탐색기로 열 수 없습니다. {ex.Message}";
            FolderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Opens a Windows Explorer window on the file's folder with the file selected.
    private void SelectInWindowsExplorer(string path)
    {
        try
        {
            string windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var startInfo = new ProcessStartInfo(Path.Combine(windowsDirectory, "explorer.exe"))
            {
                Arguments = $"/select,\"{path}\""
            };
            using var process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Status = $"윈도우 탐색기로 열 수 없습니다. {ex.Message}";
            FolderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static void StartTerminal(string path)
    {
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");
        string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string title = folderName.Length > 0 ? folderName : path;
        // Keep folder names out of Terminal's command parser, where semicolons separate commands.
        var terminal = new ProcessStartInfo(alias) { WorkingDirectory = path };
        terminal.ArgumentList.Add("-d");
        terminal.ArgumentList.Add(".");
        terminal.ArgumentList.Add("--title");
        terminal.ArgumentList.Add(title.Replace(";", @"\;"));
        // Stop the shell (cmd sets its own title) from replacing the tab title.
        terminal.ArgumentList.Add("--suppressApplicationTitle");
        try
        {
            using var process = Process.Start(terminal);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var fallback = new ProcessStartInfo(powershell) { WorkingDirectory = path };
            fallback.ArgumentList.Add("-NoExit");
            fallback.ArgumentList.Add("-Command");
            fallback.ArgumentList.Add($"$Host.UI.RawUI.WindowTitle = '{title.Replace("'", "''")}'");
            using var process = Process.Start(fallback);
        }
    }

    // Several repositories are synced together; the status bar counts them as they finish, then tells the
    // outcome, and a window lists the ones that failed with why.
    private async Task SyncRepositoriesAsync(string[] repositories)
    {
        if (repositories.Length == 1)
        {
            await SyncRepositoryAsync(repositories[0]);
            return;
        }

        repositories = repositories.Where(busyRepositories.Add).ToArray();
        if (repositories.Length == 0)
            return;

        int finished = 0;
        ShowNotice($"git sync 중… 0/{repositories.Length:N0}");
        var failures = new List<string>();
        try
        {
            await Task.WhenAll(repositories.Select(async repository =>
            {
                var (succeeded, message) = await GitSync.RunAsync(repository);
                if (!succeeded)
                    failures.Add($"{RepositoryName(repository)}: {message}");
                ShowNotice($"git sync 중… {++finished:N0}/{repositories.Length:N0}");
            }));
        }
        finally
        {
            foreach (string repository in repositories)
                busyRepositories.Remove(repository);
        }

        int succeededCount = repositories.Length - failures.Count;
        ShowNotice(failures.Count == 0 ? $"git sync 완료: 저장소 {repositories.Length:N0}개"
            : $"git sync: 저장소 {repositories.Length:N0}개 중 {succeededCount:N0}개 완료, {failures.Count:N0}개 실패");
        if (failures.Count > 0 && !IsDisposed)
            MessageBox.Show(FindForm(), string.Join(Environment.NewLine, failures.Order(StringComparer.CurrentCultureIgnoreCase)),
                "git sync 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static string RepositoryName(string repository) =>
        Path.GetFileName(repository) is { Length: > 0 } name ? name : repository;

    // A folder's direct child folders, or none when it cannot be read.
    private static string[] ChildFolders(string folder)
    {
        try
        {
            return Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        {
            return [];
        }
    }

    // Pulls and pushes off the UI thread; the outcome stays in the status bar.
    private async Task SyncRepositoryAsync(string path)
    {
        string repository = Path.TrimEndingDirectorySeparator(path);
        if (!busyRepositories.Add(repository))
            return;

        string name = Path.GetFileName(repository) is { Length: > 0 } folderName ? folderName : repository;
        ShowNotice($"git sync 중… {name}");
        try
        {
            var (_, message) = await GitSync.RunAsync(repository);
            ShowNotice($"{name}: {message}");
        }
        finally
        {
            busyRepositories.Remove(repository);
        }
    }

    // Lists the changes, asks for a message, then stages everything and commits it off the UI thread.
    private async Task CommitRepositoryAsync(string path)
    {
        string repository = Path.TrimEndingDirectorySeparator(path);
        if (!busyRepositories.Add(repository))
            return;

        string name = Path.GetFileName(repository) is { Length: > 0 } folderName ? folderName : repository;
        try
        {
            var (changes, error) = await GitSync.StatusAsync(repository);
            if (changes is null)
            {
                ShowNotice($"{name}: {error}");
                return;
            }
            if (changes.Length == 0)
            {
                ShowNotice($"{name}: 커밋할 변경 사항이 없습니다.");
                return;
            }
            if (IsDisposed)
                return;

            string message;
            GitChange[] selected;
            using (var dialog = new GitCommitForm(repository, name, changes, files.Font))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;
                message = dialog.CommitMessage;
                selected = dialog.SelectedChanges;
            }

            ShowNotice($"git commit 중… {name}");
            var (_, result) = await GitSync.CommitAsync(repository, message, selected);
            ShowNotice($"{name}: {result}");
        }
        finally
        {
            busyRepositories.Remove(repository);
        }
    }

    internal void ShowNotice(string text)
    {
        if (IsDisposed)
            return;
        notice = text;
        FolderProgressChanged?.Invoke();
    }

    private void OpenInTerminal(string path)
    {
        try
        {
            StartTerminal(path);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Status = $"터미널을 열 수 없습니다. {ex.Message}";
            FolderProgressChanged?.Invoke();
        }
    }

    internal void ApplyDpi(int newDpi, int points, Font explorerFont)
    {
        dpi = newDpi;
        fontSize = points;
        tree.Font = files.Font = explorerFont;
        split.Panel1.Padding = new Padding(Px(8), Px(8), Px(4), Px(8));
        split.Panel2.Padding = new Padding(Px(8), Px(8), Px(8), 0);
        tree.Indent = Px(20);
        ApplySplitter();
        ApplyEntryIcons();
        if (ListLayout == ListLayout.Thumbnails)
            ApplyLayout(ListLayout.Thumbnails);
        else
            ResetThumbnails();
        PositionEmptyFolderMessage();
        driveOverview.ApplyDpi(dpi);
        MenuLayout.ApplyDpi(folderMenu, explorerFont, dpi);
        ApplyColumnWidths();
        if (locationColumn is not null)
            locationColumn.Width = ColumnWidth(320);
        ListViewSortHeader.Set(files, files.ListViewItemSorter is null ? null : entrySorter.Sort);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelFolderLoad();
            CancelThumbnails();
            mediaTimer.Dispose();
            CancelContentSearch();
            contentTimer.Dispose();
            CutMarks.Changed -= OnCutMarksChanged;
            SyncthingFolders.Changed -= UpdateFolderIcons;
            GitFolders.Changed -= UpdateFolderIcons;
        }
        base.Dispose(disposing);
        if (disposing)
        {
            folderMenu.Dispose();
            columnMenu.Dispose();
            entryImages?.Dispose();
            thumbnailImages?.Dispose();
        }
    }

    private void ApplyEntryIcons()
    {
        int iconSize = Px(16);
        Font font = files.Font;
        double fontHeight = fontSize * dpi / 72.0 * font.FontFamily.GetLineSpacing(font.Style)
            / font.FontFamily.GetEmHeight(font.Style);
        int rowHeight = Math.Max(Px(26), (int)Math.Ceiling(fontHeight) + Px(8));
        Size imageSize = new(iconSize, rowHeight);
        if (entryImages?.ImageSize == imageSize)
            return;

        var images = new ImageList
        {
            ColorDepth = ColorDepth.Depth32Bit,
            ImageSize = imageSize
        };
        // Create the native list so it copies each temporary bitmap as it is added.
        _ = images.Handle;
        // Every folder icon is there for the tree, whose nodes can change their badges at any time.
        foreach (string key in new[] { FolderImageKey, "folder:git", "folder:shared", "folder:git:shared" })
        {
            using Bitmap? folder = LoadKeyIcon(key, iconSize);
            AddPaddedIcon(images, key, folder);
        }
        AddFileTypeIcons(images, files.Items.Cast<ListViewItem>());
        tree.ImageList = images;
        tree.ItemHeight = rowHeight;
        files.SmallImageList = images;
        entryImages?.Dispose();
        entryImages = images;
    }

    // Programs carry their own icon in their resources, and a shortcut shows its target's icon with the shortcut
    // arrow, as does a file's symbolic link, so each of these gets its own icon; other files share the icon of
    // their file type.
    private const string OwnIconKeyPrefix = "path:";

    private static string IconKey(FileInfo file) =>
        file.Extension.ToLowerInvariant() is ".exe" or ".lnk" || ShellIcons.IsSymbolicLink(file)
            ? OwnIconKeyPrefix + file.FullName
            : "file" + file.Extension;

    private void AddFileTypeIcons(ImageList images, IEnumerable<ListViewItem> items)
    {
        foreach (string key in items.Select(item => item.ImageKey).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (images.Images.ContainsKey(key))
                continue;

            using Bitmap? icon = LoadListIcon(key, images.ImageSize.Width);
            AddPaddedIcon(images, key, icon);
        }
    }

    // A program's own icon means opening the program, which can take a while the first time (an antivirus
    // scanning it, a cold disk, a shortcut's target on a network share), so the list shows the generic icon of the
    // file's type and the own icon follows.
    private Bitmap? LoadListIcon(string key, int size)
    {
        if (!key.StartsWith(OwnIconKeyPrefix, StringComparison.Ordinal))
            return LoadKeyIcon(key, size);

        // Read once per tab; a list made later (another DPI, the previews' list) draws from the same index.
        string typeName = "file" + Path.GetExtension(key);
        if (ownIconIndexes.TryGetValue(key, out int known))
            return ShellIcons.LoadIndex(known, size) ?? ShellIcons.LoadFileType(typeName, size);
        QueueOwnIcon(key);
        return ShellIcons.LoadFileType(typeName, size);
    }

    // Repaints just the icons of the rows drawn with the key, without erasing, so the rest of the list does not
    // flicker as program icons arrive one by one.
    private void RedrawIcons(string key)
    {
        if (!files.IsHandleCreated || !files.Visible)
            return;

        Rectangle client = files.ClientRectangle;
        foreach (ListViewItem row in files.Items)
        {
            if (!string.Equals(row.ImageKey, key, StringComparison.OrdinalIgnoreCase))
                continue;
            Rectangle icon = files.GetItemRect(row.Index, ItemBoundsPortion.Icon);
            if (!icon.IntersectsWith(client))
                continue;
            var bounds = new NativeRect { Left = icon.Left, Top = icon.Top, Right = icon.Right, Bottom = icon.Bottom };
            InvalidateRect(files.Handle, ref bounds, false);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint window, ref NativeRect bounds, [MarshalAs(UnmanagedType.Bool)] bool erase);

    private readonly Queue<string> ownIconQueue = new();
    private readonly Dictionary<string, int> ownIconIndexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> queuedOwnIcons = new(StringComparer.OrdinalIgnoreCase);
    private bool loadingOwnIcons;

    private void QueueOwnIcon(string key)
    {
        if (!queuedOwnIcons.Add(key))
            return;
        ownIconQueue.Enqueue(key);
        if (!loadingOwnIcons)
            _ = LoadOwnIconsAsync();
    }

    // One program at a time, its file read off the UI thread; each icon replaces the placeholder under the same key in the
    // lists that hold it, so the rows need no change.
    private async Task LoadOwnIconsAsync()
    {
        loadingOwnIcons = true;
        try
        {
            while (ownIconQueue.TryDequeue(out string? key))
            {
                string program = key[OwnIconKeyPrefix.Length..];
                int iconIndex = await Task.Run(() => ShellIcons.FindFileIconIndex(program));
                if (Disposing || IsDisposed)
                    return;

                queuedOwnIcons.Remove(key);
                ownIconIndexes[key] = iconIndex;
                bool replaced = false;
                // The image list in use now, which may have been made while the file was read (another DPI,
                // another folder's previews).
                if (entryImages is { } small && small.Images.IndexOfKey(key) is var index and >= 0 &&
                    ShellIcons.LoadIndex(iconIndex, small.ImageSize.Width) is { } smallIcon)
                {
                    using (smallIcon)
                    using (Bitmap padded = CreatePaddedIcon(small.ImageSize, smallIcon))
                        small.Images[index] = padded;
                    replaced = true;
                }
                if (thumbnailImages is { } large && large.Images.IndexOfKey(key) is var largeIndex and >= 0 &&
                    ShellIcons.LoadIndex(iconIndex, large.ImageSize.Width) is { } largeIcon)
                {
                    using (largeIcon)
                    using (Bitmap scaled = CreateLargeIcon(large.ImageSize.Width, largeIcon))
                        large.Images[largeIndex] = scaled;
                    replaced = true;
                }
                if (replaced)
                    RedrawIcons(key);
            }
        }
        finally
        {
            loadingOwnIcons = false;
        }
    }

    // A preview's key names its file and its write time, so an edited image gets a new preview; elsewhere
    // than the thumbnail list it stands for the file's type icon.
    private const string ThumbnailKeyPrefix = "thumb:";

    private static string ThumbnailKey(FileInfo file) =>
        $"{ThumbnailKeyPrefix}{file.LastWriteTimeUtc.Ticks}|{file.FullName}";

    private static string TypeKey(FileSystemInfo entry) =>
        entry is FileInfo file ? IconKey(file) : FolderKey(entry.FullName, ShellIcons.IsSymbolicLink(entry));

    private static string FolderKey(string path, bool link = false) =>
        FolderImageKey + (GitFolders.Contains(path) ? ":git" : "") + (SyncthingFolders.Contains(path) ? ":shared" : "")
            + (link ? ":link" : "");

    private static void SetNodeIcon(TreeNode node, string path)
    {
        string key = FolderKey(path);
        if ((node.ImageKey.Length == 0 ? FolderImageKey : node.ImageKey) != key)
            node.ImageKey = node.SelectedImageKey = key;
    }

    // Only the nodes and rows whose icon differs are touched.
    private void UpdateFolderIcons()
    {
        foreach (TreeNode node in EnumerateTreeNodes())
        {
            if (node.Tag is string path && node != thisPcNode)
                SetNodeIcon(node, path);
        }

        var changed = new List<ListViewItem>();
        foreach (ListViewItem row in folderRows)
        {
            if (row.Tag is DirectoryInfo folder && TypeKey(folder) is var key && row.ImageKey != key)
            {
                row.ImageKey = key;
                changed.Add(row);
            }
        }
        AddLargeIcons(changed);
    }

    private static Bitmap? LoadKeyIcon(string key, int size)
    {
        if (key == FolderImageKey)
            return ShellIcons.LoadFolder(size);
        if (key.StartsWith(FolderKeyPrefix, StringComparison.Ordinal))
            return FolderIcons.Load(size, key.Contains(":git"), key.Contains(":shared"), key.Contains(":link"));
        if (key.StartsWith(ThumbnailKeyPrefix, StringComparison.Ordinal))
            key = "file" + Path.GetExtension(key);
        return key.StartsWith(OwnIconKeyPrefix, StringComparison.Ordinal)
            ? ShellIcons.LoadFile(key[OwnIconKeyPrefix.Length..], size)
            : ShellIcons.LoadFileType(key, size);
    }

    internal int[] ColumnOrder => files.Columns.Cast<ColumnHeader>().Select(column => column.DisplayIndex).ToArray();

    // Takes an order from ColumnOrder; one that is not an arrangement of this list's columns is ignored.
    internal void ApplyColumnOrder(int[] order)
    {
        int count = files.Columns.Count;
        // An order saved before the list had its later columns puts them after the others.
        if (order.Length < count && order.All(position => position < order.Length))
            order = [.. order, .. Enumerable.Range(order.Length, count - order.Length)];
        if (order.Length != count || order.OrderBy(position => position).Where((position, index) => position != index).Any())
            return;

        // Setting one column's position shifts the others, so place the columns from the first position on.
        for (int position = 0; position < count; position++)
            files.Columns[Array.IndexOf(order, position)].DisplayIndex = position;
    }

    internal ListLayout ListLayout => files.View == View.LargeIcon ? ListLayout.Thumbnails : ListLayout.Details;

    // The layout chosen for this folder stays with it; otherwise a folder holding only images shows previews.
    internal void SetLayout(ListLayout layout)
    {
        if (!CanSearch || CurrentPath is not { } path)
            return;
        folderLayouts[Path.TrimEndingDirectorySeparator(path)] = layout;
        ApplyLayout(layout);
    }

    private ListLayout? ChosenLayout(string path) =>
        folderLayouts.TryGetValue(Path.TrimEndingDirectorySeparator(path), out ListLayout layout) ? layout : null;

    private bool HoldsOnlyImages() =>
        folderRows.Count > 0 && folderRows.All(row => row.Tag is FileInfo file && ShellThumbnails.IsImage(file));

    private void ApplyLayout(ListLayout layout)
    {
        if (layout == ListLayout.Details)
        {
            CancelThumbnails();
            files.View = View.Details;
            ListViewSortHeader.Set(files, files.ListViewItemSorter is null ? null : entrySorter.Sort);
            return;
        }

        EnsureThumbnailImages();
        files.View = View.LargeIcon;
        _ = LoadThumbnailsAsync();
    }

    // Extra large icons are 256 pixels at 100%. A WinForms image list holds at most 256 × 256 images.
    private int ThumbnailSize => Math.Min(256, Px(256));

    private void EnsureThumbnailImages()
    {
        int size = ThumbnailSize;
        if (thumbnailImages is { } existing && existing.ImageSize.Width == size && thumbnailFolder == CurrentPath)
            return;

        ResetThumbnails();
        var images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(size, size) };
        // Create the native list so it copies each temporary bitmap as it is added.
        _ = images.Handle;
        thumbnailImages = images;
        thumbnailFolder = CurrentPath;
        AddLargeIcons(folderRows);
        files.LargeImageList = images;
    }

    // Drops the previews; rows that showed one go back to their type icon.
    private void ResetThumbnails()
    {
        CancelThumbnails();
        if (thumbnailImages is null)
            return;

        foreach (ListViewItem row in folderRows)
        {
            if (row.Tag is FileSystemInfo entry && row.ImageKey.StartsWith(ThumbnailKeyPrefix, StringComparison.Ordinal))
                row.ImageKey = TypeKey(entry);
        }
        if (files.View == View.LargeIcon)
            files.View = View.Details;
        files.LargeImageList = null;
        thumbnailImages.Dispose();
        thumbnailImages = null;
        thumbnailFolder = null;
        loadedThumbnails.Clear();
    }

    private void AddLargeIcons(IEnumerable<ListViewItem> rows)
    {
        if (thumbnailImages is not { } images)
            return;

        int size = images.ImageSize.Width;
        foreach (string key in rows.Select(row => row.ImageKey).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (images.Images.ContainsKey(key))
                continue;

            using Bitmap? icon = LoadListIcon(key, size);
            using Bitmap bitmap = CreateLargeIcon(size, icon);
            images.Images.Add(key, bitmap);
        }
    }

    private static Bitmap CreateLargeIcon(int size, Bitmap? icon)
    {
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        if (icon is not null)
            graphics.DrawImage(icon, new Rectangle(0, 0, size, size));
        else
            graphics.DrawIcon(SystemIcons.Application, new Rectangle(0, 0, size, size));
        return bitmap;
    }

    private void CancelThumbnails()
    {
        CancellationTokenSource? previous = thumbnailLoad;
        thumbnailLoad = null;
        previous?.Cancel();
    }

    // Previews load one at a time off the UI thread, in the list's order, so the first rows fill in first.
    private async Task LoadThumbnailsAsync()
    {
        CancelThumbnails();
        if (thumbnailImages is not { } images)
            return;

        using var load = new CancellationTokenSource();
        thumbnailLoad = load;
        CancellationToken token = load.Token;
        int size = images.ImageSize.Width;
        var rows = files.Items.Cast<ListViewItem>().Concat(folderRows).Distinct().ToList();
        try
        {
            foreach (ListViewItem row in rows)
            {
                if (row.Tag is not FileInfo file || !ShellThumbnails.IsImage(file))
                    continue;

                string key = ThumbnailKey(file);
                if (!loadedThumbnails.Contains(key))
                {
                    string path = file.FullName;
                    Bitmap? preview = await Task.Run(() => ShellThumbnails.Load(path, size), token);
                    using (preview)
                    {
                        if (token.IsCancellationRequested || thumbnailImages != images)
                            return;
                        if (preview is null)
                            continue;
                        images.Images.Add(key, preview);
                    }
                    loadedThumbnails.Add(key);
                }
                // The details layout draws the type icon under the same key.
                if (entryImages is { } small && !small.Images.ContainsKey(key))
                {
                    using Bitmap? icon = LoadKeyIcon(key, small.ImageSize.Width);
                    AddPaddedIcon(small, key, icon);
                }
                row.ImageKey = key;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            load.Cancel();
            if (thumbnailLoad == load)
                thumbnailLoad = null;
        }
    }

    // The icon is already at the image width; it is only centred vertically in the taller row.
    private static void AddPaddedIcon(ImageList images, string key, Bitmap? icon)
    {
        using Bitmap bitmap = CreatePaddedIcon(images.ImageSize, icon);
        images.Images.Add(key, bitmap);
    }

    // The icon centred vertically in a row-high image.
    private static Bitmap CreatePaddedIcon(Size size, Bitmap? icon)
    {
        var bitmap = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        int top = (size.Height - size.Width) / 2;
        if (icon is not null)
            graphics.DrawImage(icon, new Rectangle(0, top, size.Width, size.Width));
        else
            graphics.DrawIcon(SystemIcons.Application, new Rectangle(0, top, size.Width, size.Width));
        return bitmap;
    }

    internal void GoUp()
    {
        if (!CanSearch || tree.SelectedNode is not { } node)
            return;
        // A folder opened on its own (directRoot) has no parent node, but going up shows its parent folder, not
        // This PC: the parent's node under its drive, or, when the drive's nodes cannot reach it (a hidden folder
        // on the way), a node of its own in the folder's place.
        if (node.Parent is null && node == directRoot && CurrentPath is { } path &&
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } parent)
        {
            if (FindExistingNode(parent, out bool listed) is { } parentNode && listed)
            {
                SelectNodeFrom(parentNode, path);
                return;
            }
            TreeNode replacement = CreateNode(parent, parent);
            tree.Nodes.Insert(node.Index, replacement);
            directRoot = replacement;
            SelectNodeFrom(replacement, path);
            node.Remove();
            return;
        }
        SelectNodeFrom(node.Parent ?? thisPcNode, CurrentPath);
    }

    // The selection passed to the next folder shown through the tree's AfterSelect.
    private FileSelection? pendingSelection;

    // Shows a folder; when it holds the folder just left (going up or back to a parent), that folder is the
    // selected row, as in Windows Explorer.
    private void SelectNodeFrom(TreeNode node, string? previousPath)
    {
        FileSelection? selection = node.Tag is string path ? SelectionOfChild(path, previousPath) : null;
        if (tree.SelectedNode == node)
        {
            ShowLocation(node, selection);
            return;
        }

        pendingSelection = selection;
        try
        {
            tree.SelectedNode = node;
        }
        finally
        {
            pendingSelection = null;
        }
    }

    private static FileSelection? SelectionOfChild(string folder, string? previousPath)
    {
        if (previousPath is null || !Path.IsPathFullyQualified(folder))
            return null;

        string parent = Path.TrimEndingDirectorySeparator(folder);
        string previous = Path.TrimEndingDirectorySeparator(previousPath);
        string prefix = parent + Path.DirectorySeparatorChar;
        if (parent.EndsWith(Path.DirectorySeparatorChar))
            prefix = parent;
        if (!previous.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || previous.Length <= prefix.Length)
            return null;

        string childName = previous[prefix.Length..].Split(Path.DirectorySeparatorChar)[0];
        string child = Path.Combine(parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar, childName);
        return new FileSelection([child], child);
    }

    // Shows a folder anywhere on disk in this tab, as a new tab would open it. False when it could not be reached.
    internal bool NavigateTo(string path)
    {
        RestoreTreeState(new TreeState(path, [path], DirectRoot: path));
        return string.Equals(CurrentPath?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    // Size, dates and type are secondary details, drawn in grey as in Windows Explorer. One cell per EntryColumn.
    private static ListViewItem CreateRow(FileSystemInfo entry, FileInfo? file)
    {
        var row = new ListViewItem(
            [entry.Name, file is null ? "" : FormatFileSize(file.Length), entry.LastWriteTime.ToString("g"),
                ShellIcons.TypeName(entry), entry.CreationTime.ToString("g")],
            TypeKey(entry))
        {
            Tag = entry,
            UseItemStyleForSubItems = false
        };
        SetSecondaryColors(row);
        if (IsEncrypted(entry))
            row.ForeColor = ExplorerColors.EncryptedText;
        return row;
    }

    private static bool IsEncrypted(FileSystemInfo entry)
    {
        try
        {
            return entry.Attributes.HasFlag(FileAttributes.Encrypted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal bool CanGoBack => historyCurrent?.Previous is not null;

    internal bool CanGoForward => historyCurrent?.Next is not null;

    internal void GoBack() => MoveInHistory(historyCurrent?.Previous);

    internal void GoForward() => MoveInHistory(historyCurrent?.Next);

    // Visiting a new folder drops the forward entries, like a browser.
    private void RecordHistory(string path)
    {
        if (movingInHistory)
            return;
        if (historyCurrent is not null && string.Equals(historyCurrent.Value, path, StringComparison.OrdinalIgnoreCase))
            return;

        while (historyCurrent?.Next is { } forward)
            history.Remove(forward);
        historyCurrent = history.AddLast(path);
        if (history.Count > MaxHistory)
            history.RemoveFirst();
    }

    private void MoveInHistory(LinkedListNode<string>? target)
    {
        if (target is null)
            return;

        historyCurrent = target;
        // A deleted folder resolves to its closest existing parent.
        if (FindExistingNode(target.Value, out _) is not { } node)
            return;

        // Keep the entries on both sides when the shown folder differs from the entry (a deleted folder).
        movingInHistory = true;
        try
        {
            SelectNodeFrom(node, CurrentPath);
        }
        finally
        {
            movingInHistory = false;
        }
        node.EnsureVisible();
    }

    internal void RefreshFolder(string? selectPath = null, bool expandParent = false)
    {
        if (tree.SelectedNode is not { } node || node == thisPcNode)
        {
            LoadDrives();
            if (tree.SelectedNode == thisPcNode)
                ShowLocation(thisPcNode);
            else
                tree.SelectedNode = thisPcNode;
        }
        else
        {
            ShowLocation(node, selectPath is null ? null : new FileSelection([selectPath], selectPath, ExpandParent: expandParent));
        }
    }

    // After a folder is deleted: if the tree selection is on it (or inside it), move to the sibling above,
    // else the sibling below, else the parent; then drop the folder's node and refresh.
    // After a delete in this list: drop the deleted rows in place instead of reloading the folder, so the list
    // keeps its scroll position, the rows below move up, and the row now at the first deleted row's place is
    // selected, as in Windows Explorer.
    internal void RemoveListEntries(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
            return;

        var removed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        bool IsRemoved(ListViewItem row) => row.Tag is FileSystemInfo entry && removed.Contains(entry.FullName);
        int firstRemoved = -1;
        files.BeginUpdate();
        try
        {
            for (int index = files.Items.Count - 1; index >= 0; index--)
            {
                if (!IsRemoved(files.Items[index]))
                    continue;
                files.Items.RemoveAt(index);
                firstRemoved = index;
            }
            folderRows.RemoveAll(IsRemoved);
            files.SelectedIndices.Clear();
            if (firstRemoved >= 0 && files.Items.Count > 0)
            {
                ListViewItem next = files.Items[Math.Min(firstRemoved, files.Items.Count - 1)];
                next.Selected = true;
                next.Focused = true;
            }
        }
        finally
        {
            files.EndUpdate();
        }

        // Deleted folders leave the tree too; the folder shown here is their parent, so it stays selected.
        foreach (string path in removed)
        {
            if (FindLoadedNode(path) is { } node && node != tree.SelectedNode)
            {
                if (node == directRoot)
                    directRoot = null;
                node.Remove();
            }
        }

        int folderCount = folderRows.Count(row => row.Tag is DirectoryInfo);
        Status = $"파일 {folderRows.Count - folderCount:N0}개  |  폴더 {folderCount:N0}개";
        emptyFolder.Text = EmptyFolderText;
        emptyFolder.Visible = folderRows.Count == 0;
        PositionEmptyFolderMessage();
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void RemoveDeletedFolder(string path)
    {
        // A tab opened directly on a folder inside the removed one has no node for it: its own top node goes.
        TreeNode? node = FindLoadedNode(path) ?? OutermostSelectedNodeInside(path);
        if (node is null)
        {
            if (string.Equals(CurrentPath, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
                RefreshCurrentView();
            return;
        }

        TreeNode? parent = node.Parent;
        bool selectionInside = false;
        for (TreeNode? current = tree.SelectedNode; current is not null; current = current.Parent)
        {
            if (current == node)
            {
                selectionInside = true;
                break;
            }
        }

        if (selectionInside)
        {
            tree.SelectedNode = node.PrevNode ?? node.NextNode ?? parent ?? thisPcNode;
            if (node == directRoot)
                directRoot = null;
            node.Remove();
            RefreshCurrentView();
            return;
        }

        if (node == directRoot)
            directRoot = null;
        node.Remove();
        if (tree.SelectedNode == parent)
            RefreshCurrentView();
    }

    // The node nearest the root, on the way to the selected one, whose folder is the given one or inside it.
    private TreeNode? OutermostSelectedNodeInside(string folder)
    {
        string prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        TreeNode? outermost = null;
        for (TreeNode? current = tree.SelectedNode; current is not null; current = current.Parent)
        {
            if (current.Tag is string path && (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                outermost = current;
        }
        return outermost;
    }

    // Finds a node only among those already loaded, without populating the tree on the way.
    private TreeNode? FindLoadedNode(string path)
    {
        IEnumerable<TreeNode> Walk(TreeNodeCollection nodes)
        {
            foreach (TreeNode child in nodes)
            {
                yield return child;
                foreach (TreeNode descendant in Walk(child.Nodes))
                    yield return descendant;
            }
        }

        string target = Path.TrimEndingDirectorySeparator(path);
        return Walk(tree.Nodes).FirstOrDefault(candidate => candidate != thisPcNode && candidate.Tag is string nodePath &&
            string.Equals(Path.TrimEndingDirectorySeparator(nodePath), target, StringComparison.OrdinalIgnoreCase));
    }

    // Like Windows Explorer, renaming a file starts with its name selected but not its extension. Names with no
    // extension, or that start with their only dot (.gitignore), keep the whole name selected.
    private void SelectNameWithoutExtension(string name)
    {
        int stem = name.LastIndexOf('.');
        if (stem <= 0)
            return;

        // The list selects the whole name when it opens its edit box, so the selection is set after that.
        BeginInvoke(() =>
        {
            const int GetEditControl = 0x1018; // LVM_GETEDITCONTROL
            const int SetSelection = 0x00B1; // EM_SETSEL
            nint edit = SendMessagePointer(files.Handle, GetEditControl, 0, 0);
            if (edit != 0)
                SendMessagePointer(edit, SetSelection, 0, stem);
        });
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessagePointer(nint window, int message, nint wParam, nint lParam);

    private const int ControlKey = 8; // KeyState bit for the Ctrl key during a drag
    private const int RightButton = 2; // KeyState bit for the right mouse button during a drag
    // Whether the drag over the list is made with the right button; on the drop the button is already up.
    private bool rightButtonDrag;
    private ListViewItem? dropHighlight;

    private void UpdateDropTarget(DragEventArgs e)
    {
        Point point = files.PointToClient(new Point(e.X, e.Y));
        ListViewItem? target = files.GetItemAt(point.X, point.Y);
        string[]? sources = e.Data?.GetData(DataFormats.FileDrop) as string[];
        if (target?.Tag is not DirectoryInfo folder || sources is not { Length: > 0 } || !CanDropInto(folder.FullName, sources))
        {
            SetDropHighlight(null);
            e.Effect = DragDropEffects.None;
            return;
        }

        SetDropHighlight(target);
        rightButtonDrag = (e.KeyState & RightButton) != 0;
        bool copy = (e.KeyState & ControlKey) != 0;
        e.Effect = copy ? e.AllowedEffect & DragDropEffects.Copy : e.AllowedEffect & DragDropEffects.Move;
        if (e.Effect == DragDropEffects.None)
            e.Effect = e.AllowedEffect & (DragDropEffects.Move | DragDropEffects.Copy);
    }

    // A folder cannot take itself or a folder it is inside of.
    private static bool CanDropInto(string folder, string[] sources)
    {
        string target = Path.TrimEndingDirectorySeparator(folder);
        foreach (string source in sources)
        {
            string item = Path.TrimEndingDirectorySeparator(source);
            if (string.Equals(item, target, StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(item + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    // The drop-target highlight Windows Explorer draws on the folder under the pointer.
    private void SetDropHighlight(ListViewItem? item)
    {
        if (dropHighlight == item)
            return;
        if (dropHighlight is { ListView: not null } previous)
            SetItemDropHighlight(previous.Index, false);
        dropHighlight = item;
        if (item is not null)
            SetItemDropHighlight(item.Index, true);
    }

    private void SetItemDropHighlight(int index, bool on)
    {
        const int SetItemState = 0x102B; // LVM_SETITEMSTATE
        const uint DropHighlighted = 0x8; // LVIS_DROPHILITED
        var state = new ListViewItemState { Mask = 0x8 /* LVIF_STATE */, State = on ? DropHighlighted : 0, StateMask = DropHighlighted };
        SendMessage(files.Handle, SetItemState, index, ref state);
    }

    // What a drop after a right-button drag offers, as Windows Explorer does: copy, move, make shortcuts, or
    // nothing. Moving is the choice in bold within one drive, copying across drives.
    private void ShowDropMenu(string folder, string[] sources)
    {
        if (IsDisposed)
            return;
        bool sameDrive = sources.All(source => string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(folder),
            StringComparison.OrdinalIgnoreCase));
        var menu = new ContextMenuStrip();
        var copy = new ToolStripMenuItem("여기에 복사(&C)", null, (_, _) => _ = TransferIntoAsync(folder, sources, copy: true));
        var move = new ToolStripMenuItem("여기로 이동(&M)", null, (_, _) => _ = TransferIntoAsync(folder, sources, copy: false));
        var shortcuts = new ToolStripMenuItem("여기에 바로 가기 만들기(&S)", null, (_, _) => CreateShortcutsIn(folder, sources));
        (sameDrive ? move : copy).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.AddRange([copy, move, shortcuts, new ToolStripSeparator(), new ToolStripMenuItem("취소")]);
        MenuLayout.ApplyDpi(menu, files.Font, dpi);
        // Disposed after the chosen item's action, which runs after Closed.
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        MenuLayout.ShowAt(menu, Cursor.Position, dpi);
    }

    private void CreateShortcutsIn(string folder, string[] sources)
    {
        var failures = new List<string>();
        foreach (string source in sources)
        {
            try
            {
                ShellShortcut.Create(source, folder);
            }
            catch (Exception ex) when (ex is ExternalException or IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(source)} — {ex.Message}");
            }
        }
        if (failures.Count > 0)
            MessageBox.Show(FindForm(), string.Join(Environment.NewLine, failures), "바로 가기를 만들지 못했습니다",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        RefreshCurrentView();
    }

    private async Task TransferIntoAsync(string folder, string[] sources, bool copy)
    {
        // Items already in that folder stay where they are.
        sources = sources.Where(source => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source)),
            Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (sources.Length == 0)
            return;

        try
        {
            if (FindForm() is { } owner)
                await FileTransfer.RunAsync(owner, sources, folder, move: !copy);
        }
        catch (Exception ex) when (ex is ExternalException or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed)
                MessageBox.Show(FindForm(), ex.Message, copy ? "복사" : "이동", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        if (!IsDisposed)
            RefreshCurrentView();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListViewItemState // the leading fields of LVITEM
    {
        public uint Mask;
        public int Item;
        public int SubItem;
        public uint State;
        public uint StateMask;
        public nint Text;
        public int TextMax;
        public int Image;
        public nint Param;
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, ref ListViewItemState lParam);

    internal void RefreshCurrentView()
    {
        if (tree.SelectedNode is not { } node || node == thisPcNode)
        {
            RefreshFolder();
            return;
        }

        FileSelection? selection = selectionAfterLoad ?? CaptureFileSelection();
        ShowLocation(node, selection, refreshOnly: true);
    }

    // The list's selection, to select again once the folder is read anew; null when nothing is selected.
    private FileSelection? CaptureFileSelection()
    {
        if (files.SelectedItems.Count == 0)
            return null;

        var paths = files.SelectedItems.OfType<ListViewItem>().Select(item => item.Tag)
            .OfType<FileSystemInfo>().Select(entry => entry.FullName).ToArray();
        ListViewItem? anchor = files.FocusedItem is { Selected: true } focused ? focused : files.SelectedItems[0];
        if (anchor?.Tag is not FileSystemInfo entry)
            return null;

        // TopItem exists only in the details layout; the icon layout just scrolls the anchor into view.
        int? rowsAbove = files.View == View.Details
            ? Math.Max(0, anchor.Index - (files.TopItem?.Index ?? anchor.Index))
            : null;
        return new FileSelection(paths, entry.FullName, rowsAbove, FromList: true);
    }

    // Reloads the list and selects the given entries instead of the current selection.
    internal void RefreshCurrentView(string[] selectPaths)
    {
        if (tree.SelectedNode is not { } node || node == thisPcNode || selectPaths.Length == 0)
        {
            RefreshCurrentView();
            return;
        }

        ShowLocation(node, new FileSelection(selectPaths, selectPaths[0]), refreshOnly: true);
    }

    // Selects and focuses an entry of the folder shown, once the folder has loaded.
    internal void SelectEntry(string path)
    {
        if (!CanSearch)
            return;

        selectFirstAfterLoad = false;
        if (folderLoad is not null)
        {
            // Reading again with the selection is how a load in progress carries one to its end.
            RefreshFolder(path);
            return;
        }
        files.SelectedIndices.Clear();
        RestoreFileSelection(new FileSelection([path], path));
    }

    // On This PC, the drives get the keyboard instead.
    private static bool Focus(DriveOverview drives)
    {
        drives.FocusDrives();
        return drives.Focused;
    }

    internal void FocusFileList()
    {
        if (driveOverview.Visible)
        {
            Focus(driveOverview);
            return;
        }
        if (!CanSearch || !files.Focus())
            return;

        // An entry already named for the folder being read keeps its place over the first row.
        if (folderLoad is not null)
            selectFirstAfterLoad = selectionAfterLoad is null;
        else
            SelectFirstFileRow();
    }

    internal void ApplyFolderSort(string path)
    {
        if (folderLoad is not null || !string.Equals(CurrentPath, path, StringComparison.OrdinalIgnoreCase))
            return;

        entrySorter.Sort = GetSort(path);
        files.Sort();
        ListViewSortHeader.Set(files, entrySorter.Sort);
    }

    internal void ApplyDirectoryRename(string oldPath, string newPath)
    {
        string prefix = oldPath + Path.DirectorySeparatorChar;
        var nodes = EnumerateTreeNodes().ToArray();
        var affected = nodes.Where(node => node.Tag is string path &&
            (string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (affected.Length == 0)
            return;

        TreeNode? selected = tree.SelectedNode;
        TreeNode? top = tree.TopNode;
        var expanded = nodes.Where(node => node.IsExpanded).ToArray();
        tree.BeginUpdate();
        reorderingTree = true;
        try
        {
            foreach (TreeNode node in affected)
            {
                string path = (string)node.Tag!;
                string updated = newPath + path[oldPath.Length..];
                node.Tag = updated;
                SetNodeIcon(node, updated);
                if (node == directRoot)
                    node.Text = updated;
                else if (path.Length == oldPath.Length)
                    node.Text = Path.GetFileName(newPath);
            }
            tree.Sort();
            foreach (TreeNode node in expanded)
                node.Expand();
            tree.SelectedNode = selected;
            if (top is not null)
                tree.TopNode = top;
        }
        finally
        {
            reorderingTree = false;
            tree.EndUpdate();
        }
        if (selected is not null && affected.Contains(selected))
            ShowLocation(selected);
    }

    private FolderSort GetSort(string path) => folderSorts.GetValueOrDefault(path, FolderSort.Default);

    internal void SetHiddenItemVisibility(bool hideHiddenItems)
    {
        TreeState state = CaptureTreeState();
        CancelFolderLoad();
        enumeration.AttributesToSkip = hideHiddenItems ? FileAttributes.Hidden : 0;
        Text = ThisPcTitle;
        Status = "드라이브를 선택하세요.";
        ClearFileRows();
        LoadDrives();
        RestoreTreeState(state);
    }

    internal TreeState CaptureTreeState()
    {
        string[] expanded = EnumerateTreeNodes().Where(node => node.IsExpanded).Select(node => node.Tag)
            .OfType<string>().ToArray();
        // A tab showing search results comes back on the folder that was searched.
        return new TreeState(IsSearchResults ? SearchResultsRoot : CurrentPath, expanded, directRoot?.Tag as string);
    }

    private IEnumerable<TreeNode> EnumerateTreeNodes()
    {
        var pending = new Stack<TreeNode>(tree.Nodes.Cast<TreeNode>());
        while (pending.TryPop(out TreeNode? node))
        {
            yield return node;
            foreach (TreeNode child in node.Nodes)
                pending.Push(child);
        }
    }

    internal void RestoreTreeState(TreeState state)
    {
        tree.BeginUpdate();
        try
        {
            if (directRoot is null && state.DirectRoot is { } root && Directory.Exists(root))
            {
                FindExistingNode(root, out bool listed);
                if (!listed)
                {
                    directRoot = CreateNode(root, root);
                    tree.Nodes.Add(directRoot);
                }
            }

            foreach (string path in state.ExpandedPaths ?? [])
            {
                if (string.Equals(path, state.SelectedPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                TreeNode? node = FindExistingNode(path, out bool exactMatch);
                if (exactMatch)
                    node?.Expand();
            }

            TreeNode selected = FindExistingNode(state.SelectedPath, out _)
                ?? (string.IsNullOrEmpty(state.SelectedPath) ? thisPcNode : DriveNodes.FirstOrDefault() ?? thisPcNode);
            if (tree.SelectedNode == selected)
                ShowLocation(selected);
            else
                tree.SelectedNode = selected;
            if ((state.ExpandedPaths ?? []).Contains(selected.Tag as string, StringComparer.OrdinalIgnoreCase))
                selected.Expand();
            selected.EnsureVisible();
        }
        finally
        {
            tree.EndUpdate();
        }
    }

    // Walking from the drive returns the closest existing parent when a component is missing.
    private TreeNode? FindExistingNode(string? path, out bool exactMatch)
    {
        exactMatch = false;
        if (path == ThisPc)
        {
            exactMatch = true;
            return thisPcNode;
        }
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            return null;

        string root = Path.GetPathRoot(path)!;
        TreeNode? node;
        if (directRoot?.Tag is string directPath &&
            (string.Equals(path, directPath, StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith(Path.EndsInDirectorySeparator(directPath) ? directPath : directPath + Path.DirectorySeparatorChar,
                 StringComparison.OrdinalIgnoreCase)))
        {
            root = directPath;
            node = directRoot;
        }
        else
        {
            node = DriveNodes.FirstOrDefault(candidate =>
                string.Equals(candidate.Tag as string, root, StringComparison.OrdinalIgnoreCase));
        }
        if (node is null)
            return null;

        string[] components = path[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (string component in components)
        {
            if (node.FirstNode is { Tag: null } && !TryPopulateTree(node))
                return node;

            TreeNode? child = node.Nodes.Cast<TreeNode>().FirstOrDefault(candidate =>
                candidate.Tag is string && string.Equals(candidate.Text, component, StringComparison.OrdinalIgnoreCase));
            if (child is null)
                return node;
            node = child;
        }

        exactMatch = true;
        return node;
    }

    private int Px(int pixels) => ExplorerForm.ScalePixels(pixels, dpi);

    private int ColumnWidth(int pixels) => Px(pixels * Math.Max(fontSize, ExplorerForm.DefaultFontSize)
        / ExplorerForm.DefaultFontSize);

    private void ApplySplitter()
    {
        if (split.Width <= Px(70))
            return;
        applyingLayout = true;
        try
        {
            split.SplitterWidth = Px(3);
            split.SplitterDistance = Math.Clamp(Px(treeWidth), 25, split.Width - split.SplitterWidth - 25);
        }
        finally
        {
            applyingLayout = false;
        }
    }

    private void SetColors()
    {
        BackColor = ExplorerColors.Surface;
        split.BackColor = ExplorerColors.Border;
        split.Panel1.BackColor = tree.BackColor = ExplorerColors.Sidebar;
        split.Panel2.BackColor = files.BackColor = ExplorerColors.Surface;
        tree.ForeColor = files.ForeColor = ExplorerColors.Text;
        emptyFolder.ForeColor = ExplorerColors.SecondaryText;
    }

    // Recolours the tab after the light or dark theme was chosen, keeping its rows, selection and scrolling.
    internal void ApplyTheme()
    {
        SetColors();
        driveOverview.ApplyTheme();
        if (tree.IsHandleCreated)
            ExplorerColors.ApplyExplorerTheme(tree);
        if (files.IsHandleCreated)
            ExplorerColors.ApplyExplorerTheme(files);
        foreach (TreeNode node in EnumerateTreeNodes().Where(node => !node.ForeColor.IsEmpty))
            node.ForeColor = ExplorerColors.EncryptedText;
        files.BeginUpdate();
        try
        {
            foreach (ListViewItem row in folderRows)
                SetRowColors(row);
        }
        finally
        {
            files.EndUpdate();
        }
    }

    private static void SetSecondaryColors(ListViewItem row)
    {
        for (int column = (int)EntryColumn.Size; column <= (int)EntryColumn.Created; column++)
            row.SubItems[column].ForeColor = ExplorerColors.SecondaryText;
    }

    private static void SetRowColors(ListViewItem row)
    {
        if (row.Tag is not FileSystemInfo entry)
            return;
        SetSecondaryColors(row);
        // Color.Empty goes back to the list's own text colour.
        row.ForeColor = IsEncrypted(entry) ? ExplorerColors.EncryptedText : Color.Empty;
    }

    private IEnumerable<TreeNode> DriveNodes => tree.Nodes.Cast<TreeNode>()
        .Where(node => node != thisPcNode && node != directRoot && node != searchResultsNode);

    private void LoadDrives()
    {
        foreach (TreeNode node in DriveNodes.ToArray())
            node.Remove();
        foreach (string drive in ListDrives())
            tree.Nodes.Add(CreateNode(drive, drive));
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IEnumerable<string> ListDrives()
    {
        int restrictedDrives = ReadDriveRestrictions();
        foreach (DriveInfo drive in DriveInfo.GetDrives().OrderBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase))
        {
            int letter = char.ToUpperInvariant(drive.Name[0]) - 'A';
            if (letter is >= 0 and < 26 && (restrictedDrives & (1 << letter)) != 0)
                continue;
            yield return drive.Name;
        }
    }

    // After a drive arrives or leaves (a disk image mounted or ejected, a USB stick): add and remove only the
    // changed drive nodes, so the other drives keep their expanded folders. A tab inside a removed drive goes
    // back to This PC.
    internal void UpdateDrives()
    {
        var drives = ListDrives().ToHashSet(StringComparer.OrdinalIgnoreCase);
        TreeNode[] existing = DriveNodes.ToArray();
        bool changed = false;
        foreach (TreeNode node in existing)
        {
            if (node.Tag is string path && drives.Contains(path))
                continue;
            for (TreeNode? selected = tree.SelectedNode; selected is not null; selected = selected.Parent)
            {
                if (selected == node)
                {
                    tree.SelectedNode = thisPcNode;
                    break;
                }
            }
            node.Remove();
            changed = true;
        }

        var known = existing.Select(node => node.Tag).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string drive in drives.Where(drive => !known.Contains(drive)))
        {
            tree.Nodes.Add(CreateNode(drive, drive));
            changed = true;
        }

        if (!changed)
            return;
        if (tree.SelectedNode == thisPcNode)
            ShowLocation(thisPcNode);
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int ReadDriveRestrictions()
    {
        try
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
            return Registry.GetValue(key, "NoDrives", 0) is int mask ? mask : 0;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }

    private void ShowLocation(TreeNode node, FileSelection? selection = null, bool refreshOnly = false)
    {
        if (Disposing || IsDisposed || Parent is not TabControl owner || owner.Disposing || owner.IsDisposed)
            return;

        // A native tree selection can arrive while WinForms is rebuilding its tab entries.
        if (!owner.TabPages.Contains(this))
        {
            if (owner.IsHandleCreated)
            {
                owner.BeginInvoke(() =>
                {
                    if (!Disposing && !IsDisposed && Parent == owner && !owner.Disposing &&
                        owner.TabPages.Contains(this) && tree.SelectedNode == node)
                        ShowLocation(node, selection, refreshOnly);
                });
            }
            return;
        }

        // The results are not a folder: showing them again (F5 too) searches again.
        if (node == searchResultsNode)
        {
            ShowSearchResults();
            return;
        }

        if (!refreshOnly)
        {
            selectFirstAfterLoad = false;
            notice = null;
        }
        CancelSubfolderSearch();
        ShowLocationColumn(false);
        CancelFolderLoad();
        if (!refreshOnly)
        {
            mediaTimer.Stop();
            mediaInfo = mediaPath = null;
        }
        bool showDrives = node == thisPcNode;
        string path = (string)node.Tag!;
        RecordHistory(path);
        string name = showDrives ? ThisPcTitle : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        Text = string.IsNullOrEmpty(name) ? path : name;
        files.Visible = !showDrives;
        driveOverview.Visible = showDrives;
        if (showDrives)
        {
            emptyFolder.Hide();
            var paths = DriveNodes.Select(node => (string)node.Tag!).ToArray();
            Status = $"드라이브 {paths.Length:N0}개";
            _ = driveOverview.LoadDrivesAsync(paths);
            FolderChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        _ = LoadFolderAsync(node, selection, refreshOnly);
    }

    private void CancelFolderLoad()
    {
        CancellationTokenSource? previous = folderLoad;
        folderLoad = null;
        selectionAfterLoad = null;
        previous?.Cancel();
    }

    private async Task LoadFolderAsync(TreeNode node, FileSelection? selection, bool refreshOnly)
    {
        using var load = new CancellationTokenSource();
        folderLoad = load;
        selectionAfterLoad = selection;
        CancellationToken token = load.Token;
        string path = (string)node.Tag!;
        string title = Text;
        Text = $"{title} ⌛";
        // Reading the folder shown again updates its rows in place: only what changed is removed, added or
        // rewritten, so the list does not flash, scroll or lose its selection. Rows of a load that did not
        // finish for another folder are replaced instead.
        bool merging = refreshOnly && rowsPath == path;
        bool keepingPreviousRows = refreshOnly && !merging;
        var entries = new List<FileSystemInfo>();
        CancelThumbnails();
        if (!refreshOnly)
        {
            BeginFileRows();
            rowsPath = path;
            // A new folder starts in its chosen layout; with none chosen, in details until it is known to hold
            // only images.
            if (thumbnailFolder != path)
                ResetThumbnails();
            ApplyLayout(ChosenLayout(path) ?? ListLayout.Details);
        }
        Status = "폴더를 읽는 중…";
        if (refreshOnly)
            FolderProgressChanged?.Invoke();
        else
            FolderChanged?.Invoke(this, EventArgs.Empty);

        var channel = Channel.CreateBounded<FileSystemInfo[]>(1);
        FileAttributes attributesToSkip = enumeration.AttributesToSkip;
        var folders = new List<DirectoryInfo>();
        _ = Task.Run(() => ReadFolderBatchesAsync(path, attributesToSkip, channel.Writer, token));
        try
        {
            await foreach (var batch in channel.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                folders.AddRange(batch.OfType<DirectoryInfo>());
                if (merging)
                {
                    entries.AddRange(batch);
                    Status = $"폴더를 읽는 중… {entries.Count:N0}개";
                    FolderProgressChanged?.Invoke();
                    await Task.Delay(1, token);
                    continue;
                }

                if (keepingPreviousRows)
                {
                    TakeSelectionBeforeClearing(ref selection);
                    BeginFileRows();
                    rowsPath = path;
                    keepingPreviousRows = false;
                }
                var rows = batch.Select(CreateListedRow).ToArray();
                folderRows.AddRange(rows);
                AddVisibleRows(rows);
                QueueContentSearch();
                Status = $"폴더를 읽는 중… {folderRows.Count:N0}개";
                FolderProgressChanged?.Invoke();
                // Let the first batch paint and let input run between buffered batches.
                await Task.Delay(1, token);
            }

            token.ThrowIfCancellationRequested();
            if (merging)
                MergeFileRows(entries);
            else if (keepingPreviousRows)
            {
                TakeSelectionBeforeClearing(ref selection);
                BeginFileRows();
                rowsPath = path;
            }
            FolderSort sort = GetSort(path);
            ReplaceTreeChildren(node, folders);
            if (selection is { ExpandParent: true })
                node.Expand();
            entrySorter.Sort = sort;
            files.ListViewItemSorter = entrySorter;
            ListViewSortHeader.Set(files, sort);
            ApplyLayout(ChosenLayout(path) ?? (HoldsOnlyImages() ? ListLayout.Thumbnails : ListLayout.Details));
            if (selectFirstAfterLoad && files.Focused)
            {
                if (files.SelectedItems.Count == 0)
                    SelectFirstFileRow();
            }
            // Rows updated in place keep their selection, unless an entry was named to select (a new or pasted
            // one). Otherwise a selection the user made in the rows read so far (typing a name, a click) wins
            // over the saved one.
            else if (selection is { } saved && (merging ? !saved.FromList : files.SelectedItems.Count == 0))
            {
                if (merging)
                    files.SelectedIndices.Clear();
                RestoreFileSelection(saved);
            }
            Status = $"파일 {folderRows.Count - folders.Count:N0}개  |  폴더 {folders.Count:N0}개";
            QueueMediaInfo();
            // Each listing looks again, so a working tree made or removed since shows.
            foreach (DirectoryInfo folder in folders)
                GitFolders.Check(folder.FullName);
            emptyFolder.Text = EmptyFolderText;
            emptyFolder.Visible = folderRows.Count == 0;
            PositionEmptyFolderMessage();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            if (!token.IsCancellationRequested)
            {
                BeginFileRows();
                Status = $"폴더를 읽을 수 없습니다. {ex.Message}";
            }
        }
        finally
        {
            load.Cancel();
            if (folderLoad == load)
            {
                folderLoad = null;
                selectionAfterLoad = null;
                selectFirstAfterLoad = false;
                Text = title;
                FolderProgressChanged?.Invoke();
            }
        }
    }

    private static string FormatFileSize(long bytes)
    {
        // Binary units, as Windows Explorer counts them: 1 KB = 1,024 bytes. Whole numbers only, with the
        // fraction dropped, so 1,048,575 bytes reads 1,023KB.
        long value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < FileSizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:N0}{FileSizeUnits[unit]}";
    }

    private static async Task ReadFolderBatchesAsync(string path, FileAttributes attributesToSkip,
        ChannelWriter<FileSystemInfo[]> writer, CancellationToken token)
    {
        try
        {
            var options = new EnumerationOptions { AttributesToSkip = attributesToSkip };
            bool hideDotNames = (attributesToSkip & FileAttributes.Hidden) != 0;
            var batch = new List<FileSystemInfo>(FolderBatchSize);
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (hideDotNames && entry.Name.StartsWith('.'))
                    continue;
                batch.Add(entry);
                if (batch.Count == FolderBatchSize)
                {
                    await writer.WriteAsync(batch.ToArray(), token).ConfigureAwait(false);
                    batch.Clear();
                }
            }
            if (batch.Count > 0)
                await writer.WriteAsync(batch.ToArray(), token).ConfigureAwait(false);
            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private bool TryPopulateTree(TreeNode node)
    {
        try
        {
            string path = (string)node.Tag!;
            bool hideDotNames = (enumeration.AttributesToSkip & FileAttributes.Hidden) != 0;
            var directories = new DirectoryInfo(path).EnumerateDirectories("*", enumeration)
                .Where(directory => !hideDotNames || !directory.Name.StartsWith('.')).ToList();
            ReplaceTreeChildren(node, directories);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Status = $"폴더를 읽을 수 없습니다. {ex.Message}";
            FolderChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    private void ReplaceTreeChildren(TreeNode node, List<DirectoryInfo> directories)
    {
        // Reuse existing nodes so revisiting a folder preserves expanded branches.
        var existing = node.Nodes.Cast<TreeNode>()
            .Where(child => child.Tag is string)
            .ToDictionary(child => (string)child.Tag!, StringComparer.Ordinal);
        var children = new TreeNode[directories.Count];
        directories.Sort((left, right) => FolderSort.CompareNames(left.Name, right.Name));
        for (int index = 0; index < directories.Count; index++)
        {
            DirectoryInfo directory = directories[index];
            children[index] = existing.GetValueOrDefault(directory.FullName) ?? CreateNode(directory.Name, directory.FullName);
            // Encrypted folders show in the tree as in the list; Color.Empty keeps the tree's own colour.
            children[index].ForeColor = IsEncrypted(directory) ? ExplorerColors.EncryptedText : Color.Empty;
        }
        if (node.Nodes.Cast<TreeNode>().SequenceEqual(children))
            return;

        bool wasExpanded = node.IsExpanded;
        tree.BeginUpdate();
        try
        {
            node.Nodes.Clear();
            node.Nodes.AddRange(children);
            if (wasExpanded && children.Length > 0)
                node.Expand();
        }
        finally
        {
            tree.EndUpdate();
        }
    }

    // A row as the list shows it; a refresh keeps the previews already loaded instead of flashing type icons.
    private ListViewItem CreateListedRow(FileSystemInfo entry)
    {
        FileInfo? file = entry as FileInfo;
        ListViewItem row = CreateRow(entry, file);
        if (file is not null && loadedThumbnails.Count > 0 && ThumbnailKey(file) is var key && loadedThumbnails.Contains(key))
            row.ImageKey = key;
        return row;
    }

    // Brings the rows in line with the folder as just read: rows of entries gone are removed, new entries are
    // added, and a row whose entry changed (size, date, attributes, the case of its name) is rewritten in place.
    private void MergeFileRows(List<FileSystemInfo> entries)
    {
        var rowsByPath = new Dictionary<string, ListViewItem>(StringComparer.OrdinalIgnoreCase);
        foreach (ListViewItem row in folderRows)
        {
            if (row.Tag is FileSystemInfo entry)
                rowsByPath.TryAdd(entry.FullName, row);
        }

        var kept = new HashSet<ListViewItem>();
        var added = new List<ListViewItem>();
        var changed = new List<ListViewItem>();
        foreach (FileSystemInfo entry in entries)
        {
            // A file replaced by a folder of the same name (or the reverse) is a new row.
            if (rowsByPath.TryGetValue(entry.FullName, out ListViewItem? row) && row.Tag?.GetType() == entry.GetType() &&
                kept.Add(row))
            {
                if (UpdateRow(row, entry))
                    changed.Add(row);
            }
            else
            {
                added.Add(CreateListedRow(entry));
            }
        }

        var removed = folderRows.Where(row => !kept.Contains(row)).ToList();
        if (removed.Count == 0 && added.Count == 0 && changed.Count == 0)
            return;

        files.BeginUpdate();
        try
        {
            foreach (ListViewItem row in removed)
            {
                if (row.ListView == files)
                    row.Remove();
            }
            folderRows.RemoveAll(row => !kept.Contains(row));
            if (changed.Count > 0)
            {
                // A changed image's preview is out of date; its type icon shows until the new one loads.
                if (entryImages is { } small)
                    AddFileTypeIcons(small, changed);
                AddLargeIcons(changed);
            }
            folderRows.AddRange(added);
            AddVisibleRows(added);
            // A new row, or a new size or date, can change where a row belongs in the sorted order.
            if (files.ListViewItemSorter is not null && (added.Count > 0 || changed.Count > 0))
                files.Sort();
        }
        finally
        {
            files.EndUpdate();
        }
        if (added.Count > 0 || changed.Count > 0)
            QueueContentSearch();
    }

    // Takes the entry as just read; true when the row had to change to show it.
    private bool UpdateRow(ListViewItem row, FileSystemInfo entry)
    {
        var previous = (FileSystemInfo)row.Tag!;
        FileInfo? file = entry as FileInfo;
        row.Tag = entry;
        if (previous.Name == entry.Name && previous.LastWriteTimeUtc == entry.LastWriteTimeUtc &&
            previous.CreationTimeUtc == entry.CreationTimeUtc &&
            previous.Attributes == entry.Attributes && (file is null || ((FileInfo)previous).Length == file.Length))
            return false;

        row.Text = entry.Name;
        row.SubItems[1].Text = file is null ? "" : FormatFileSize(file.Length);
        row.SubItems[2].Text = entry.LastWriteTime.ToString("g");
        row.SubItems[3].Text = ShellIcons.TypeName(entry);
        row.SubItems[4].Text = entry.CreationTime.ToString("g");
        // Color.Empty goes back to the list's own text colour.
        row.ForeColor = IsEncrypted(entry) ? ExplorerColors.EncryptedText : Color.Empty;
        if (file is not null && row.ImageKey.StartsWith(ThumbnailKeyPrefix, StringComparison.Ordinal))
            row.ImageKey = loadedThumbnails.Contains(ThumbnailKey(file)) ? ThumbnailKey(file) : IconKey(file);
        return true;
    }

    private void ClearFileRows()
    {
        CancelContentSearch();
        contentResults.Clear();
        rowsPath = null;
        folderRows.Clear();
        files.Items.Clear();
        emptyFolder.Hide();
    }

    private void BeginFileRows()
    {
        files.ListViewItemSorter = null;
        ListViewSortHeader.Set(files, null);
        ClearFileRows();
    }

    private void PositionEmptyFolderMessage() =>
        emptyFolder.Location = new Point(
            files.Left + Px(8),
            files.Top + files.Font.Height + Px(16));

    internal void SetSearch(string pattern, string query, SearchTarget target)
    {
        pattern = pattern.Trim();
        query = query.Trim();
        if (pattern is "" or "*.*")
            pattern = "*";

        if (searchPattern == pattern && searchTerm == query && searchTarget == target)
            return;

        // With no search term the option changes nothing yet.
        bool sameResult = searchPattern == pattern && searchTerm == query && query.Length == 0;
        CancelContentSearch();
        if (searchTerm != query)
            contentResults.Clear();
        searchPattern = pattern;
        searchTerm = query;
        searchTarget = target;
        searchKind = target == SearchTarget.Kinds ? FileKinds.Parse(query, out _) : null;
        if (sameResult)
            return;
        RenderFileRows();
        QueueContentSearch();
    }

    private void RenderFileRows()
    {
        files.Items.Clear();
        AddVisibleRows(folderRows);
    }

    private void AddVisibleRows(IEnumerable<ListViewItem> rows, bool filtered = true)
    {
        var items = (filtered && HasActiveSearch
            ? rows.Where(item => item.Tag is FileSystemInfo entry && MatchesSearch(entry))
            : rows).ToArray();
        ApplyEntryIcons();
        AddFileTypeIcons(entryImages!, items);
        AddLargeIcons(items);
        files.BeginUpdate();
        try
        {
            files.Items.AddRange(items);
        }
        finally
        {
            files.EndUpdate();
        }
        MarkCutRows(items, clearOthers: false);
    }

    private sealed class EntrySorter : System.Collections.IComparer
    {
        internal FolderSort Sort { get; set; } = FolderSort.Default;

        public int Compare(object? x, object? y) =>
            x is ListViewItem { Tag: FileSystemInfo left } && y is ListViewItem { Tag: FileSystemInfo right }
                ? Sort.Compare(left, right)
                : 0;
    }

    private sealed class FolderNodeSorter : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not TreeNode first || y is not TreeNode second)
                return 0;

            // Search Results first, then the overview, above the alphabetically ordered drive nodes.
            int resultsOrder = (second.Tag == SearchResultsTag).CompareTo(first.Tag == SearchResultsTag);
            if (resultsOrder != 0)
                return resultsOrder;
            int overviewOrder = (second.Tag as string == ThisPc).CompareTo(first.Tag as string == ThisPc);
            return overviewOrder != 0 ? overviewOrder : FolderSort.CompareNames(first.Text, second.Text);
        }
    }

    private static TreeNode CreateNode(string name, string path)
    {
        var node = new TreeNode(name) { Tag = path };
        SetNodeIcon(node, path);
        GitFolders.Check(path);
        node.Nodes.Add(new TreeNode());
        return node;
    }

    private void FinishRename(object? sender, LabelEditEventArgs e)
    {
        // The refreshed file list supplies the label after the on-disk rename succeeds.
        e.CancelEdit = true;
        if (e.Label is not { } name || e.Item < 0 || e.Item >= files.Items.Count ||
            files.Items[e.Item].Tag is not FileSystemInfo entry || name == entry.Name)
            return;

        BeginInvoke(() => RenameEntry(entry, name));
    }

    private void RenameEntry(FileSystemInfo entry, string name)
    {
        if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowRenameError("사용할 수 있는 이름을 입력하세요.");
            return;
        }

        string parent = Path.GetDirectoryName(entry.FullName)!;
        string destination = Path.Combine(parent, name);
        if (!MoveFileW(ForRename(entry.FullName), ForRename(destination)))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            // Renaming a folder with an open descendant can fail with access denied.
            if (error.NativeErrorCode is 5 or 32 or 33)
            {
                using var dialog = new RenameErrorForm(error.Message, Font, token => FileLockProcesses.Find(entry, token));
                dialog.ShowDialog(FindForm());
            }
            else
            {
                ShowRenameError(error.Message);
            }
            return;
        }

        EntryRenamed?.Invoke(entry, destination);
    }

    // FromList: taken from the list's own selection, which the user may still change while the folder is read.
    private readonly record struct FileSelection(string[] Paths, string FocusedPath, int? RowsAbove = null,
        bool ExpandParent = false, bool FromList = false);

    // A reload keeps showing the previous rows until the first new ones arrive. The selection the user has
    // there by then (they may have typed a name or clicked meanwhile) is the one to restore, not the one the
    // reload started with; an explicit selection (a new or pasted entry) stays.
    private void TakeSelectionBeforeClearing(ref FileSelection? selection)
    {
        if (selection is { FromList: false })
            return;
        selection = CaptureFileSelection() ?? selection;
        selectionAfterLoad = selection;
    }

    private void SelectFirstFileRow()
    {
        if (files.Items.Count == 0 || files.Items[0] is not { } first)
            return;

        files.SelectedIndices.Clear();
        first.Selected = first.Focused = true;
        first.EnsureVisible();
    }

    private void RestoreFileSelection(FileSelection selection)
    {
        var paths = new HashSet<string>(selection.Paths, StringComparer.OrdinalIgnoreCase);
        ListViewItem? focus = null;
        foreach (var item in files.Items.OfType<ListViewItem>())
        {
            if (item.Tag is not FileSystemInfo entry || !paths.Contains(entry.FullName))
                continue;

            item.Selected = true;
            if (focus is null || string.Equals(entry.FullName, selection.FocusedPath, StringComparison.OrdinalIgnoreCase))
                focus = item;
        }
        if (focus is null)
            return;

        focus.Focused = true;
        if (selection.RowsAbove is { } offset && files.View == View.Details)
            files.TopItem = files.Items[Math.Max(0, focus.Index - offset)];
        focus.EnsureVisible();
    }

    private void ShowRenameError(string message) =>
        MessageBox.Show(FindForm(), message, "이름 바꾸기", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private static string ForRename(string path)
    {
        if (path.Length < 260 || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\"))
            return path;
        return path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHObjectProperties(nint owner, uint objectType, string path, string? initialPage);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileW(string existingPath, string newPath);

    private void OpenSelectedEntry()
    {
        if (files.SelectedItems.Count != 1 || files.SelectedItems[0].Tag is not FileSystemInfo entry)
            return;

        // A symbolic link leads to what it points to: a folder's opens that folder where it is, a file's opens the
        // folder holding the file with the file selected, as "Open file location" does.
        if (ShellIcons.IsSymbolicLink(entry))
        {
            if (LinkTargetPath(entry) is not { } target)
                ShowNotice($"링크가 가리키는 곳을 읽을 수 없습니다: {entry.Name}");
            else if (entry is DirectoryInfo)
                ShowFolder(target);
            else
                OpenEntryLocation(target);
            return;
        }

        if (entry is DirectoryInfo found && IsSearchResults)
        {
            ShowFolder(found.FullName);
            return;
        }

        if (entry is DirectoryInfo directory && tree.SelectedNode is { } parent)
        {
            TreeNode? node = parent.Nodes.Cast<TreeNode>().FirstOrDefault(child =>
                string.Equals(child.Tag as string, directory.FullName, StringComparison.Ordinal));
            if (node is null && folderLoad is not null)
            {
                node = CreateNode(directory.Name, directory.FullName);
                parent.Nodes.Add(node);
            }

            if (node is null)
            {
                RefreshFolder();
                return;
            }
            parent.Expand();
            tree.SelectedNode = node;
            node.EnsureVisible();
            return;
        }

        // Enter on a disk image mounts it, as the menu's 드라이브로 마운트 does.
        if (VirtualDisk.IsDiskImage(entry.FullName))
        {
            MountImage(entry.FullName);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(entry.FullName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Status = $"파일을 열 수 없습니다. {ex.Message}";
            FolderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CompressSelection(Archives.Kind kind)
    {
        if (compressTo.Tag is not string[] { Length: > 0 } sources)
            return;

        string archive = Archives.ArchivePathFor(sources[0], kind);
        _ = RunArchiveJobAsync(() => Archives.Create(kind, sources, archive), archive,
            $"압축하는 중… {Path.GetFileName(archive)}", "Compress to");
    }

    private void ExtractArchive(string archive)
    {
        string destination = Archives.ExtractionFolderFor(archive);
        _ = RunArchiveJobAsync(() => Archives.Extract(archive, destination), destination,
            $"압축을 푸는 중… {Path.GetFileName(archive)}", "Extract All");
    }

    // Runs off the UI thread, then shows the folder with the new archive or extracted folder selected.
    private async Task RunArchiveJobAsync(Action work, string result, string busyStatus, string caption)
    {
        if (archiving)
            return;

        archiving = true;
        Status = busyStatus;
        FolderChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            await Task.Run(work);
            if (!IsDisposed && string.Equals(CurrentPath, Path.GetDirectoryName(result), StringComparison.OrdinalIgnoreCase))
                RefreshFolder(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or FormatException)
        {
            if (!IsDisposed)
                MessageBox.Show(FindForm(), ex.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            archiving = false;
            if (!IsDisposed && CurrentPath is not null && !string.Equals(CurrentPath, Path.GetDirectoryName(result),
                StringComparison.OrdinalIgnoreCase))
                FolderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The new drive shows up through the form's device-change notice, which calls UpdateDrives.
    private void MountImage(string imagePath)
    {
        try
        {
            VirtualDisk.Mount(imagePath);
            Status = $"드라이브로 마운트하는 중… {Path.GetFileName(imagePath)}";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), $"드라이브로 마운트할 수 없습니다.\n{imagePath}\n{ex.Message}", "드라이브로 마운트",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EjectDrive(string driveRoot)
    {
        try
        {
            VirtualDisk.Eject(driveRoot, FindForm()?.Handle ?? Handle);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or COMException)
        {
            MessageBox.Show(FindForm(), $"드라이브를 꺼낼 수 없습니다.\n{driveRoot}\n{ex.Message}", "Eject",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

