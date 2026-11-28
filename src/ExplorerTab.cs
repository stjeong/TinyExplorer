using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace TinyExplorer;

internal sealed class ExplorerTab : TabPage
{
    private const string FolderImageKey = "folder";
    private const string ThisPc = "This PC";
    private readonly EnumerationOptions enumeration = new();
    private readonly SplitContainer split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private readonly TreeView tree = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        FullRowSelect = true,
        ShowLines = false,
        AccessibleName = "드라이브 및 폴더"
    };
    private readonly TreeNode thisPcNode = new(ThisPc) { Tag = ThisPc };
    private TreeNode? directRoot;
    private readonly DriveOverview driveOverview = new() { Visible = false };
    private readonly ContextMenuStrip folderMenu = new();
    private readonly ToolStripMenuItem toggleFavorite = new();
    private readonly ToolStripMenuItem newFolder = new("새 폴더");
    private readonly ToolStripSeparator newFolderSeparator = new();
    private readonly IReadOnlySet<string> favorites;
    private readonly Icon? folderIcon = ShellIcons.LoadFolder();
    private ImageList? entryImages;
    private readonly ListView files = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        LabelEdit = true,
        FullRowSelect = true,
        MultiSelect = false,
        AccessibleName = "파일 목록"
    };
    private readonly Label emptyFolder = new()
    {
        Text = "This folder is empty.",
        ForeColor = SystemColors.GrayText,
        AutoSize = true,
        Visible = false
    };
    private readonly EntrySorter entrySorter = new();
    private ListViewItem[] folderRows = [];
    private string searchPattern = "*";
    private string searchTerm = "";
    private readonly Dictionary<string, FolderSort> folderSorts;
    private int dpi = 96;
    private int fontSize = ExplorerForm.DefaultFontSize;
    private int treeWidth = 245;
    private bool applyingLayout;
    private bool sortingTree;
    private bool startingRename;

    internal event EventHandler? FolderChanged;
    internal event Action<string>? OpenInNewTabRequested;
    internal event Action<string>? ToggleFavoriteRequested;
    internal event Action<string>? EntryRenamed;
    internal event Action<string, FolderSort>? FolderSortChanged;
    internal string? CurrentPath => tree.SelectedNode?.Tag as string;
    internal string Status { get; private set; } = "드라이브를 선택하세요.";
    internal bool CanSearch => tree.SelectedNode is { Tag: string } node && node != thisPcNode;
    internal int? FilteredFileCount => CanSearch && HasActiveSearch ? files.Items.Count : null;
    private bool HasActiveSearch => searchPattern != "*" || searchTerm.Length > 0;
    internal FileSystemInfo? SelectedListEntry => files.Focused && files.SelectedItems.Count > 0
        ? files.SelectedItems[0].Tag as FileSystemInfo
        : null;

    internal ExplorerTab(bool hideHiddenItems, Dictionary<string, FolderSort> folderSorts, IReadOnlySet<string> favorites)
    {
        this.folderSorts = folderSorts;
        this.favorites = favorites;
        Text = ThisPc;
        BackColor = ExplorerColors.Surface;
        split.BackColor = ExplorerColors.Border;
        split.Panel1.BackColor = tree.BackColor = ExplorerColors.Sidebar;
        split.Panel2.BackColor = files.BackColor = ExplorerColors.Surface;
        tree.ForeColor = files.ForeColor = ExplorerColors.Text;
        tree.HandleCreated += (_, _) => ApplyExplorerTheme(tree);
        files.HandleCreated += (_, _) => ApplyExplorerTheme(files);
        enumeration.AttributesToSkip = hideHiddenItems ? FileAttributes.Hidden : 0;
        files.Columns.Add("이름");
        files.Columns.Add("크기", 100, HorizontalAlignment.Right);
        files.Columns.Add("수정한 날짜");
        files.ListViewItemSorter = entrySorter;
        files.ColumnClick += (_, e) =>
        {
            if (CurrentPath is { } path && path != ThisPc)
                FolderSortChanged?.Invoke(path, GetSort(path).SelectColumn((EntryColumn)e.Column));
        };
        tree.TreeViewNodeSorter = new FolderNodeSorter(folderSorts);

        split.Panel1.Controls.Add(tree);
        split.Panel2.Controls.Add(files);
        split.Panel2.Controls.Add(driveOverview);
        split.Panel2.Controls.Add(emptyFolder);
        emptyFolder.BringToFront();
        files.SizeChanged += (_, _) => PositionEmptyFolderMessage();
        files.LocationChanged += (_, _) => PositionEmptyFolderMessage();
        emptyFolder.SizeChanged += (_, _) => PositionEmptyFolderMessage();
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
            if (!sortingTree && e.Node is { Tag: string } node)
                ShowLocation(node);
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
        toggleFavorite.Click += (_, _) =>
        {
            if (folderMenu.Tag is string path)
                ToggleFavoriteRequested?.Invoke(Path.TrimEndingDirectorySeparator(path));
        };
        newFolder.Click += (_, _) =>
        {
            if (!CanSearch || CurrentPath is not { } parentPath || FindForm() is not { } owner)
                return;

            using var dialog = new NewFolderForm(parentPath, Font);
            if (dialog.ShowDialog(owner) == DialogResult.OK)
                RefreshFolder();
        };
        folderMenu.Items.AddRange([openInNewTab, openInExplorer, new ToolStripSeparator(), toggleFavorite,
            newFolderSeparator, newFolder]);
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.Node is not { Tag: string path } node || node == thisPcNode)
                return;

            tree.SelectedNode = node;
            ShowFolderMenu(tree, e.Location, path);
        };
        files.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && CanSearch)
                ShowFolderMenu(files, e.Location, (files.HitTest(e.Location).Item?.Tag as DirectoryInfo)?.FullName);
        };
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Node is { } node && node.FirstNode is { Tag: null })
                e.Cancel = !TryPopulate(node, updateFiles: false);
        };
        files.ItemActivate += (_, _) => OpenSelectedEntry();
        files.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.F2 || files.SelectedItems.Count == 0)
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
        files.BeforeLabelEdit += (_, e) => e.CancelEdit = !startingRename;
        files.AfterLabelEdit += FinishRename;
        tree.Nodes.Add(thisPcNode);
        LoadDrives();
    }

    private void ShowFolderMenu(Control source, Point location, string? path)
    {
        folderMenu.Tag = path;
        bool fromList = source == files;
        foreach (ToolStripItem item in folderMenu.Items)
            item.Available = item == newFolder ? fromList : path is not null;
        newFolderSeparator.Available = fromList && path is not null;
        if (path is not null)
            toggleFavorite.Text = favorites.Contains(Path.TrimEndingDirectorySeparator(path))
                ? "즐겨 찾기에서 제거" : "즐겨 찾기에 추가";
        folderMenu.Show(source, location);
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

    internal void ApplyDpi(int newDpi, int points)
    {
        dpi = newDpi;
        fontSize = points;
        split.Panel1.Padding = new Padding(Px(8), Px(8), Px(4), Px(8));
        split.Panel2.Padding = new Padding(Px(8), Px(8), Px(8), 0);
        tree.Indent = Px(20);
        ApplySplitter();
        ApplyEntryIcons();
        driveOverview.ApplyDpi(dpi);
        folderMenu.Font = Font;
        files.Columns[0].Width = ColumnWidth(300);
        files.Columns[1].Width = ColumnWidth(100);
        files.Columns[2].Width = ColumnWidth(185);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            folderMenu.Dispose();
            entryImages?.Dispose();
            folderIcon?.Dispose();
        }
    }

    private void ApplyEntryIcons()
    {
        int iconSize = Px(16);
        Font font = Font;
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
        AddPaddedIcon(images, FolderImageKey, folderIcon ?? SystemIcons.WinLogo);
        AddFileTypeIcons(images, files.Items.Cast<ListViewItem>());
        tree.ImageList = images;
        tree.ItemHeight = rowHeight;
        files.SmallImageList = images;
        entryImages?.Dispose();
        entryImages = images;
    }

    private static void AddFileTypeIcons(ImageList images, IEnumerable<ListViewItem> items)
    {
        foreach (string key in items.Select(item => item.ImageKey).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (images.Images.ContainsKey(key))
                continue;

            using Icon? icon = ShellIcons.LoadFileType(key);
            AddPaddedIcon(images, key, icon ?? SystemIcons.Application);
        }
    }

    private static void AddPaddedIcon(ImageList images, string key, Icon icon)
    {
        Size size = images.ImageSize;
        using var bitmap = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            int top = (size.Height - size.Width) / 2;
            graphics.DrawIcon(icon, new Rectangle(0, top, size.Width, size.Width));
        }
        images.Images.Add(key, bitmap);
    }

    internal void GoUp()
    {
        if (CanSearch && tree.SelectedNode is { } node)
            tree.SelectedNode = node.Parent ?? thisPcNode;
    }

    internal void RefreshFolder()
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
            ShowLocation(node);
        }
    }

    internal void ApplyFolderSort(string path)
    {
        var nodes = EnumerateTreeNodes().ToArray();
        if (nodes.Any(node => node.Nodes.Count > 1 &&
                string.Equals(node.Tag as string, path, StringComparison.OrdinalIgnoreCase)))
        {
            TreeNode? selected = tree.SelectedNode;
            TreeNode? top = tree.TopNode;
            var expanded = nodes.Where(node => node.IsExpanded).ToArray();
            tree.BeginUpdate();
            sortingTree = true;
            try
            {
                tree.Sort();
                foreach (TreeNode node in expanded)
                    node.Expand();
                tree.SelectedNode = selected;
                if (top is not null)
                    tree.TopNode = top;
            }
            finally
            {
                sortingTree = false;
                tree.EndUpdate();
            }
        }

        if (string.Equals(CurrentPath, path, StringComparison.OrdinalIgnoreCase))
        {
            entrySorter.Sort = GetSort(path);
            files.Sort();
        }
    }

    private FolderSort GetSort(string path) => folderSorts.GetValueOrDefault(path, FolderSort.Default);

    internal void SetHiddenItemVisibility(bool hideHiddenItems)
    {
        TreeState state = CaptureTreeState();
        enumeration.AttributesToSkip = hideHiddenItems ? FileAttributes.Hidden : 0;
        Text = ThisPc;
        Status = "드라이브를 선택하세요.";
        ShowFiles(null);
        LoadDrives();
        RestoreTreeState(state);
    }

    internal TreeState CaptureTreeState()
    {
        string[] expanded = EnumerateTreeNodes().Where(node => node.IsExpanded).Select(node => node.Tag)
            .OfType<string>().ToArray();
        return new TreeState(CurrentPath, expanded, directRoot?.Tag as string);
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
            if (node.FirstNode is { Tag: null } && !TryPopulate(node, updateFiles: false))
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

    private static void ApplyExplorerTheme(Control control) =>
        SetWindowTheme(control.Handle, SystemInformation.HighContrast ? null : "Explorer", null);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(nint window, string? subAppName, string? subIdList);

    private IEnumerable<TreeNode> DriveNodes => tree.Nodes.Cast<TreeNode>()
        .Where(node => node != thisPcNode && node != directRoot);

    private void LoadDrives()
    {
        int restrictedDrives = ReadDriveRestrictions();
        foreach (TreeNode node in DriveNodes.ToArray())
            node.Remove();
        foreach (DriveInfo drive in DriveInfo.GetDrives().OrderBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase))
        {
            int letter = char.ToUpperInvariant(drive.Name[0]) - 'A';
            if (letter is >= 0 and < 26 && (restrictedDrives & (1 << letter)) != 0)
                continue;
            tree.Nodes.Add(CreateNode(drive.Name, drive.Name));
        }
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

    private void ShowLocation(TreeNode node)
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
                        ShowLocation(node);
                });
            }
            return;
        }

        bool showDrives = node == thisPcNode;
        string path = (string)node.Tag!;
        string name = showDrives ? ThisPc : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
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

        TryPopulate(node, updateFiles: true);
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool TryPopulate(TreeNode node, bool updateFiles)
    {
        try
        {
            bool hideHiddenItems = (enumeration.AttributesToSkip & FileAttributes.Hidden) != 0;
            string path = (string)node.Tag!;
            FolderSort sort = GetSort(path);
            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", enumeration)
                .Where(entry => !hideHiddenItems || !entry.Name.StartsWith('.'))
                .ToArray();
            var directories = entries.OfType<DirectoryInfo>().ToArray();
            Array.Sort(directories, sort.Compare);
            if (updateFiles)
            {
                entrySorter.Sort = sort;
                var folderItems = entries.OfType<DirectoryInfo>().Select(directory =>
                    new ListViewItem([directory.Name, "", directory.LastWriteTime.ToString("g")], FolderImageKey)
                    {
                        Tag = directory
                    });
                var fileItems = entries.OfType<FileInfo>().Select(file =>
                    new ListViewItem([file.Name, file.Length.ToString("N0"), file.LastWriteTime.ToString("g")], "file" + file.Extension)
                    {
                        Tag = file
                    }).ToArray();
                ShowFiles([..folderItems, ..fileItems]);
                Status = $"파일 {fileItems.Length:N0}개  |  폴더 {directories.Length:N0}개  |  크기 단위 B";
            }

            // Reuse existing nodes so revisiting a folder preserves expanded branches.
            var existing = node.Nodes.Cast<TreeNode>()
                .Where(child => child.Tag is string)
                .ToDictionary(child => (string)child.Tag!, StringComparer.Ordinal);
            var children = new TreeNode[directories.Length];
            for (int index = 0; index < directories.Length; index++)
            {
                DirectoryInfo directory = directories[index];
                if (existing.GetValueOrDefault(directory.FullName) is FolderNode child)
                {
                    child.Directory = directory;
                    children[index] = child;
                }
                else
                {
                    var newNode = new FolderNode(directory) { Tag = directory.FullName };
                    newNode.Nodes.Add(new TreeNode());
                    children[index] = newNode;
                }
            }
            if (node.Nodes.Cast<TreeNode>().SequenceEqual(children))
                return true;

            tree.BeginUpdate();
            try
            {
                node.Nodes.Clear();
                node.Nodes.AddRange(children);
            }
            finally
            {
                tree.EndUpdate();
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (updateFiles)
                ShowFiles(null);
            Status = $"폴더를 읽을 수 없습니다. {ex.Message}";
            FolderChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    private void ShowFiles(ListViewItem[]? items)
    {
        folderRows = items ?? [];
        RenderFileRows();
        emptyFolder.Visible = items is { Length: 0 };
        PositionEmptyFolderMessage();
    }

    private void PositionEmptyFolderMessage() =>
        emptyFolder.Location = new Point(
            files.Left + Math.Max(0, (files.Width - emptyFolder.Width) / 2),
            files.Top + Math.Max(0, (files.Height - emptyFolder.Height) / 2));

    internal void SetSearch(string pattern, string query)
    {
        pattern = pattern.Trim();
        query = query.Trim();
        if (pattern is "" or "*.*")
            pattern = "*";

        if (searchPattern == pattern && searchTerm == query)
            return;

        searchPattern = pattern;
        searchTerm = query;
        RenderFileRows();
    }

    private void RenderFileRows()
    {
        ListViewItem[] items = HasActiveSearch
            ? folderRows.Where(item => item.Tag is FileInfo file
                && FileSystemName.MatchesSimpleExpression(searchPattern, file.Name, ignoreCase: true)
                && file.Name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)).ToArray()
            : folderRows;
        ApplyEntryIcons();
        AddFileTypeIcons(entryImages!, items);
        files.BeginUpdate();
        try
        {
            files.Items.Clear();
            files.Items.AddRange(items);
        }
        finally
        {
            files.EndUpdate();
        }
    }

    private sealed class EntrySorter : System.Collections.IComparer
    {
        internal FolderSort Sort { get; set; } = FolderSort.Default;

        public int Compare(object? x, object? y) =>
            x is ListViewItem { Tag: FileSystemInfo left } && y is ListViewItem { Tag: FileSystemInfo right }
                ? Sort.Compare(left, right)
                : 0;
    }

    private sealed class FolderNode(DirectoryInfo directory) : TreeNode(directory.Name)
    {
        internal DirectoryInfo Directory { get; set; } = directory;
    }

    private sealed class FolderNodeSorter(Dictionary<string, FolderSort> sorts) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is FolderNode left && y is FolderNode right)
            {
                string path = left.Parent?.Tag as string ?? Path.GetDirectoryName(left.Directory.FullName)!;
                return sorts.GetValueOrDefault(path, FolderSort.Default).Compare(left.Directory, right.Directory);
            }

            if (x is not TreeNode first || y is not TreeNode second)
                return 0;

            // Keep the overview above the alphabetically ordered drive nodes.
            int overviewOrder = (second.Tag as string == ThisPc).CompareTo(first.Tag as string == ThisPc);
            return overviewOrder != 0 ? overviewOrder : FolderSort.CompareNames(first.Text, second.Text);
        }
    }

    private static TreeNode CreateNode(string name, string path)
    {
        var node = new TreeNode(name) { Tag = path };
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
            ShowRenameError(error.Message);
            return;
        }

        EntryRenamed?.Invoke(destination);
        foreach (ListViewItem item in files.Items)
        {
            if (item.Tag is FileSystemInfo updated &&
                string.Equals(updated.FullName, destination, StringComparison.Ordinal))
            {
                item.Selected = item.Focused = true;
                item.EnsureVisible();
                break;
            }
        }
    }

    private void ShowRenameError(string message) =>
        MessageBox.Show(FindForm(), message, "이름 바꾸기", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private static string ForRename(string path)
    {
        if (path.Length < 260 || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\"))
            return path;
        return path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileW(string existingPath, string newPath);

    private void OpenSelectedEntry()
    {
        if (files.SelectedItems.Count == 0 || files.SelectedItems[0].Tag is not FileSystemInfo entry)
            return;

        if (entry is DirectoryInfo)
        {
            var node = FindExistingNode(entry.FullName, out bool exactMatch);
            if (exactMatch && node is not null)
            {
                tree.SelectedNode = node;
                node.EnsureVisible();
            }
            else
            {
                RefreshFolder();
            }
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
}

