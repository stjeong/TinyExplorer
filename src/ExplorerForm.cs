using System.Runtime.InteropServices;

namespace TinyExplorer;

internal sealed class ExplorerForm : Form
{
    internal const int DefaultFontSize = 12;
    internal const int MinimumFontSize = 9;
    internal const int MaximumFontSize = 24;
    private readonly ExplorerTabs tabs = new();
    private readonly Icon windowIcon = new(typeof(ExplorerForm), "Assets.TinyExplorer.ico");
    private readonly TextBox address = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, ReadOnly = true, AccessibleName = "현재 경로" };
    private readonly MenuStrip menu = new();
    private readonly TextBox fileFilter = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Text = "*.*",
        PlaceholderText = "필터 조건 (*.*)",
        AccessibleName = "파일 필터 조건",
        Enabled = false
    };
    private readonly TextBox fileSearch = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        PlaceholderText = "검색어",
        AccessibleName = "파일 이름 검색",
        Enabled = false
    };
    private readonly StatusStrip status = new();
    private readonly TableLayoutPanel navigationBar = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly Label addressLabel = new() { Text = "경로", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ToolStripMenuItem closeTab = new("탭 닫기");
    private readonly ToolStripStatusLabel statusText = new();
    private readonly string statePath = ExplorerSession.StoragePath;
    private readonly Stack<RecycledEntry> deletedEntries = new();
    private readonly Dictionary<string, FolderSort> folderSorts = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer folderSortCleanupTimer = new() { Interval = 60_000 };
    private DateOnly? lastFolderSortCleanup;
    private Font? configuredFont;
    private int fontSize = DefaultFontSize;
    private bool hideHiddenItems = true;
    private bool changingFiles;
    private ExplorerTab? ActiveTab => tabs.SelectedTab as ExplorerTab;

    public ExplorerForm()
    {
        Text = "TinyExplorer";
        Icon = windowIcon;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        MainMenuStrip = menu;

        var file = new ToolStripMenuItem("파일");
        file.DropDownItems.Add(new ToolStripMenuItem("새 탭", null, (_, _) => AddTab(), Keys.Control | Keys.T));
        closeTab.ShortcutKeys = Keys.Control | Keys.W;
        closeTab.Click += (_, _) =>
        {
            if (ActiveTab is { } tab)
                CloseTab(tab);
        };
        file.DropDownItems.Add(closeTab);
        file.DropDownItems.Add(new ToolStripMenuItem("종료", null, (_, _) => Close()));
        var view = new ToolStripMenuItem("보기");
        view.DropDownItems.Add(new ToolStripMenuItem("새로 고침", null, (_, _) => ActiveTab?.RefreshFolder(), Keys.F5));
        menu.Items.AddRange([file, view, new ToolStripMenuItem("설정", null, (_, _) => ShowSettings())]);

        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        navigationBar.Controls.Add(fileFilter, 0, 0);
        navigationBar.Controls.Add(fileSearch, 1, 0);
        navigationBar.Controls.Add(addressLabel, 2, 0);
        navigationBar.Controls.Add(address, 3, 0);
        fileFilter.TextChanged += (_, _) => UpdateSearchResults();
        fileSearch.TextChanged += (_, _) => UpdateSearchResults();

        status.Items.Add(statusText);
        Controls.AddRange([tabs, status, navigationBar, menu]);
        tabs.SelectedIndexChanged += (_, _) => UpdateHeader();
        tabs.AddTabRequested += () => AddTab();
        tabs.CloseTabRequested += CloseTab;
    }

    protected override void OnLoad(EventArgs e)
    {
        var session = ExplorerSession.Read(statePath);
        if (session?.FolderSorts is { } savedSorts)
        {
            foreach (var (path, sort) in savedSorts)
            {
                if (Enum.IsDefined(sort.Column))
                    folderSorts[path] = sort;
            }
        }
        lastFolderSortCleanup = session?.LastFolderSortCleanup;
        hideHiddenItems = session?.HideHiddenItems ?? true;
        int savedFontSize = session?.FontSize ?? DefaultFontSize;
        SetExplorerFont(savedFontSize is >= MinimumFontSize and <= MaximumFontSize ? savedFontSize : DefaultFontSize);
        ClientSize = new Size(ScalePixels(1000, DeviceDpi), ScalePixels(625, DeviceDpi));
        if (session is { Tabs.Length: > 0 })
        {
            foreach (TreeState? state in session.Tabs)
                AddTab(state);
            tabs.SelectedIndex = Math.Clamp(session.SelectedIndex, 0, tabs.PageCount - 1);
        }
        else
        {
            AddTab();
        }
        folderSortCleanupTimer.Tick += (_, _) => CleanFolderSorts();
        folderSortCleanupTimer.Start();
        CleanFolderSorts();
        base.OnLoad(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && tabs.PageCount > 0)
            SaveSession();
    }

    private void SaveSession()
    {
        var states = tabs.Pages.Select(tab => tab.CaptureTreeState()).ToArray();
        new ExplorerSession(states, tabs.SelectedIndex, fontSize, hideHiddenItems, folderSorts, lastFolderSortCleanup)
            .Save(statePath);
    }

    private void CleanFolderSorts()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        if (lastFolderSortCleanup >= today)
            return;

        foreach (string path in folderSorts.Keys.ToArray())
        {
            if (ExplorerSession.IsMissingFolder(path))
                folderSorts.Remove(path);
        }
        lastFolderSortCleanup = today;
        SaveSession();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            folderSortCleanupTimer.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            windowIcon.Dispose();
            configuredFont?.Dispose();
        }
    }

    private void ShowSettings()
    {
        using var settings = new SettingsForm(Font, fontSize, hideHiddenItems);
        if (settings.ShowDialog(this) != DialogResult.OK)
            return;

        if (settings.FontSize != fontSize)
            SetExplorerFont(settings.FontSize);
        if (settings.HideHiddenItems != hideHiddenItems)
        {
            hideHiddenItems = settings.HideHiddenItems;
            foreach (ExplorerTab tab in tabs.Pages)
                tab.SetHiddenItemVisibility(hideHiddenItems);
        }
    }

    private void SetExplorerFont(int points)
    {
        // Preserve the scale WinForms applied if the window has moved to another monitor.
        float size = configuredFont is null ? points : Font.SizeInPoints * points / fontSize;
        var font = new Font(Font.FontFamily, size, Font.Style, GraphicsUnit.Point);
        Font? previous = configuredFont;
        Font = font;
        configuredFont = font;
        fontSize = points;
        ApplyDpi(DeviceDpi);
        previous?.Dispose();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!e.Cancel)
        {
            ApplyDpi(e.DeviceDpiNew);
            Bounds = e.SuggestedRectangle;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Alt | Keys.Up) && ActiveTab?.CanSearch == true)
        {
            ActiveTab.GoUp();
            return true;
        }

        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab) &&
            tabs.MoveSelection((keyData & Keys.Shift) != 0))
            return true;

        if (keyData == Keys.Delete && ActiveTab?.SelectedListEntry is { } entry)
        {
            if (!changingFiles)
                DeleteEntry(entry);
            return true;
        }

        if (keyData == (Keys.Control | Keys.Z) && !address.Focused && !fileFilter.Focused && !fileSearch.Focused &&
            deletedEntries.TryPeek(out var recycled))
        {
            if (!changingFiles)
                UndoDelete(recycled);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void DeleteEntry(FileSystemInfo entry)
    {
        changingFiles = true;
        try
        {
            string question = entry is DirectoryInfo
                ? $"‘{entry.Name}’ 폴더와 그 안의 모든 항목을 휴지통으로 이동하시겠습니까?"
                : $"‘{entry.Name}’ 파일을 휴지통으로 이동하시겠습니까?";
            if (MessageBox.Show(this, question, "삭제 확인", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            if (RecycledEntry.Recycle(entry.FullName, Handle) is { } recycled)
                deletedEntries.Push(recycled);
            RefreshContainingFolder(entry.FullName);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "휴지통으로 이동하지 못했습니다", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            changingFiles = false;
        }
    }

    private void UndoDelete(RecycledEntry entry)
    {
        changingFiles = true;
        try
        {
            entry.Restore(Handle);
            deletedEntries.Pop();
            RefreshContainingFolder(entry.OriginalPath);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "삭제를 실행 취소하지 못했습니다", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            changingFiles = false;
        }
    }

    private void RefreshContainingFolder(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        foreach (ExplorerTab tab in tabs.Pages)
        {
            if (string.Equals(tab.CurrentPath, parent, StringComparison.OrdinalIgnoreCase))
                tab.RefreshFolder();
        }
    }

    internal static int ScalePixels(int pixels, int dpi) => (int)Math.Round(pixels * dpi / 96.0);

    private void ApplyDpi(int dpi)
    {
        menu.Font = Font;
        status.Font = Font;
        MinimumSize = new Size(ScalePixels(520, dpi), ScalePixels(340, dpi));
        navigationBar.Padding = new Padding(ScalePixels(8, dpi), ScalePixels(4, dpi), ScalePixels(8, dpi), ScalePixels(4, dpi));
        navigationBar.ColumnStyles[0].Width = ScalePixels(140, dpi);
        fileFilter.Margin = new Padding(0, 0, ScalePixels(6, dpi), 0);
        fileSearch.Margin = new Padding(0, 0, ScalePixels(12, dpi), 0);
        addressLabel.Margin = Padding.Empty;
        address.Margin = new Padding(ScalePixels(6, dpi), 0, 0, 0);
        tabs.ApplyDpi(dpi, fontSize);
        foreach (ExplorerTab tab in tabs.Pages)
            tab.ApplyDpi(dpi, fontSize);
        navigationBar.PerformLayout();
    }

    private void AddTab(TreeState? state = null)
    {
        var tab = new ExplorerTab(hideHiddenItems, folderSorts);
        tab.FolderChanged += (_, _) => UpdateHeader();
        tab.OpenInNewTabRequested += path => AddTab(new TreeState(path, [path]));
        tab.FolderSortChanged += UpdateFolderSort;
        tabs.AddPage(tab);
        tabs.SelectedTab = tab;
        tab.ApplyDpi(DeviceDpi, fontSize);
        tab.RestoreTreeState(state ?? new TreeState(null, []));
        UpdateHeader();
    }

    private void UpdateFolderSort(string path, FolderSort sort)
    {
        if (sort == FolderSort.Default)
            folderSorts.Remove(path);
        else
            folderSorts[path] = sort;

        foreach (ExplorerTab tab in tabs.Pages)
            tab.ApplyFolderSort(path);
        SaveSession();
    }

    private void CloseTab(ExplorerTab tab)
    {
        int index = tabs.TabPages.IndexOf(tab);
        if (tabs.PageCount == 1)
            AddTab();
        else if (tab == ActiveTab)
            tabs.SelectedIndex = index == tabs.PageCount - 1 ? index - 1 : index + 1;
        tabs.TabPages.RemoveAt(index);
        tab.Dispose();
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        address.Text = ActiveTab?.CurrentPath ?? "";
        fileFilter.Enabled = fileSearch.Enabled = ActiveTab?.CanSearch == true;
        UpdateSearchResults();
        closeTab.Enabled = ActiveTab is not null;
    }

    private void UpdateSearchResults()
    {
        if (ActiveTab is not { } tab)
        {
            statusText.Text = "";
            return;
        }

        if (tab.CanSearch)
            tab.SetSearch(fileFilter.Text, fileSearch.Text);
        statusText.Text = tab.FilteredFileCount is { } count ? $"{tab.Status}  |  검색 결과 {count:N0}개" : tab.Status;
    }
}


