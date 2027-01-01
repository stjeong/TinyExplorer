using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;

namespace TinyExplorer;

internal sealed class ExplorerForm : Form
{
    internal const int DefaultFontSize = 12;
    internal const int MinimumFontSize = 9;
    internal const int MaximumFontSize = 24;
    private readonly ExplorerTabs tabs = new();
    private readonly ContextMenuStrip favoritesMenu = new();
    private readonly ContextMenuStrip addressMenu = new();
    private readonly ContextMenuStrip layoutMenu = new();
    private readonly ToolStripMenuItem detailsLayout = new("Details");
    private readonly ToolStripMenuItem thumbnailLayout = new("Extra Large Icons");
    // A detached window shares its main window's favorites, folder sorts and layouts.
    private readonly HashSet<string> favorites;
    private readonly Icon windowIcon = new(typeof(ExplorerForm), "Assets.TinyExplorer.ico");
    private readonly TextBox address = new()
    {
        AccessibleName = "폴더 경로",
        AutoCompleteMode = AutoCompleteMode.Suggest,
        AutoCompleteSource = AutoCompleteSource.FileSystemDirectories
    };
    // The former menu bar's 파일, 보기 and 도움말; they now open from the tab header's menu.
    private readonly ToolStripMenuItem[] appMenu;
    // The tab header menu's own items, shown above the app menus for the tab that was right-clicked.
    private readonly ToolStripMenuItem closeOtherTabs = new("Close other tabs");
    private readonly ToolStripItem[] tabMenuItems;
    private ExplorerTab? menuTab;
    private readonly ToolStripMenuItem lightTheme = new("Light");
    private readonly ToolStripMenuItem darkTheme = new("Dark");
    private readonly ToolStripMenuItem defaultTheme = new("기본") { ToolTipText = "DeskInfo의 다크 테마 설정을 따릅니다." };
    private readonly CaptionButton minimizeButton = new(CaptionButton.Kind.Minimize);
    private readonly CaptionButton maximizeButton = new(CaptionButton.Kind.Maximize);
    private readonly CaptionButton closeButton = new(CaptionButton.Kind.Close);
    private readonly ToolStripStatusLabel updateText = new() { Visible = false };
    private readonly TextBox fileFilter = new()
    {
        Text = "*.*",
        PlaceholderText = "필터 조건 (*.*)",
        AccessibleName = "파일 필터 조건",
        Enabled = false
    };
    private readonly TextBox fileSearch = new()
    {
        PlaceholderText = "파일 이름 검색",
        AccessibleName = "파일 이름 검색",
        Enabled = false
    };
    // Inside the search box, at its right end: what is searched, with a chevron drawn in its right padding; a
    // click opens the menu to choose the files' names or their contents.
    private readonly Button searchTarget = new()
    {
        Text = "파일명",
        AccessibleName = "검색 대상",
        FlatStyle = FlatStyle.Flat,
        TextAlign = ContentAlignment.MiddleLeft,
        Anchor = AnchorStyles.Right,
        Cursor = Cursors.Hand,
        Enabled = false
    };
    private readonly ContextMenuStrip searchTargetMenu = new();
    // With "종류" chosen, the search box is a combo box: this arrow, or Alt+Down or F4, opens the list of kinds,
    // and a kind can still be typed.
    private readonly Button kindsButton = new()
    {
        AccessibleName = "종류 목록",
        FlatStyle = FlatStyle.Flat,
        Anchor = AnchorStyles.Right,
        Cursor = Cursors.Hand,
        Visible = false,
        TabStop = false
    };
    private readonly ContextMenuStrip kindsMenu = new();
    private readonly ToolStripMenuItem searchNamesItem = new("파일명") { Checked = true };
    private readonly ToolStripMenuItem searchContentsItem = new("내용");
    private readonly ToolStripMenuItem searchKindsItem = new("종류");
    private readonly StatusStrip status = new();
    private readonly TableLayoutPanel navigationBar = new() { Dock = DockStyle.Top, AutoSize = true };
    // Segoe Fluent Icons / MDL2 code points: Back, Forward, Up, Refresh.
    private readonly NavigationButton backButton = new("\uE72B", "뒤로 (Alt+←)");
    private readonly NavigationButton forwardButton = new("\uE72A", "앞으로 (Alt+→)");
    private readonly NavigationButton upButton = new("\uE74A", "위로 (Alt+↑, Ctrl+Backspace)");
    // A DiskSpace shortcut in the Start menu takes over the refresh button's place; F5 still refreshes.
    private static readonly Lazy<string?> DiskSpaceShortcut = new(FindDiskSpaceShortcut);
    private readonly NavigationButton refreshButton = DiskSpaceShortcut.Value is { } diskSpace
        ? new(size => ShellIcons.LoadFile(diskSpace, size), "DiskSpace 실행")
        : new("\uE72C", "새로 고침 (F5)");
    // uNote, when the Start menu has it, left of "보기"; hidden until the background search finds it.
    private readonly NavigationButton uNoteButton = new(
        size => StartMenuApp.Find(StartMenuApp.UNote)?.LoadIcon(size), "uNote 실행 (파일을 끌어다 놓으면 uNote로 열기)") { Visible = false, AllowDrop = true };
    // Control Panel, right before "보기", with control.exe's own icon.
    private static string ControlPanelProgram => Path.Combine(Environment.SystemDirectory, "control.exe");
    private readonly NavigationButton controlPanelButton = new(
        size => ShellIcons.LoadFile(ControlPanelProgram, size), "제어판 실행");
    private readonly FlowLayoutPanel navigationButtons = new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        Anchor = AnchorStyles.Left,
        Margin = Padding.Empty
    };
    private readonly Label addressLabel = new() { Text = "경로", AutoSize = true, Anchor = AnchorStyles.Left };
    // "보기" with a chevron drawn in its right padding; a click opens the layout menu below it.
    private readonly Label layoutLabel = new() { Text = "보기", AutoSize = true, Anchor = AnchorStyles.Left, Cursor = Cursors.Hand };
    // The layout chosen for a folder, for this window's tabs while it is open.
    private readonly Dictionary<string, ListLayout> folderLayouts;
    private readonly TableLayoutPanel addressField;
    private readonly TableLayoutPanel filterField;
    private readonly TableLayoutPanel searchField;
    private readonly ToolStripMenuItem closeTab = new("탭 닫기");
    private readonly ToolStripMenuItem updateItem = new("최신 버전 업데이트");
    private readonly ToolStripMenuItem newWindowItem;
    private readonly ToolStripStatusLabel statusText = new();
    private readonly Stack<RecycledEntry> deletedEntries = new();
    private readonly Dictionary<string, FolderSort> folderSorts;
    private readonly System.Windows.Forms.Timer folderSortCleanupTimer = new() { Interval = 60_000 };
    private DateOnly? lastFolderSortCleanup;
    private Font? configuredFont;
    private int fontSize = DefaultFontSize;
    private bool hideHiddenItems = true;
    // The file list's column order shared by this window's tabs; null keeps the default order.
    private int[]? columnOrder;
    private EntryColumn[] hiddenColumns = ExplorerTab.DefaultHiddenColumns;
    private bool changingFiles;
    private static bool updating;
    private readonly ExplorerWindowContext windows;
    private readonly ExplorerSession? session;
    private readonly bool restoreSession;
    private readonly string? startingPath;
    private const string DockText = "Docking to Main Window";
    // The window this one was detached from by dragging a tab out; null for a main window.
    internal ExplorerForm? MainWindow { get; }
    private readonly ToolStripMenuItem dockTab = new(DockText);
    private ExplorerTab? detachedTab;
    private readonly ActiveFolderWatcher folderWatcher;
    // Cycles the dots after the watched tab's title while its folder keeps changing: 1, 2, 3, 2, 1, ...
    private readonly System.Windows.Forms.Timer changingTimer = new() { Interval = 350 };
    private int changingStep;
    private ExplorerTab? watchedTab;
    private string? watchedPath;
    private ExplorerTab? ActiveTab => tabs.SelectedTab as ExplorerTab;
    private static string AppVersion => Application.ProductVersion.Split('+', 2)[0];

    internal ExplorerForm(ExplorerWindowContext windows, ExplorerSession? session, bool restoreSession, string? startingPath,
        ExplorerForm? mainWindow = null, ExplorerTab? detachedTab = null, Point? location = null)
    {
        MainWindow = mainWindow;
        this.detachedTab = detachedTab;
        favorites = mainWindow?.favorites ?? new(StringComparer.OrdinalIgnoreCase);
        folderSorts = mainWindow?.folderSorts ?? new(StringComparer.OrdinalIgnoreCase);
        folderLayouts = mainWindow?.folderLayouts ?? new(StringComparer.OrdinalIgnoreCase);
        this.windows = windows;
        this.session = session;
        this.restoreSession = restoreSession;
        this.startingPath = startingPath;
        folderWatcher = new ActiveFolderWatcher(this);
        folderWatcher.PendingChanged += ShowFolderChanging;
        changingTimer.Tick += (_, _) =>
        {
            changingStep = (changingStep + 1) % 4;
            tabs.SetChangingDots(watchedTab, ChangingDots);
        };
        Icon = windowIcon;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        if (restoreSession && session?.WindowPosition is { } position)
        {
            var saved = new Point(position.X, position.Y);
            if (Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(saved)))
                location = saved;
        }
        if (location is { } start)
        {
            StartPosition = FormStartPosition.Manual;
            Location = start;
        }
        // The tab header row is the title bar, so the form behind it shows the title bar colour.
        status.SizingGrip = false;
        navigationBar.Dock = DockStyle.None;
        navigationBar.AutoSize = false;

        var file = new ToolStripMenuItem("파일");
        file.DropDownItems.Add(new ToolStripMenuItem("새 탭", null, (_, _) => AddTab(), Keys.Control | Keys.T));
        newWindowItem = new ToolStripMenuItem("새 윈도우로 보기", null, (_, _) => OpenNewWindow(), Keys.Control | Keys.N);
        file.DropDownItems.Add(newWindowItem);
        closeTab.ShortcutKeys = Keys.Control | Keys.W;
        closeTab.Click += (_, _) =>
        {
            if (tabs.PageCount == 1 && ActiveTab?.IsThisPc == true)
                Close();
            else if (ActiveTab is { } tab)
                CloseTab(tab);
        };
        file.DropDownItems.Add(closeTab);
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(new ToolStripMenuItem("종료", null, (_, _) =>
        {
            if (!updating)
                windows.ExitApplication();
        }));
        var view = new ToolStripMenuItem("보기");
        view.DropDownItems.Add(new ToolStripMenuItem("새로 고침", null, (_, _) => ActiveTab?.RefreshCurrentView(), Keys.F5));
        lightTheme.Click += (_, _) => windows.SetThemeChoice(ThemeChoice.Light);
        darkTheme.Click += (_, _) => windows.SetThemeChoice(ThemeChoice.Dark);
        defaultTheme.Click += (_, _) => windows.SetThemeChoice(ThemeChoice.Default);
        view.DropDownItems.Add(new ToolStripMenuItem("테마", null, lightTheme, darkTheme, defaultTheme));
        view.DropDownItems.Add(new ToolStripMenuItem("설정", null, (_, _) => ShowSettings()));
        var help = new ToolStripMenuItem("도움말");
        updateItem.Click += async (_, _) => await CheckForUpdateAsync();
        help.DropDownItems.Add(updateItem);
        help.DropDownItems.Add(new ToolStripMenuItem("윈도우 탐색기 재시작", null, async (_, _) => await RestartWindowsExplorerAsync()));
        help.DropDownItems.Add(new ToolStripMenuItem("정보", null, (_, _) => ShowAbout()));
        appMenu = [file, view, help];
        closeOtherTabs.Click += (_, _) =>
        {
            if (menuTab is { } keep)
                CloseOtherTabs(keep);
        };
        // Posted, so the menu has handed back its borrowed items before the tab leaves this window.
        dockTab.Click += (_, _) => BeginInvoke(() =>
        {
            if (menuTab is { } tab && tabs.TabPages.Contains(tab))
                DockToMainWindow([tab]);
        });
        tabMenuItems = MainWindow is null
            ? [closeOtherTabs, new ToolStripSeparator(), .. appMenu]
            : [dockTab, closeOtherTabs, new ToolStripSeparator(), .. appMenu];

        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        navigationBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        navigationBar.RowStyles.Add(new RowStyle(SizeType.Absolute));
        addressField = CreateField(address);
        filterField = CreateField(fileFilter);
        searchField = CreateField(fileSearch);
        searchField.ColumnCount = 3;
        searchField.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchField.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchField.Controls.Add(kindsButton, 1, 0);
        searchField.Controls.Add(searchTarget, 2, 0);
        navigationButtons.Controls.AddRange([backButton, forwardButton, upButton, refreshButton, uNoteButton, controlPanelButton]);
        backButton.Click += (_, _) => ActiveTab?.GoBack();
        forwardButton.Click += (_, _) => ActiveTab?.GoForward();
        upButton.Click += (_, _) => ActiveTab?.GoUp();
        refreshButton.Click += (_, _) =>
        {
            if (DiskSpaceShortcut.Value is { } shortcut)
                StartDiskSpace(shortcut);
            else
                ActiveTab?.RefreshCurrentView();
        };
        uNoteButton.Click += (_, _) => StartUNote();
        uNoteButton.DragEnter += (_, e) => ShowUNoteDrop(e);
        uNoteButton.DragOver += (_, e) => ShowUNoteDrop(e);
        uNoteButton.DragLeave += (_, _) => uNoteButton.SetDropTarget(false);
        uNoteButton.DragDrop += (_, e) =>
        {
            uNoteButton.SetDropTarget(false);
            // Opened after the drop returns, so the program the files came from is not held up by uNote starting.
            if (DroppedFiles(e.Data) is { Length: > 0 } files)
                BeginInvoke(() => OpenInUNote(files));
        };
        controlPanelButton.Click += (_, _) => StartControlPanel();
        StartMenuApp.Changed += OnStartMenuAppChanged;
        HandleCreated += (_, _) => UpdateUNoteButton();
        // Coming back to the window searches again (at most every 30 seconds), so installing or removing uNote shows.
        Activated += (_, _) =>
        {
            StartMenuApp.Prefetch(StartMenuApp.UNote);
            SyncthingFolders.Refresh();
        };
        navigationBar.Controls.Add(navigationButtons, 0, 0);
        navigationBar.Controls.Add(layoutLabel, 1, 0);
        navigationBar.Controls.Add(addressLabel, 2, 0);
        navigationBar.Controls.Add(addressField, 3, 0);
        navigationBar.Controls.Add(filterField, 4, 0);
        navigationBar.Controls.Add(searchField, 5, 0);
        fileFilter.TextChanged += (_, _) => UpdateSearchResults();
        fileSearch.TextChanged += (_, _) => UpdateSearchResults();
        searchNamesItem.Click += (_, _) => SetSearchTarget(SearchTarget.Names);
        searchContentsItem.Click += (_, _) => SetSearchTarget(SearchTarget.Contents);
        searchKindsItem.Click += (_, _) => SetSearchTarget(SearchTarget.Kinds);
        searchKindsItem.ToolTipText = "symlink, junction, hidden, readonly, empty, folder, image…";
        searchTargetMenu.Items.AddRange([searchNamesItem, searchContentsItem, searchKindsItem]);
        searchTarget.FlatAppearance.BorderSize = 0;
        searchTarget.Click += (_, _) => searchTargetMenu.Show(searchTarget, new Point(0, searchTarget.Height));
        searchTarget.Paint += (_, e) => DrawChevron(e.Graphics, searchTarget);
        foreach ((string name, string description) in FileKinds.List)
        {
            var item = new ToolStripMenuItem(name) { ShortcutKeyDisplayString = description };
            item.Click += (_, _) => ChooseKind(name);
            kindsMenu.Items.Add(item);
        }
        kindsButton.FlatAppearance.BorderSize = 0;
        kindsButton.Click += (_, _) => ShowKindsList();
        kindsButton.Paint += (_, e) => DrawChevron(e.Graphics, kindsButton, centred: true);
        fileSearch.KeyDown += (_, e) =>
        {
            if (searchKindsItem.Checked && e.KeyData is (Keys.Alt | Keys.Down) or Keys.F4)
            {
                e.SuppressKeyPress = true;
                ShowKindsList();
            }
        };
        // The toolbar's empty space moves the window, like the title bar above it.
        navigationBar.MouseDown += MoveWindowFromToolbar;
        navigationButtons.MouseDown += MoveWindowFromToolbar;

        statusText.Spring = true;
        statusText.TextAlign = ContentAlignment.MiddleLeft;
        updateText.IsLink = false;
        status.Items.AddRange([statusText, updateText]);
        Controls.AddRange([tabs, status]);
        // Laid over the tab control: the address bar between the header row and the pages, and the caption
        // buttons at the right end of the header row.
        Controls.AddRange([navigationBar, minimizeButton, maximizeButton, closeButton]);
        navigationBar.BringToFront();
        foreach (CaptionButton button in new[] { minimizeButton, maximizeButton, closeButton })
            button.BringToFront();
        tabs.Resize += (_, _) => LayoutTitleBar();
        tabs.HandleCreated += (_, _) => LayoutTitleBar();
        tabs.SelectedIndexChanged += (_, _) =>
        {
            UpdateHeader();
            windows.QueueSessionSave();
        };
        tabs.AddTabRequested += () =>
        {
            if (ActiveTab is { CanSearch: true, CurrentPath: { } path })
                AddTab(new TreeState(path, [path], DirectRoot: path));
            else
                AddTab();
        };
        tabs.CloseTabRequested += CloseTab;
        tabs.FavoritesRequested += ShowFavoritesMenu;
        tabs.PageContextMenuRequested += ShowTabContextMenu;
        tabs.PageOrderChanged += SaveSession;
        tabs.DetachPageRequested += DetachTab;
        var openAddressInTerminal = new IconMenuItem("터미널에서 열기", MenuIcons.Terminal);
        openAddressInTerminal.Click += (_, _) => OpenAddressInTerminal();
        var deleteAddressFolder = new ToolStripMenuItem("삭제");
        deleteAddressFolder.Click += (_, _) =>
        {
            if (!changingFiles)
                DeleteAddressFolder();
        };
        addressMenu.Items.AddRange([openAddressInTerminal, deleteAddressFolder]);
        // Only an ordinary folder can be deleted: not "This PC", a drive or share root, or a missing path.
        addressMenu.Opening += (_, _) => deleteAddressFolder.Enabled =
            ParseAddress(address.Text.Trim()) is { } path && Path.GetDirectoryName(path) is not null && Directory.Exists(path);
        addressLabel.ContextMenuStrip = addressMenu;
        addressLabel.Cursor = Cursors.Hand;
        addressLabel.MouseEnter += (_, _) => SetAddressLabelHover(true);
        addressLabel.MouseLeave += (_, _) => SetAddressLabelHover(false);
        addressMenu.Closed += (_, _) => SetAddressLabelHover(addressLabel.ClientRectangle.Contains(addressLabel.PointToClient(MousePosition)));

        detailsLayout.Click += (_, _) => ActiveTab?.SetLayout(ListLayout.Details);
        thumbnailLayout.Click += (_, _) => ActiveTab?.SetLayout(ListLayout.Thumbnails);
        layoutMenu.Items.AddRange([detailsLayout, thumbnailLayout]);
        layoutMenu.Opening += (_, _) =>
        {
            ListLayout? current = ActiveTab is { CanSearch: true } tab ? tab.ListLayout : null;
            detailsLayout.Enabled = thumbnailLayout.Enabled = current is not null;
            detailsLayout.Checked = current == ListLayout.Details;
            thumbnailLayout.Checked = current == ListLayout.Thumbnails;
        };
        layoutLabel.MouseEnter += (_, _) => SetLayoutLabelHover(true);
        layoutLabel.MouseLeave += (_, _) => SetLayoutLabelHover(false);
        layoutLabel.MouseUp += (_, e) =>
        {
            if (e.Button is MouseButtons.Left or MouseButtons.Right)
                layoutMenu.Show(layoutLabel, new Point(0, layoutLabel.Height));
        };
        layoutMenu.Closed += (_, _) => SetLayoutLabelHover(layoutLabel.ClientRectangle.Contains(layoutLabel.PointToClient(MousePosition)));
        layoutLabel.Paint += (_, e) => DrawChevron(e.Graphics, layoutLabel);
        SetColors();
    }

    private void SetColors()
    {
        BackColor = ExplorerColors.TitleBar;
        ForeColor = ExplorerColors.Text;
        status.BackColor = ExplorerColors.Surface;
        status.ForeColor = ExplorerColors.Text;
        updateText.ForeColor = ExplorerColors.Accent;
        navigationBar.BackColor = ExplorerColors.Chrome;
        foreach (NavigationButton button in navigationButtons.Controls.OfType<NavigationButton>())
            button.BackColor = ExplorerColors.Chrome;
        foreach (CaptionButton button in new[] { minimizeButton, maximizeButton, closeButton })
            button.BackColor = ExplorerColors.TitleBar;
        foreach (TextBox input in new[] { address, fileFilter, fileSearch })
        {
            input.BackColor = ExplorerColors.Surface;
            input.ForeColor = ExplorerColors.Text;
            if (input.Parent is { } field)
                field.BackColor = ExplorerColors.Surface;
        }
        searchTarget.BackColor = kindsButton.BackColor = ExplorerColors.Surface;
        searchTarget.ForeColor = kindsButton.ForeColor = ExplorerColors.Text;
        kindsButton.FlatAppearance.MouseOverBackColor = ExplorerColors.Hover;
        kindsButton.FlatAppearance.MouseDownBackColor = ExplorerColors.Pressed;
        searchTarget.FlatAppearance.MouseOverBackColor = ExplorerColors.Hover;
        searchTarget.FlatAppearance.MouseDownBackColor = ExplorerColors.Pressed;
        SetAddressLabelHover(false);
        SetLayoutLabelHover(false);
        lightTheme.Checked = windows.ThemeChoice == ThemeChoice.Light;
        darkTheme.Checked = windows.ThemeChoice == ThemeChoice.Dark;
        defaultTheme.Checked = windows.ThemeChoice == ThemeChoice.Default;
    }

    // Recolours the open window after the light or dark theme was chosen.
    internal void ApplyTheme()
    {
        SetColors();
        ExplorerColors.ApplyWindowFrame(this);
        foreach (TextBox input in new[] { address, fileFilter, fileSearch })
            ExplorerColors.ApplyEditTheme(input);
        foreach (ExplorerTab tab in tabs.Pages)
            tab.ApplyTheme();
        Invalidate(invalidateChildren: true);
    }

    private SearchTarget CurrentSearchTarget => searchContentsItem.Checked ? SearchTarget.Contents
        : searchKindsItem.Checked ? SearchTarget.Kinds : SearchTarget.Names;

    private void SetSearchTarget(SearchTarget target)
    {
        searchNamesItem.Checked = target == SearchTarget.Names;
        searchContentsItem.Checked = target == SearchTarget.Contents;
        searchKindsItem.Checked = target == SearchTarget.Kinds;
        searchTarget.Text = target switch
        {
            SearchTarget.Contents => searchContentsItem.Text,
            SearchTarget.Kinds => searchKindsItem.Text,
            _ => searchNamesItem.Text
        };
        kindsButton.Visible = target == SearchTarget.Kinds;
        fileSearch.PlaceholderText = fileSearch.AccessibleName = target switch
        {
            SearchTarget.Contents => "파일 내용 검색",
            SearchTarget.Kinds => "종류 (symlink, hidden, 폴더…)",
            _ => "파일 이름 검색"
        };
        UpdateSearchResults();
        fileSearch.Focus();
    }

    // Opens the kinds below the search box, the one typed checked.
    private void ShowKindsList()
    {
        if (!fileSearch.Enabled)
            return;
        string typed = fileSearch.Text.Trim();
        foreach (ToolStripMenuItem item in kindsMenu.Items.OfType<ToolStripMenuItem>())
            item.Checked = string.Equals(item.Text, typed, StringComparison.OrdinalIgnoreCase);
        MenuLayout.ApplyDpi(kindsMenu, Font, DeviceDpi);
        kindsMenu.Show(searchField, new Point(0, searchField.Height));
    }

    private void ChooseKind(string name)
    {
        fileSearch.Text = name;
        fileSearch.Focus();
        fileSearch.Select(name.Length, 0);
    }

    // A "v" in the control's right padding (or its middle), in its text colour.
    private void DrawChevron(Graphics graphics, Control label, bool centred = false)
    {
        int width = ScalePixels(8, DeviceDpi);
        int height = Math.Max(1, width / 2);
        int right = centred ? (label.Width - width) / 2 : label.Width - label.Padding.Right + ScalePixels(4, DeviceDpi);
        int top = (label.Height - height) / 2;
        using var pen = new Pen(label.Enabled ? label.ForeColor : ExplorerColors.DisabledText, Math.Max(1f, DeviceDpi / 96f));
        System.Drawing.Drawing2D.SmoothingMode previous = graphics.SmoothingMode;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.DrawLines(pen, [new Point(right, top), new Point(right + width / 2, top + height), new Point(right + width, top)]);
        graphics.SmoothingMode = previous;
    }

    private void SetLayoutLabelHover(bool hover)
    {
        hover |= layoutMenu.Visible;
        layoutLabel.BackColor = hover ? ExplorerColors.Selection : Color.Transparent;
        layoutLabel.ForeColor = hover
            ? SystemInformation.HighContrast ? ExplorerColors.SelectionText : ExplorerColors.Accent
            : ExplorerColors.Text;
    }

    private static TableLayoutPanel CreateField(TextBox input)
    {
        var field = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1, RowCount = 1
        };
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        field.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        input.AutoSize = false;
        input.BorderStyle = BorderStyle.None;
        input.Margin = Padding.Empty;
        field.Controls.Add(input, 0, 0);
        field.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, field.ClientRectangle,
            input.Focused ? ExplorerColors.Accent : ExplorerColors.Border, ButtonBorderStyle.Solid);
        input.GotFocus += (_, _) => field.Invalidate();
        input.LostFocus += (_, _) => field.Invalidate();
        return field;
    }

    protected override void OnLoad(EventArgs e)
    {
        foreach (string path in MainWindow is null ? session?.Favorites ?? [] : [])
        {
            if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path))
                favorites.Add(Path.TrimEndingDirectorySeparator(path));
        }
        tabs.SetFavoriteCount(favorites.Count);
        if (MainWindow is null && session?.FolderSorts is { } savedSorts)
        {
            foreach (var (path, sort) in savedSorts)
            {
                if (Enum.IsDefined(sort.Column))
                    folderSorts[path] = sort;
            }
        }
        lastFolderSortCleanup = session?.LastFolderSortCleanup;
        hideHiddenItems = session?.HideHiddenItems ?? true;
        columnOrder = session?.ColumnOrder;
        if (session?.HiddenColumns is { } hidden)
            hiddenColumns = hidden.Where(column => Enum.IsDefined(column) && column != EntryColumn.Name).ToArray();
        int savedFontSize = session?.FontSize ?? DefaultFontSize;
        SetExplorerFont(savedFontSize is >= MinimumFontSize and <= MaximumFontSize ? savedFontSize : DefaultFontSize);
        ClientSize = new Size(ScalePixels(1000, DeviceDpi), ScalePixels(625, DeviceDpi));
        if (detachedTab is { } detached)
        {
            detachedTab = null;
            AdoptTab(detached, hideHiddenItems);
        }
        else if (!restoreSession && startingPath is not null && Path.IsPathFullyQualified(startingPath) && Directory.Exists(startingPath))
        {
            AddTab(new TreeState(startingPath, [startingPath], DirectRoot: startingPath));
        }
        else if (restoreSession && session is { Tabs.Length: > 0 })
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
        if (updating && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;
        // The shell's progress window belongs to this one and would close with it, mid-copy.
        if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && ShellFileOperation.IsRunning(Handle))
        {
            e.Cancel = true;
            // A shell operation can hang for good (it retries a broken symbolic link forever), and its thread keeps
            // TinyExplorer running even after every window closed; force quitting ends the process.
            if (MessageForm.Show(this, "파일 복사·이동·삭제가 아직 진행 중입니다.\n작업이 끝난 뒤에 창을 닫아 주세요.\n\n" +
                    "강제 종료하면 진행 중인 작업이 중간에 끊기고 TinyExplorer가 바로 종료됩니다.", "TinyExplorer",
                    MessageBoxIcon.Information, ("확인", DialogResult.OK), ("강제 종료", DialogResult.Abort)) == DialogResult.Abort)
                windows.ForceExit();
        }
        if (!e.Cancel)
            windows.SaveLastWindow(this);
    }

    internal void ApplyStartupInputMode(StartupInputMode mode) => mode.Apply(address.Handle);

    internal void SetAvailableUpdate(Version? version)
    {
        // The title shows only on the taskbar now, so the notice also goes to the status bar.
        Text = version is null
            ? $"TinyExplorer v{AppVersion}"
            : $"TinyExplorer v{AppVersion} · 최신 버전 v{version} 사용 가능";
        updateText.Text = version is null ? "" : $"최신 버전 v{version} 사용 가능 (탭 메뉴 › 도움말 › 최신 버전 업데이트)";
        updateText.Visible = version is not null;
    }

    private const int NcCalcSize = 0x0083; // WM_NCCALCSIZE
    private const int NcHitTest = 0x0084; // WM_NCHITTEST
    private const int ClientHit = 1, CaptionHit = 2, SystemMenuHit = 3, TopHit = 12, TopLeftHit = 13, TopRightHit = 14;

    // Resize edge plus padded border, which a maximized window hangs off the screen by.
    private int FrameThickness =>
        GetSystemMetricsForDpi(32 /* SM_CXSIZEFRAME */, (uint)DeviceDpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, (uint)DeviceDpi);

    private int TopResizeBorder => WindowState == FormWindowState.Maximized ? 0 : FrameThickness;

    // The window keeps its sizing frame and shadow but gives the caption to the client area, where the tab
    // header row takes its place.
    protected override void WndProc(ref Message m)
    {
        // Releasing Alt after an image preview should not enter the window's menu mode.
        const int SystemCommand = 0x0112, KeyMenu = 0xF100; // WM_SYSCOMMAND, SC_KEYMENU
        if (m.Msg == SystemCommand && ((int)m.WParam & 0xFFF0) == KeyMenu && m.LParam == 0 && ImagePreview.SuppressKeyMenu)
            return;

        if (DeskInfoTheme.IsSetCurrentTheme(m))
        {
            windows.OnDeskInfoTheme(m.WParam != 0, m.LParam);
            return;
        }

        if (m.Msg == SystemCommand && ((int)m.WParam & 0xFFF0) == DockCommand && MainWindow is not null)
        {
            BeginInvoke(() => DockToMainWindow(tabs.Pages.ToArray()));
            return;
        }

        // The program's icon left of the tabs is the window's system-menu icon: double-clicking it quits, as with
        // the icon of a classic title bar. A single click does nothing, so the menu does not catch the second click.
        // Dragging it moves the window, as the rest of the header row does.
        const int NonClientLeftButtonDown = 0x00A1, NonClientLeftButtonDoubleClick = 0x00A3; // WM_NCLBUTTONDOWN, WM_NCLBUTTONDBLCLK
        if (m.WParam == SystemMenuHit && m.Msg is NonClientLeftButtonDown or NonClientLeftButtonDoubleClick)
        {
            if (m.Msg == NonClientLeftButtonDoubleClick && !updating)
                BeginInvoke(windows.ExitApplication);
            else if (m.Msg == NonClientLeftButtonDown &&
                DragDetect(Handle, new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)))))
            {
                m.WParam = CaptionHit;
                base.WndProc(ref m);
            }
            return;
        }

        // The drawn title bar of a detached window opens the system menu, which holds the docking command.
        const int NonClientRightButtonDown = 0x00A4, NonClientRightButtonUp = 0x00A5; // WM_NCRBUTTONDOWN, WM_NCRBUTTONUP
        if (MainWindow is not null && m.WParam == CaptionHit &&
            m.Msg is NonClientRightButtonDown or NonClientRightButtonUp)
        {
            if (m.Msg == NonClientRightButtonUp)
                ShowSystemMenu(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            return;
        }

        // A drive arrived or left (a disk image mounted or ejected, a USB stick): update every tab's drives.
        const int DeviceChange = 0x0219; // WM_DEVICECHANGE
        const int DeviceArrival = 0x8000, DeviceRemoveComplete = 0x8004; // DBT_DEVICEARRIVAL, DBT_DEVICEREMOVECOMPLETE
        if (m.Msg == DeviceChange && (m.WParam == DeviceArrival || m.WParam == DeviceRemoveComplete) && !drivesUpdateQueued)
        {
            drivesUpdateQueued = true;
            BeginInvoke(() =>
            {
                drivesUpdateQueued = false;
                foreach (ExplorerTab tab in tabs.Pages)
                    tab.UpdateDrives();
            });
        }

        const int ClipboardUpdate = 0x031D; // WM_CLIPBOARDUPDATE
        if (m.Msg == ClipboardUpdate)
            SyncCutMarks();

        if (m.Msg == NcCalcSize && m.WParam != 0)
        {
            var before = Marshal.PtrToStructure<NativeRect>(m.LParam);
            base.WndProc(ref m);
            var after = Marshal.PtrToStructure<NativeRect>(m.LParam);
            after.Top = before.Top + (IsZoomed(Handle) ? FrameThickness : 0);
            Marshal.StructureToPtr(after, m.LParam, false);
            return;
        }

        base.WndProc(ref m);
        if (m.Msg == NcHitTest && m.Result == ClientHit)
        {
            Point location = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            int border = TopResizeBorder;
            if (location.Y < border)
                m.Result = location.X < border * 2 ? TopLeftHit : location.X >= ClientSize.Width - border * 2 ? TopRightHit : TopHit;
            else if (location.Y < tabs.Top + tabs.HeaderBottom)
                m.Result = location.X < tabs.Left + tabs.IconWidth ? SystemMenuHit : CaptionHit;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Recalculate the frame now that WM_NCCALCSIZE drops the caption.
        SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x0020 | 0x0002 | 0x0001 | 0x0004 | 0x0010);
        // Cut items stay dimmed only while the clipboard still holds them.
        AddClipboardFormatListener(Handle);
        DeskInfoTheme.Accept(Handle);
        ExplorerColors.ApplyWindowFrame(this);
        if (MainWindow is not null)
        {
            // The title bar's right-click menu is the system menu.
            nint menu = GetSystemMenu(Handle, false);
            InsertMenu(menu, 0, ByPosition, DockCommand, DockText);
            InsertMenu(menu, 1, ByPosition | MenuSeparator, 0, null);
        }
    }

    private void ShowSystemMenu(Point screen)
    {
        const uint RightButton = 0x0002, ReturnCommand = 0x0100; // TPM_RIGHTBUTTON, TPM_RETURNCMD
        Activate();
        int command = TrackPopupMenuEx(GetSystemMenu(Handle, false), RightButton | ReturnCommand, screen.X, screen.Y, Handle, 0);
        if (command != 0)
            PostMessage(Handle, 0x0112 /* WM_SYSCOMMAND */, command, 0);
    }

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    private const int DockCommand = 0x0110; // below 0xF000, with the low four bits clear, as WM_SYSCOMMAND needs
    private const uint ByPosition = 0x0400, MenuSeparator = 0x0800; // MF_BYPOSITION, MF_SEPARATOR

    [DllImport("user32.dll")]
    private static extern nint GetSystemMenu(nint window, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll", EntryPoint = "InsertMenuW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InsertMenu(nint menu, uint position, uint flags, nint id, string? text);

    protected override void OnHandleDestroyed(EventArgs e)
    {
        RemoveClipboardFormatListener(Handle);
        base.OnHandleDestroyed(e);
    }

    private void SyncCutMarks()
    {
        try
        {
            CutMarks.SyncWithClipboard(IsCutOnClipboard(), Clipboard.GetFileDropList().OfType<string>());
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open; the next change notice tries again.
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(nint window);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        maximizeButton.Invalidate();
        maximizeButton.AccessibleName = WindowState == FormWindowState.Maximized ? "이전 크기로 복원" : "최대화";
        LayoutTitleBar();
    }

    private bool layingOutTitleBar;
    private bool drivesUpdateQueued;

    // A shortcut named DiskSpace (spaces and case ignored) in the user's or the common Start menu.
    private static string? FindDiskSpaceShortcut()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        ];
        foreach (string root in roots.Where(Directory.Exists))
        {
            try
            {
                string? found = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories)
                    .FirstOrDefault(path => string.Equals(Path.GetFileNameWithoutExtension(path).Replace(" ", ""),
                        "DiskSpace", StringComparison.OrdinalIgnoreCase));
                if (found is not null)
                    return found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable Start menu folder just means no DiskSpace button.
            }
        }
        return null;
    }

    private void StartDiskSpace(string shortcut)
    {
        if (RunningProgram.BringToFront("DiskSpace"))
            return;
        try
        {
            // Opening the shortcut keeps its own arguments and working folder.
            using var process = Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"DiskSpace를 실행할 수 없습니다.\n{ex.Message}", "DiskSpace",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnStartMenuAppChanged(string name)
    {
        if (!string.Equals(name, StartMenuApp.UNote, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(UpdateUNoteButton);
        }
        catch (InvalidOperationException)
        {
            // The window closed while the search ran.
        }
    }

    private void UpdateUNoteButton()
    {
        if (IsDisposed)
            return;
        bool found = StartMenuApp.Find(StartMenuApp.UNote) is not null;
        if (found)
            uNoteButton.ApplyDpi(DeviceDpi); // loads the icon of the app found
        uNoteButton.Visible = found;
    }

    private void StartControlPanel()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(ControlPanelProgram) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"제어판을 실행할 수 없습니다.\n{ex.Message}", "제어판",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void StartUNote()
    {
        if (RunningProgram.BringToFront(StartMenuApp.UNote))
            return;
        if (StartMenuApp.Find(StartMenuApp.UNote) is not { } uNote)
        {
            UpdateUNoteButton();
            return;
        }
        try
        {
            uNote.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"uNote를 실행할 수 없습니다.\n{ex.Message}", "uNote",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Files only: uNote is a text editor, so dropped folders are left out.
    private static string[] DroppedFiles(IDataObject? data) =>
        data?.GetData(DataFormats.FileDrop) is string[] paths ? paths.Where(File.Exists).ToArray() : [];

    // Copy, never Move: a source that sees Move deletes what was dragged once the drop is done.
    private void ShowUNoteDrop(DragEventArgs e)
    {
        bool accepted = DroppedFiles(e.Data).Length > 0;
        e.Effect = !accepted ? DragDropEffects.None
            : (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
            : e.AllowedEffect & DragDropEffects.Link;
        uNoteButton.SetDropTarget(e.Effect != DragDropEffects.None);
    }

    private void OpenInUNote(string[] files)
    {
        if (StartMenuApp.Find(StartMenuApp.UNote) is not { } uNote)
        {
            UpdateUNoteButton();
            return;
        }
        try
        {
            foreach (string file in files)
                uNote.Open(file);
        }
        catch (Exception ex) when (ex is Win32Exception or COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"uNote로 열 수 없습니다.\n{ex.Message}", "uNote",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void MoveWindowFromToolbar(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
            MoveWithMouse();
    }

    private void MoveWithMouse()
    {
        // Hand the press to Windows as a title bar press, so it moves (and snaps) the window.
        const int NonClientLeftButtonDown = 0x00A1; // WM_NCLBUTTONDOWN
        Point screen = Cursor.Position;
        ReleaseCapture();
        SendMessage(Handle, NonClientLeftButtonDown, CaptionHit, (screen.Y << 16) | (screen.X & 0xFFFF));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    // Waits while the left button is held: true once the mouse leaves the drag rectangle around point (in screen
    // coordinates), false when the button is released first.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DragDetect(nint window, Point point);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    private void LayoutTitleBar()
    {
        // Moving the toolbar resizes the tab control's pages, which raises Resize again.
        if (tabs.Width <= 0 || layingOutTitleBar)
            return;

        layingOutTitleBar = true;
        try
        {
            ArrangeTitleBar();
        }
        finally
        {
            layingOutTitleBar = false;
        }
    }

    private void ArrangeTitleBar()
    {

        int header = tabs.Top + tabs.HeaderBottom;
        int right = ClientSize.Width;
        int border = TopResizeBorder;
        foreach (CaptionButton button in new[] { closeButton, maximizeButton, minimizeButton })
        {
            right -= button.Width;
            button.SetBounds(right, 0, button.Width, header);
            button.TopResizeBorder = border;
        }
        // Keep room to grab the title bar between the last tab and the caption buttons.
        tabs.ReservedRight = ClientSize.Width - right + ScalePixels(48, DeviceDpi);
        tabs.TopResizeBorder = border;
        int toolbarHeight = (int)navigationBar.RowStyles[0].Height + navigationBar.Padding.Vertical;
        navigationBar.SetBounds(tabs.Left, header, tabs.Width, toolbarHeight);
        tabs.ToolbarHeight = toolbarHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private void ShowAbout()
    {
        string program = Environment.ProcessPath ?? Application.ExecutablePath;
        using (var about = new AboutForm(AppVersion, program, Font))
        {
            about.ShowDialog(this);
            if (!about.OpenFolderRequested)
                return;
        }
        OpenProgramFolder(program);
    }

    // Shows the program's folder in a tab with the program selected, as "TinyExplorer.exe --add" does, or in
    // Windows Explorer when this app cannot read the folder.
    private void OpenProgramFolder(string program)
    {
        string folder = Path.GetDirectoryName(program)!;
        try
        {
            using (var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator())
                entries.MoveNext();
            windows.OpenFolderTab(program);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows Explorer gets a try below.
        }

        try
        {
            var explorer = new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            explorer.ArgumentList.Add(folder);
            using var process = Process.Start(explorer);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"폴더를 열 수 없습니다.\n{folder}\n{ex.Message}", "TinyExplorer 정보",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenNewWindow()
    {
        if (!updating)
            windows.OpenWindow(this, ActiveTab is { CanSearch: true } tab ? tab.CurrentPath : null);
    }

    private async Task CheckForUpdateAsync()
    {
        if (updating)
            return;

        updating = true;
        newWindowItem.Enabled = updateItem.Enabled = false;
        string? directory = null;
        bool closeForUpdate = false;
        try
        {
            bool packaged = ExplorerUpdate.IsPackaged;
            Version installed = typeof(ExplorerForm).Assembly.GetName().Version!;
            statusText.Text = "GitHub에서 최신 버전을 확인하는 중…";
            ExplorerUpdate? update = await ExplorerUpdate.FindLatestAsync(installed, packaged);
            if (update is null)
            {
                MessageForm.Show(this, "이미 최신 버전을 사용 중입니다.", "TinyExplorer 업데이트",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string installNote = packaged
                ? "Windows 관리자 승인 후 실행 중인 모든 TinyExplorer 창을 닫고 앱을 다시 실행합니다."
                : "파일을 내려받은 뒤 실행 중인 모든 TinyExplorer 창을 닫고 업데이트한 후 앱을 다시 실행합니다.";
            if (MessageForm.Show(this, $"TinyExplorer v{update.Version}으로 업데이트하시겠습니까?\n\n{installNote}",
                    "TinyExplorer 업데이트", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            directory = Path.Combine(Path.GetTempPath(), $"TinyExplorer-update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            statusText.Text = "업데이트 파일을 다운로드하는 중…";
            string path = await update.DownloadAsync(directory);
            statusText.Text = "업데이트를 설치하는 중…";
            if (packaged)
            {
                string appId = ExplorerUpdate.GetPackageAppId();
                await update.InstallMsixAsync(path);
                await ExplorerUpdate.CloseOtherInstancesAsync();
                ExplorerUpdate.StartMsixRestart(appId);
            }
            else
            {
                string workDirectory = directory;
                await Task.Run(() => ExplorerUpdate.PrepareZipInstall(workDirectory, path));
                await ExplorerUpdate.CloseOtherInstancesAsync();
                ExplorerUpdate.StartZipInstall(workDirectory);
                directory = null;
            }
            closeForUpdate = true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user canceled the Windows elevation prompt.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or Win32Exception or OperationCanceledException or JsonException or InvalidOperationException)
        {
            MessageForm.Show(this, ex.Message, "업데이트 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (directory is not null)
            {
                try { Directory.Delete(directory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            updating = false;
            newWindowItem.Enabled = updateItem.Enabled = true;
            UpdateSearchResults();
        }
        if (closeForUpdate)
            windows.ExitApplication();
    }

    private void SaveSession() => windows.SaveSession();

    internal ExplorerSession CaptureSession()
    {
        var states = tabs.Pages.Select(tab => tab.CaptureTreeState()).ToArray();
        Point location = WindowState == FormWindowState.Normal ? Location : RestoreBounds.Location;
        var position = new WindowPosition(location.X, location.Y);
        return new ExplorerSession(states, tabs.SelectedIndex, fontSize, hideHiddenItems,
            new Dictionary<string, FolderSort>(folderSorts, StringComparer.OrdinalIgnoreCase),
            lastFolderSortCleanup, position, [.. favorites], ColumnOrder: columnOrder,
            HiddenColumns: hiddenColumns,
            DarkTheme: ExplorerColors.DarkTheme, Theme: windows.ThemeChoice);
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
        {
            folderWatcher.Dispose();
            changingTimer.Dispose();
            folderSortCleanupTimer.Dispose();
            favoritesMenu.Dispose();
            addressMenu.Dispose();
            layoutMenu.Dispose();
            searchTargetMenu.Dispose();
            kindsMenu.Dispose();
            StartMenuApp.Changed -= OnStartMenuAppChanged;
        }
        base.Dispose(disposing);
        if (disposing)
        {
            windowIcon.Dispose();
            configuredFont?.Dispose();
        }
    }

    private void ShowSettings()
    {
        bool? startWithWindows = null;
        try
        {
            startWithWindows = StartupRegistration.IsEnabled();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            MessageBox.Show(this, $"시작 프로그램 설정을 읽을 수 없습니다.\n{ex.Message}",
                "설정", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        bool? openFolders = null;
        try
        {
            openFolders = FolderOpenRegistration.IsEnabled();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            MessageBox.Show(this, $"폴더 열기 설정을 읽을 수 없습니다.\n{ex.Message}",
                "설정", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        using var settings = new SettingsForm(Font, fontSize, hideHiddenItems, startWithWindows, openFolders);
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
        if (startWithWindows is { } previous && previous != settings.RunAtStartup)
        {
            try
            {
                StartupRegistration.SetEnabled(settings.RunAtStartup);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException or InvalidOperationException)
            {
                MessageBox.Show(this, $"시작 프로그램 설정을 저장할 수 없습니다.\n{ex.Message}",
                    "설정", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        if (openFolders is { } wasOpening && wasOpening != settings.OpenFolders)
        {
            try
            {
                FolderOpenRegistration.SetEnabled(settings.OpenFolders);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
            {
                MessageBox.Show(this, $"폴더 열기 설정을 저장할 수 없습니다.\n{ex.Message}",
                    "설정", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void SetExplorerFont(int points)
    {
        // WinForms draws point sizes at the process's system DPI and only rescales them on WM_DPICHANGED.
        // A window created on a monitor at another DPI (a second monitor, or a scale changed after the app
        // started, as a new window from Ctrl+N often is) gets no such message, so size the first font for
        // the window's DPI here. Later calls preserve the scale WinForms applied since.
        float size = configuredFont is null
            ? points * (float)DeviceDpi / GetDpiForSystem()
            : Font.SizeInPoints * points / fontSize;
        var font = new Font(Font.FontFamily, size, Font.Style, GraphicsUnit.Point);
        // Child controls can retain the previous ambient font during native layout.
        Font = font;
        configuredFont = font;
        fontSize = points;
        ApplyDpi(DeviceDpi);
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
        // Ctrl+L puts the cursor in the path box with the path selected, as in Windows Explorer.
        if (keyData == (Keys.Control | Keys.L))
        {
            address.Focus();
            address.SelectAll();
            return true;
        }

        // The menus are no longer on a menu bar, so their shortcuts are dispatched here.
        if (FindShortcut(appMenu, keyData) is { } shortcut)
        {
            shortcut.PerformClick();
            return true;
        }

        // Ctrl+F4 closes the tab like Ctrl+W, the close tab item's own shortcut.
        if (keyData == (Keys.Control | Keys.F4))
        {
            closeTab.PerformClick();
            return true;
        }

        if (keyData == (Keys.Control | Keys.C) && ActiveTab?.TryCopySelection() == true)
            return true;

        if (keyData == (Keys.Control | Keys.X) && ActiveTab?.TryCutSelection() == true)
            return true;

        if (keyData == (Keys.Control | Keys.V) && ActiveTab is { CanPaste: true, CurrentPath: { } destination })
        {
            if (!changingFiles)
                _ = PasteFilesAsync(destination);
            return true;
        }

        // Enter in the search box searches this folder and all the folders below it.
        if (keyData == Keys.Enter && fileSearch.Focused && ActiveTab is { } searched)
        {
            searched.SearchSubfolders(fileFilter.Text, fileSearch.Text, CurrentSearchTarget);
            return true;
        }

        if (keyData == Keys.Enter && address.Focused)
        {
            OpenAddress();
            return true;
        }

        // Ctrl+Backspace too, except in a text box (the address, filter or search box, or a name being edited),
        // where it erases the word before the caret.
        if ((keyData == (Keys.Alt | Keys.Up) || (keyData == (Keys.Control | Keys.Back) && !IsTextBoxFocused())) &&
            ActiveTab?.CanSearch == true)
        {
            ActiveTab.GoUp();
            return true;
        }

        if (keyData is (Keys.Alt | Keys.Left) or (Keys.Alt | Keys.Right) && ActiveTab is { } historyTab)
        {
            if (keyData == (Keys.Alt | Keys.Left))
                historyTab.GoBack();
            else
                historyTab.GoForward();
            return true;
        }

        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab) &&
            tabs.MoveSelection((keyData & Keys.Shift) != 0))
            return true;

        // Delete in the folder tree removes the selected folder, with everything in it. With Ctrl, here and in the
        // list, the items do not go to the Recycle Bin.
        bool permanent = keyData == (Keys.Control | Keys.Delete);
        if ((keyData == Keys.Delete || permanent) && ActiveTab is { IsTreeFocused: true, CanSearch: true, CurrentPath: { } folder })
        {
            if (!changingFiles)
                _ = DeleteFolderAsync(folder, permanent);
            return true;
        }

        if ((keyData == Keys.Delete || permanent) && ActiveTab is { } tab &&
            tab.GetFocusedListSelection() is { Length: > 0 } entries)
        {
            if (!changingFiles)
                _ = DeleteEntriesAsync(tab, entries, permanent);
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

    // The copy or move runs on its own thread (see ShellFileOperation.RunAsync); only reading the clipboard
    // is guarded by changingFiles, so other files can be pasted or deleted meanwhile.
    private async Task PasteFilesAsync(string destination)
    {
        changingFiles = true;
        try
        {
            string[] sources = Clipboard.GetFileDropList().OfType<string>().ToArray();
            // A path from the other side of a Remote Desktop connection comes with virtual files that hold the
            // contents. Paste those even when this PC has a file at the same path: that is another file.
            if (sources.Length > 0 && ShellPaste.ClipboardHasVirtualFiles() && (!ShellPaste.ClipboardHasFileList() ||
                !sources.Any(source => File.Exists(source) || Directory.Exists(source))))
                sources = [];
            if (sources.Length == 0 && ShellPaste.ClipboardHasVirtualFiles())
            {
                // Files copied inside a Remote Desktop session; the shell copies them with its own progress UI
                // and the folder watcher refreshes the view as they arrive.
                // The shell refuses some of these clipboards; then the files are read here.
                string[] pasted = VirtualFilePaste.ReadEntries() is { } entries
                    ? VirtualFilePaste.TopLevelPaths(destination, entries)
                    : [];
                if (!ShellPaste.TryPasteInto(destination, Handle))
                    _ = PasteVirtualFilesAsync(destination);
                else if (pasted.Length > 0)
                    _ = SelectWhenPastedAsync(destination, pasted);
                return;
            }

            if (sources.Length == 0)
            {
                ActiveTab?.ShowNotice("클립보드에 붙여넣을 파일이 없습니다.");
                return;
            }

            bool move = IsCutOnClipboard();
            if (move)
            {
                // Moving an item into the folder it is already in changes nothing.
                sources = sources.Where(source => !string.Equals(Path.GetDirectoryName(source), destination,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            if (sources.Length == 0)
                return;

            changingFiles = false;
            string[] created;
            if (move)
            {
                string[] folders = sources.Where(Directory.Exists).ToArray();
                if (await FileTransfer.RunAsync(this, sources, destination, move: true) is not { } moved || IsDisposed)
                    return;
                created = moved;
                // A tab on a folder that moved away (or inside one) leaves it, as when it is deleted.
                foreach (string folder in folders.Where(folder => !Directory.Exists(folder)))
                {
                    foreach (ExplorerTab tab in tabs.Pages)
                        tab.RemoveDeletedFolder(folder);
                }
                // Like Explorer, cut items are pasted once: the clipboard no longer points at them. Only while it
                // still holds these items: something else may have been cut or copied during a long move.
                if (sources.All(source => !File.Exists(source) && !Directory.Exists(source)) &&
                    Clipboard.GetFileDropList().OfType<string>().Intersect(sources, StringComparer.OrdinalIgnoreCase).Any())
                    Clipboard.Clear();
                foreach (string source in sources)
                    RefreshContainingFolder(source);
            }
            else
            {
                if (await FileTransfer.RunAsync(this, sources, destination, move: false) is not { } copied || IsDisposed)
                    return;
                created = copied;
            }

            ShowPasted(destination, created);
        }
        catch (Exception ex) when (ex is ExternalException or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message, "붙여넣기", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            changingFiles = false;
        }
    }

    private async Task PasteVirtualFilesAsync(string destination)
    {
        ExplorerTab? tab = ActiveTab;
        try
        {
            VirtualFilePaste.Entry[]? entries = VirtualFilePaste.ReadEntries();
            if (entries is null || entries.Length == 0)
            {
                tab?.ShowNotice("붙여넣기 실패: 클립보드에서 파일 목록을 읽을 수 없습니다.");
                return;
            }

            var existing = entries.Where(entry => !entry.IsDirectory &&
                File.Exists(VirtualFilePaste.TargetPath(destination, entry))).ToArray();
            var skip = new HashSet<int>();
            if (existing.Length > 0)
            {
                string names = string.Join("\n", existing.Take(10).Select(entry => entry.RelativePath)) +
                    (existing.Length > 10 ? $"\n… 외 {existing.Length - 10}개" : "");
                DialogResult answer = MessageBox.Show(this,
                    $"같은 이름의 파일이 {existing.Length}개 있습니다. 덮어쓸까요?\n\n{names}\n\n" +
                    "[예] 덮어쓰기   [아니요] 건너뛰기   [취소] 붙여넣기 취소",
                    "붙여넣기", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel)
                    return;
                if (answer == DialogResult.No)
                    skip.UnionWith(existing.Select(entry => entry.Index));
            }

            var progress = new Progress<string>(text => tab?.ShowNotice(text));
            string[] created = await VirtualFilePaste.CopyAsync(destination, skip, progress);
            tab?.ShowNotice($"붙여넣기 완료: {created.Length}개 항목");
            ShowPasted(destination, created);
        }
        catch (Exception ex) // nobody awaits this task, so an error not shown here would be lost
        {
            tab?.ShowNotice("붙여넣기 실패");
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message, "붙여넣기", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Each tab showing the folder reads it again with the pasted items selected, as in Windows Explorer.
    private void ShowPasted(string destination, string[] created)
    {
        foreach (ExplorerTab tab in tabs.Pages)
        {
            if (string.Equals(tab.CurrentPath, destination, StringComparison.OrdinalIgnoreCase))
                tab.RefreshCurrentView(created);
        }
    }

    // The shell's paste of virtual files can go on with its own progress window after the verb returns, so the
    // items are selected once they are all there (or, after a cancel or a failure, those that came).
    private async Task SelectWhenPastedAsync(string destination, string[] paths)
    {
        long giveUp = Environment.TickCount64 + 10 * 60 * 1000;
        while (!paths.All(Path.Exists) && Environment.TickCount64 < giveUp && !IsDisposed)
            await Task.Delay(300);
        string[] arrived = paths.Where(Path.Exists).ToArray();
        if (!IsDisposed && arrived.Length > 0)
            ShowPasted(destination, arrived);
    }

    private static bool IsCutOnClipboard() =>
        Clipboard.GetData("Preferred DropEffect") is MemoryStream { Length: >= 4 } stream &&
        ((DragDropEffects)BitConverter.ToInt32(stream.ToArray(), 0) & DragDropEffects.Move) != 0;

    private async Task DeleteEntriesAsync(ExplorerTab tab, FileSystemInfo[] entries, bool permanent)
    {
        changingFiles = true;
        try
        {
            string target = entries.Length > 1
                ? $"선택한 항목 {entries.Length:N0}개(폴더의 하위 항목 포함)를"
                : entries[0] is DirectoryInfo
                    ? $"‘{entries[0].Name}’ 폴더와 그 안의 모든 항목을"
                    : $"‘{entries[0].Name}’ 파일을";
            // On a network share, where there is no Recycle Bin, Delete deletes for good after saying so.
            string note = "";
            if (!permanent && !RecycledEntry.HasRecycleBin(entries[0].FullName))
                (permanent, note) = (true, NoRecycleBinNote);
            if (!ConfirmDelete(target, permanent, note))
                return;

            changingFiles = false;
            var failures = new List<string>();
            var needAdministrator = new List<FileSystemInfo>();
            bool movedAny = false;
            bool cancelled = false;
            foreach (FileSystemInfo entry in entries)
            {
                try
                {
                    if (!await TryDeleteAsync(entry.FullName, permanent, asAdministrator: false))
                    {
                        cancelled = true;
                        break;
                    }

                    movedAny = true;
                }
                catch (ElevationRequiredException)
                {
                    needAdministrator.Add(entry);
                }
                catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
                {
                    failures.Add($"{entry.Name} — {ex.Message}");
                }
            }

            // Those only an administrator may delete go together, after one question and one UAC prompt.
            if (!cancelled && needAdministrator.Count > 0 && !IsDisposed)
            {
                string[] paths = needAdministrator.Select(entry => entry.FullName).ToArray();
                RecycledEntry.Outcome[]? outcomes = null;
                try
                {
                    outcomes = await DeleteAsAdministratorAsync(paths, permanent);
                }
                catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
                {
                    failures.AddRange(needAdministrator.Select(entry => $"{entry.Name} — {ex.Message}"));
                }
                for (int index = 0; index < (outcomes?.Length ?? 0); index++)
                {
                    RecycledEntry.Outcome outcome = outcomes![index];
                    if (outcome.Error is { } error)
                    {
                        failures.Add($"{needAdministrator[index].Name} — {error.Message}");
                        continue;
                    }
                    movedAny = true;
                    if (outcome.Recycled is { } recycled)
                        deletedEntries.Push(recycled);
                }
            }

            if (IsDisposed)
                return;
            if (movedAny)
            {
                // This list drops the deleted rows where they are; other tabs on the same folder reload it.
                string[] gone = entries.Select(entry => entry.FullName)
                    .Where(path => !File.Exists(path) && !Directory.Exists(path)).ToArray();
                tab.RemoveListEntries(gone);
                if (tab == ActiveTab)
                    folderWatcher.IgnoreChangesFor(TimeSpan.FromSeconds(1));
                string? folder = Path.GetDirectoryName(entries[0].FullName);
                foreach (ExplorerTab other in tabs.Pages.Where(other => other != tab &&
                    string.Equals(other.CurrentPath, folder, StringComparison.OrdinalIgnoreCase)))
                    other.RefreshFolder();
            }
            if (failures.Count > 0)
            {
                string details = string.Join(Environment.NewLine, failures.Take(8));
                if (failures.Count > 8)
                    details += $"{Environment.NewLine}외 {failures.Count - 8:N0}개";
                MessageBox.Show(this, details, DeleteFailedCaption(permanent),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            changingFiles = false;
        }
    }

    private const string NoRecycleBinNote = "\n\n네트워크 위치에는 휴지통이 없습니다.";

    // target: what is deleted, with its object particle. A permanent delete cannot be undone, so Enter alone
    // does not confirm it.
    private bool ConfirmDelete(string target, bool permanent, string details = "") =>
        MessageBox.Show(this, permanent
                ? $"{target} 완전히 삭제하시겠습니까?{details}\n\n휴지통으로 이동하지 않으며 되돌릴 수 없습니다."
                : $"{target} 휴지통으로 이동하시겠습니까?{details}",
            permanent ? "완전 삭제 확인" : "삭제 확인", MessageBoxButtons.YesNo,
            permanent ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
            permanent ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) == DialogResult.Yes;

    // False when the user cancelled. Only an item in the Recycle Bin can come back with Ctrl+Z.
    // Deleting a large folder takes a while too, so it runs on its own thread like a copy.
    // An item only an administrator may delete is deleted again after Windows' UAC prompt, unless asAdministrator
    // is false: then ElevationRequiredException is thrown, so the caller can ask once for several items.
    private async Task<bool> TryDeleteAsync(string path, bool permanent, bool asAdministrator = true)
    {
        nint owner = Handle;
        try
        {
            if (permanent)
                return await ShellFileOperation.RunAsync(owner, () => RecycledEntry.DeletePermanently(path, owner));
            if (await ShellFileOperation.RunAsync(owner, () => RecycledEntry.Recycle(path, owner)) is not { } recycled)
                return false;
            deletedEntries.Push(recycled);
            return true;
        }
        catch (ElevationRequiredException) when (asAdministrator)
        {
            if (await DeleteAsAdministratorAsync([path], permanent) is not [var outcome])
                return false;
            if (outcome.Error is { } error)
                throw error;
            if (outcome.Recycled is { } recycledAsAdministrator)
                deletedEntries.Push(recycledAsAdministrator);
            return true;
        }
    }

    // Asks, as Windows Explorer does, before Windows' UAC prompt; null when either is declined.
    private async Task<RecycledEntry.Outcome[]?> DeleteAsAdministratorAsync(string[] paths, bool permanent)
    {
        string what = paths.Length == 1 ? $"‘{Path.GetFileName(paths[0])}’" : $"항목 {paths.Length:N0}개";
        string action = permanent ? "삭제하려면" : "휴지통으로 이동하려면";
        string listed = string.Join(Environment.NewLine, paths.Take(5)) +
            (paths.Length > 5 ? $"{Environment.NewLine}외 {paths.Length - 5:N0}개" : "");
        string text = $"{what}을(를) {action} 관리자 권한이 필요합니다.{Environment.NewLine}" +
            $"관리자 권한으로 계속하시겠습니까?{Environment.NewLine}{Environment.NewLine}{listed}";
        if (MessageForm.Show(this, text, permanent ? "완전 삭제" : "삭제", MessageBoxIcon.Warning,
                ("계속", DialogResult.OK), ("취소", DialogResult.Cancel)) != DialogResult.OK)
            return null;

        nint owner = Handle;
        return await ShellFileOperation.RunAsync(owner, () => RecycledEntry.DeleteAsAdministrator(paths, owner, permanent));
    }

    private static string DeleteFailedCaption(bool permanent) =>
        permanent ? "삭제하지 못했습니다" : "휴지통으로 이동하지 못했습니다";

    // The list's and tree's rename boxes are native edit controls, not WinForms ones, so the class name is checked.
    private static bool IsTextBoxFocused()
    {
        nint focused = GetFocus();
        if (focused == 0)
            return false;
        var name = new System.Text.StringBuilder(64);
        GetClassName(focused, name, name.Capacity);
        return name.ToString().Contains("EDIT", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint window, System.Text.StringBuilder name, int capacity);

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

    private void RefreshContainingFolder(string path, ExplorerTab? selectIn = null, string? selectPath = null)
    {
        string? parent = Path.GetDirectoryName(path);
        foreach (ExplorerTab tab in tabs.Pages)
        {
            if (string.Equals(tab.CurrentPath, parent, StringComparison.OrdinalIgnoreCase))
                tab.RefreshFolder(tab == selectIn ? selectPath : null);
        }
    }

    internal static int ScalePixels(int pixels, int dpi) => (int)Math.Round(pixels * dpi / 96.0);

    private void ApplyDpi(int dpi)
    {
        foreach (CaptionButton button in new[] { minimizeButton, maximizeButton, closeButton })
            button.ApplyDpi(dpi, tabs.HeaderBottom);
        status.Font = Font;
        MenuLayout.ApplyDpi(favoritesMenu, Font, dpi);
        MenuLayout.ApplyDpi(addressMenu, Font, dpi);
        MenuLayout.ApplyDpi(layoutMenu, Font, dpi);
        MenuLayout.ApplyDpi(searchTargetMenu, Font, dpi);
        MinimumSize = new Size(ScalePixels(520, dpi), ScalePixels(340, dpi));
        int horizontal = ScalePixels(14, dpi);
        int gap = ScalePixels(8, dpi);
        // No padding of its own: the text boxes' 5px spacing is the toolbar's only vertical room.
        int toolbarVertical = 0;
        navigationBar.Padding = new Padding(horizontal, toolbarVertical, horizontal, toolbarVertical);
        navigationBar.ColumnStyles[4].Width = ScalePixels(Math.Max(88, fontSize * 5), dpi);
        foreach (NavigationButton button in navigationButtons.Controls.OfType<NavigationButton>())
            button.ApplyDpi(dpi);
        navigationButtons.Margin = new Padding(0, 0, gap, 0);
        int labelPadding = ScalePixels(4, dpi);
        addressLabel.Padding = new Padding(labelPadding, ScalePixels(2, dpi), labelPadding, ScalePixels(2, dpi));
        addressLabel.Margin = new Padding(0, 0, Math.Max(0, gap - labelPadding), 0);
        // The right padding holds the 8px chevron, 4px after the text.
        layoutLabel.Padding = new Padding(labelPadding, ScalePixels(2, dpi), labelPadding + ScalePixels(12, dpi), ScalePixels(2, dpi));
        layoutLabel.Margin = new Padding(0, 0, Math.Max(0, gap - labelPadding), 0);
        // 5px of toolbar shows above and below each text box.
        int fieldSpacing = ScalePixels(5, dpi);
        addressField.Margin = new Padding(0, fieldSpacing, horizontal, fieldSpacing);
        filterField.Margin = new Padding(0, fieldSpacing, gap, fieldSpacing);
        searchField.Margin = new Padding(0, fieldSpacing, 0, fieldSpacing);
        var fieldPadding = new Padding(ScalePixels(10, dpi), ScalePixels(2, dpi), ScalePixels(10, dpi), ScalePixels(2, dpi));
        addressField.Padding = filterField.Padding = searchField.Padding = fieldPadding;
        int lineHeight = (int)Math.Ceiling(fontSize * dpi / 72.0
            * Font.FontFamily.GetLineSpacing(Font.Style) / Font.FontFamily.GetEmHeight(Font.Style));
        int textHeight = Math.Max(ScalePixels(21, dpi), lineHeight + ScalePixels(6, dpi));
        // A single-line text box draws its text at its top, so it is only one line tall; its field (Anchor
        // left and right only) centres it vertically in the taller box.
        address.Height = fileFilter.Height = fileSearch.Height = lineHeight;
        // As wide as the longer choice, so the search box keeps its size; the right padding holds the chevron.
        searchTarget.Margin = new Padding(ScalePixels(4, dpi), 0, 0, 0);
        kindsButton.Margin = new Padding(ScalePixels(2, dpi), 0, 0, 0);
        kindsButton.Size = new Size(ScalePixels(20, dpi), textHeight);
        searchTarget.Padding = new Padding(0, 0, ScalePixels(16, dpi), 0);
        searchTarget.Size = new Size(new[] { searchNamesItem, searchContentsItem, searchKindsItem }
            .Max(item => TextRenderer.MeasureText(item.Text, Font).Width) + ScalePixels(20, dpi), textHeight);
        searchField.Padding = fieldPadding with { Right = ScalePixels(3, dpi) };
        navigationBar.RowStyles[0].Height = textHeight + fieldPadding.Vertical + 2 * fieldSpacing;
        tabs.ApplyDpi(dpi, fontSize);
        foreach (ExplorerTab tab in tabs.Pages)
            tab.ApplyDpi(dpi, fontSize, Font);
        LayoutTitleBar();
        navigationBar.PerformLayout();
    }

    private ExplorerTab AddTab(TreeState? state = null)
    {
        var tab = new ExplorerTab(hideHiddenItems, folderSorts, favorites, folderLayouts);
        ShowTab(tab);
        tab.RestoreTreeState(state ?? new TreeState(null, []));
        UpdateHeader();
        windows.QueueSessionSave();
        return tab;
    }

    // Takes over a live tab of another window, with its history, selection and running work.
    private void AdoptTab(ExplorerTab tab, bool hidesHiddenItems)
    {
        ShowTab(tab);
        if (hidesHiddenItems != hideHiddenItems)
            tab.SetHiddenItemVisibility(hideHiddenItems);
        UpdateHeader();
        windows.QueueSessionSave();
    }

    // Takes a tab out of this window without disposing it.
    private void ReleaseTab(ExplorerTab tab)
    {
        int index = tabs.TabPages.IndexOf(tab);
        if (tabs.PageCount > 1 && tab == ActiveTab)
            tabs.SelectedIndex = index == tabs.PageCount - 1 ? index - 1 : index + 1;
        tab.ReleaseFromWindow();
        tabs.TabPages.Remove(tab);
        UpdateHeader();
    }

    private void DetachTab(ExplorerTab tab)
    {
        Point grip = tabs.FirstTabGrip;
        Point cursor = Cursor.Position;
        ReleaseTab(tab);
        ExplorerForm form = windows.DetachTab(this, tab, new Point(cursor.X - grip.X, cursor.Y - grip.Y));
        // Its tab goes under the mouse, measured at the new window's own DPI, and follows it while the button is down.
        Point formGrip = form.PointToClient(form.tabs.PointToScreen(form.tabs.FirstTabGrip));
        Point frame = form.PointToScreen(Point.Empty);
        cursor = Cursor.Position;
        form.Location = new Point(cursor.X - formGrip.X - (frame.X - form.Left), cursor.Y - formGrip.Y - (frame.Y - form.Top));
        if ((MouseButtons & MouseButtons.Left) != 0)
            form.MoveWithMouse();
    }

    // Moves the tabs to the end of the main window's, and closes this window when none is left.
    private void DockToMainWindow(ExplorerTab[] moving)
    {
        if (MainWindow is not { IsDisposed: false } main || moving.Length == 0)
            return;

        ExplorerTab selected = ActiveTab is { } active && moving.Contains(active) ? active : moving[^1];
        foreach (ExplorerTab tab in moving)
        {
            ReleaseTab(tab);
            main.AdoptTab(tab, hideHiddenItems);
        }
        windows.ActivateWindow(main);
        main.SelectFolderTab(selected);
        if (tabs.PageCount == 0)
            Close();
        else
            SaveSession();
    }

    private void ShowTab(ExplorerTab tab)
    {
        tab.FolderChanged += (_, _) =>
        {
            if (tab == ActiveTab)
                UpdateHeader();
            windows.QueueSessionSave();
        };
        tab.FolderProgressChanged += () =>
        {
            if (tab == ActiveTab)
                UpdateSearchResults();
        };
        tab.OpenInNewTabRequested += path => AddTab(new TreeState(path, [path]));
        tab.ToggleFavoriteRequested += ToggleFavorite;
        tab.EntryRenamed += (entry, path) =>
        {
            if (entry is DirectoryInfo)
            {
                foreach (ExplorerTab page in tabs.Pages)
                    page.ApplyDirectoryRename(entry.FullName, path);
            }
            RefreshContainingFolder(path, tab, path);
        };
        tab.FolderSortChanged += UpdateFolderSort;
        if (columnOrder is not null)
            tab.ApplyColumnOrder(columnOrder);
        tab.ApplyHiddenColumns(hiddenColumns);
        tab.HiddenColumnsChanged += hidden =>
        {
            hiddenColumns = hidden;
            foreach (ExplorerTab page in tabs.Pages)
            {
                if (page != tab)
                    page.ApplyHiddenColumns(hidden);
            }
            SaveSession();
        };
        tab.ColumnOrderChanged += order =>
        {
            columnOrder = order;
            foreach (ExplorerTab page in tabs.Pages)
            {
                if (page != tab)
                    page.ApplyColumnOrder(order);
            }
            SaveSession();
        };
        tabs.AddPage(tab);
        tabs.SelectedTab = tab;
        tab.ApplyDpi(DeviceDpi, fontSize, Font);
    }

    internal void UpdateFavoriteCount() => tabs.SetFavoriteCount(favorites.Count);

    private void ToggleFavorite(string path)
    {
        if (!favorites.Add(path))
            favorites.Remove(path);
        // Detached windows and their main window share the favorites.
        windows.UpdateFavoriteCounts();
        SaveSession();
    }

    private void ShowTabContextMenu(ExplorerTab tab, Point location)
    {
        // The tab header offers the same menu as its folder in the tree, followed by the tab's own items and
        // the app's menus.
        menuTab = tab;
        closeOtherTabs.Enabled = tabs.PageCount > 1;
        tab.ShowCurrentFolderMenu(tabs, location, tabMenuItems);
    }

    private void CloseOtherTabs(ExplorerTab keep)
    {
        if (!tabs.TabPages.Contains(keep))
            return;

        tabs.SelectedTab = keep;
        foreach (ExplorerTab tab in tabs.Pages.Where(tab => tab != keep).ToArray())
            CloseTab(tab);
    }

    private static ToolStripMenuItem? FindShortcut(IEnumerable<ToolStripItem> items, Keys keys)
    {
        foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>())
        {
            if (item.ShortcutKeys == keys && item.Enabled)
                return item;
            if (FindShortcut(item.DropDownItems.Cast<ToolStripItem>(), keys) is { } nested)
                return nested;
        }
        return null;
    }

    private async Task RestartWindowsExplorerAsync()
    {
        const string caption = "윈도우 탐색기 재시작";
        if (MessageBox.Show(this, "실행 중인 모든 explorer.exe를 강제 종료한 뒤 다시 실행합니다.\n열려 있는 탐색기 창이 모두 닫힙니다. 계속하시겠습니까?",
            caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        UseWaitCursor = true;
        ExplorerRestart.Result result;
        try
        {
            result = await Task.Run(ExplorerRestart.Run);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"explorer.exe를 다시 실행하지 못했습니다.\n{ex.Message}", caption,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        finally
        {
            UseWaitCursor = false;
        }

        if (result.Outcome == ExplorerRestart.Outcome.NotAllEnded)
        {
            string details = string.Join(Environment.NewLine, result.Errors.Take(8));
            MessageBox.Show(this, $"explorer.exe {result.Remaining:N0}개가 종료되지 않아 다시 실행하지 않았습니다." +
                (details.Length > 0 ? Environment.NewLine + details : ""), caption,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowFavoritesMenu(Point location)
    {
        while (favoritesMenu.Items.Count > 0)
            favoritesMenu.Items[0].Dispose();

        foreach (string path in favorites.Order(StringComparer.OrdinalIgnoreCase))
        {
            var item = new ToolStripMenuItem(path.Replace("&", "&&"));
            item.Click += (_, _) => OpenFavorite(path);
            favoritesMenu.Items.Add(item);
        }
        if (favoritesMenu.Items.Count == 0)
            favoritesMenu.Items.Add(new ToolStripMenuItem("등록된 즐겨 찾기가 없습니다.") { Enabled = false });
        MenuLayout.ShowAt(favoritesMenu, tabs.PointToScreen(location), DeviceDpi);
    }

    // Ctrl+click shows the favorite in the current tab instead of a new one.
    private void OpenFavorite(string path)
    {
        if ((ModifierKeys & Keys.Control) != 0 && ActiveTab is { } tab)
        {
            bool shown = Directory.Exists(path) && tab.NavigateTo(path);
            UpdateHeader();
            tab.FocusFileList();
            if (!shown)
                ShowFolderOpenError(path, "즐겨 찾기");
            return;
        }

        if (!TryOpenFolderTab(path))
            ShowFolderOpenError(path, "즐겨 찾기");
    }

    private static string? ParseAddress(string input)
    {
        try
        {
            // Expands %VAR% references such as %USERPROFILE%\Downloads; unknown variables stay as typed.
            input = Environment.ExpandEnvironmentVariables(input);
            if (Path.IsPathFullyQualified(input))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        return null;
    }

    private void OpenAddressInTerminal()
    {
        string input = address.Text.Trim();
        string? path = ParseAddress(input);
        if (path is null || !Directory.Exists(path))
        {
            MessageBox.Show(this, $"경로의 폴더를 찾을 수 없습니다.\n{input}", "터미널에서 열기",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            ExplorerTab.StartTerminal(path);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"터미널을 열 수 없습니다.\n{ex.Message}", "터미널에서 열기",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SetAddressLabelHover(bool hover)
    {
        // Keep the highlight while the label's menu is open, so the menu reads as belonging to it.
        hover |= addressMenu.Visible;
        addressLabel.BackColor = hover ? ExplorerColors.Selection : Color.Transparent;
        addressLabel.ForeColor = hover
            ? SystemInformation.HighContrast ? ExplorerColors.SelectionText : ExplorerColors.Accent
            : ExplorerColors.Text;
    }

    private void DeleteAddressFolder()
    {
        string input = address.Text.Trim();
        string? path = ParseAddress(input);
        if (path is null || !Directory.Exists(path))
        {
            MessageBox.Show(this, $"경로의 폴더를 찾을 수 없습니다.\n{input}", "삭제",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _ = DeleteFolderAsync(path);
    }

    // Moves the folder and everything in it to the Recycle Bin after asking, where Ctrl+Z brings it back from, or
    // deletes it for good.
    private async Task DeleteFolderAsync(string path, bool permanent = false)
    {
        const string caption = "삭제";
        path = Path.TrimEndingDirectorySeparator(path);
        if (!Directory.Exists(path))
        {
            MessageBox.Show(this, $"폴더를 찾을 수 없습니다.\n{path}", caption,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (Path.GetDirectoryName(path) is null)
        {
            MessageBox.Show(this, $"드라이브는 삭제할 수 없습니다.\n{path}", caption,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string name = Path.GetFileName(path);
        string note = "";
        if (!permanent && !RecycledEntry.HasRecycleBin(path))
            (permanent, note) = (true, NoRecycleBinNote);
        if (!ConfirmDelete($"‘{name}’ 폴더와 그 안의 모든 항목을", permanent, $"\n{path}{note}"))
            return;

        try
        {
            if (!await TryDeleteAsync(path, permanent) || IsDisposed)
                return;

            foreach (ExplorerTab tab in tabs.Pages)
                tab.RemoveDeletedFolder(path);
            UpdateHeader();
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            if (!IsDisposed)
                MessageBox.Show(this, $"{name} — {ex.Message}", DeleteFailedCaption(permanent),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenAddress()
    {
        string input = address.Text.Trim();
        if (Uri.TryCreate(input, UriKind.Absolute, out Uri? web) &&
            (web.Scheme == Uri.UriSchemeHttp || web.Scheme == Uri.UriSchemeHttps))
        {
            OpenInBrowser(web);
            return;
        }

        string? path = ParseAddress(input);
        if (path is null)
        {
            MessageBox.Show(this, "전체 폴더 경로를 입력하세요.", "폴더 경로",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!TryOpenFolderTab(path))
        {
            ShowFolderOpenError(input, "폴더 경로");
            address.Text = input;
        }
    }

    // An http or https address typed in the address box opens in the default web browser; the box then shows the
    // current folder again.
    private void OpenInBrowser(Uri web)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(web.AbsoluteUri) { UseShellExecute = true });
            UpdateHeader();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"웹 브라우저를 열 수 없습니다.\n{web.AbsoluteUri}\n{ex.Message}", "웹 주소",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Used by the --add command-line option: finds a tab already open on the folder.
    internal ExplorerTab? FindFolderTab(string path)
    {
        string wanted = Path.TrimEndingDirectorySeparator(path).TrimEnd('\\');
        return tabs.Pages.FirstOrDefault(tab =>
            string.Equals(tab.CurrentPath?.TrimEnd('\\'), wanted, StringComparison.OrdinalIgnoreCase));
    }

    // Call after activating the window: activation restores focus to the control focused before,
    // and a control inside another tab would switch the selection back to that tab.
    internal void SelectFolderTab(ExplorerTab tab, string? selectPath = null)
    {
        if (!tabs.TabPages.Contains(tab))
            return;

        tabs.SelectedTab = tab;
        UpdateHeader();
        tab.FocusFileList();
        if (selectPath is not null)
            tab.SelectEntry(selectPath);
    }

    // Used by the --add:N command-line option: shows the folder in tab N, or in the last tab when there is none.
    internal void ShowFolderInTab(int index, string path, string? selectPath = null)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        ExplorerTab[] pages = tabs.Pages.ToArray();
        if (pages.Length == 0)
        {
            OpenFolderInNewTab(path, selectPath);
            return;
        }
        if (!Directory.Exists(path))
        {
            ShowFolderOpenError(path, "폴더 열기");
            return;
        }

        ExplorerTab tab = index < pages.Length ? pages[index] : pages[^1];
        tabs.SelectedTab = tab;
        bool shown = tab.NavigateTo(path);
        UpdateHeader();
        tab.FocusFileList();
        if (!shown)
            ShowFolderOpenError(path, "폴더 열기");
        else if (selectPath is not null)
            tab.SelectEntry(selectPath);
    }

    // Used by the --add command-line option when no window has a tab on the folder yet.
    internal void OpenFolderInNewTab(string path, string? selectPath = null)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        if (!Directory.Exists(path))
        {
            ShowFolderOpenError(path, "폴더 열기");
            return;
        }

        ExplorerTab? previous = ActiveTab;
        ExplorerTab tab = AddTab(new TreeState(path, [path], DirectRoot: path));
        if (string.Equals(tab.CurrentPath?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            if (selectPath is not null)
            {
                tab.FocusFileList();
                tab.SelectEntry(selectPath);
            }
            return;
        }

        if (previous is not null)
            tabs.SelectedTab = previous;
        CloseTab(tab);
        ShowFolderOpenError(path, "폴더 열기");
    }

    private bool TryOpenFolderTab(string path)
    {
        ExplorerTab? existing = tabs.Pages.FirstOrDefault(tab =>
            string.Equals(tab.CurrentPath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            tabs.SelectedTab = existing;
            UpdateHeader();
            return true;
        }

        if (!Directory.Exists(path))
            return false;

        ExplorerTab? previous = ActiveTab;
        ExplorerTab tab = AddTab(new TreeState(path, [path], DirectRoot: path));
        if (string.Equals(tab.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
            return true;

        if (previous is not null)
            tabs.SelectedTab = previous;
        CloseTab(tab);
        return false;
    }

    private void ShowFolderOpenError(string path, string title) =>
        MessageBox.Show(this, $"폴더를 열 수 없습니다.\n{path}", title, MessageBoxButtons.OK, MessageBoxIcon.Information);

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
        windows.QueueSessionSave();
    }

    private void UpdateHeader()
    {
        ExplorerTab? tab = ActiveTab;
        address.Text = tab?.IsThisPc == true ? ExplorerTab.ThisPcTitle
            : tab?.IsSearchResults == true ? $"{ExplorerTab.SearchResultsTitle}: {tab.SearchResultsRoot}"
            : tab?.CurrentPath ?? "";
        fileFilter.Enabled = fileSearch.Enabled = searchTarget.Enabled = kindsButton.Enabled = tab?.CanSearch == true || tab?.IsSearchResults == true;
        UpdateFolderWatch(tab);
        UpdateSearchResults();
        closeTab.Enabled = tab is not null;
        UpdateNavigationButtons();
    }

    internal void UpdateNavigationButtons()
    {
        ExplorerTab? tab = ActiveTab;
        backButton.Enabled = tab?.CanGoBack == true;
        forwardButton.Enabled = tab?.CanGoForward == true;
        upButton.Enabled = tab?.CanSearch == true;
        refreshButton.Enabled = tab is not null || DiskSpaceShortcut.Value is not null;
    }

    private int ChangingDots => changingStep == 3 ? 2 : changingStep + 1;

    private void ShowFolderChanging(bool changing)
    {
        if (IsDisposed)
            return;

        if (changing && watchedTab is { } tab)
        {
            if (!changingTimer.Enabled)
            {
                changingStep = 0;
                changingTimer.Start();
            }
            tabs.SetChangingDots(tab, ChangingDots);
        }
        else
        {
            changingTimer.Stop();
            tabs.SetChangingDots(null, 0);
        }
    }

    private void UpdateFolderWatch(ExplorerTab? tab)
    {
        if (Disposing || IsDisposed)
            return;

        string? path = tab?.CanSearch == true ? tab.CurrentPath : null;
        bool switchedTab = tab != watchedTab;
        bool openedFirstFolder = !switchedTab && watchedPath is null && path is not null;
        if (!switchedTab && string.Equals(path, watchedPath, StringComparison.Ordinal))
            return;

        watchedTab = tab;
        watchedPath = path;
        folderWatcher.Watch(path, tab is null ? null : tab.RefreshCurrentView);
        if (path is not null && (switchedTab || openedFirstFolder) && tab is not null && IsHandleCreated)
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || tab != ActiveTab)
                    return;

                if (switchedTab && string.Equals(tab.CurrentPath, path, StringComparison.Ordinal))
                    tab.RefreshCurrentView();
                tab.FocusFileList();
            });
        }
    }

    private void UpdateSearchResults()
    {
        if (ActiveTab is not { } tab)
        {
            statusText.Text = "";
            return;
        }

        if (tab.CanSearch)
            tab.SetSearch(fileFilter.Text, fileSearch.Text, CurrentSearchTarget);
        if (!updating)
        {
            string text = tab.FilteredFileCount is { } count ? $"{tab.Status}  |  검색 결과 {count:N0}개" : tab.Status;
            statusText.Text = tab.ContentSearchProgress is { } progress ? $"{text}  |  {progress}" : text;
        }
    }
}


