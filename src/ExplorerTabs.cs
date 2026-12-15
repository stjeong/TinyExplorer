using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TinyExplorer;

internal sealed class ExplorerTabs : TabControl
{
    private const int LeftButtonDown = 0x0201;
    private const int LeftButtonUp = 0x0202;
    private const int CaptureChanged = 0x0215;
    private const int HitTest = 0x0084; // WM_NCHITTEST
    private const int TransparentHit = -1; // HTTRANSPARENT
    private readonly TabPage newTab = new("+    ★ (0)") { AccessibleName = "새 탭, 즐겨 찾기 0개" };
    private TabButton? hoveredButton;
    private TabButton? pressedButton;
    private ExplorerTab? dragPage;
    private Point dragOrigin;
    private int? dropIndex;
    private bool dragging;
    private bool reordering;
    private int favoriteCount;
    private int dpi = 96;
    private int reservedRight;
    private int toolbarHeight;
    private int fontSize = ExplorerForm.DefaultFontSize;
    private TabPage? changingPage;
    private int changingDots;
    private Icon? appIcon;

    // The header row sits in the window's title bar: the window's caption buttons cover its right end, and the
    // window's top resize edge covers its first pixels.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int ReservedRight
    {
        get => reservedRight;
        set
        {
            if (reservedRight == value)
                return;
            reservedRight = value;
            UpdateTabWidth();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int TopResizeBorder { get; set; }

    // Room left between the header row and the pages for the form's address bar, which is laid over it.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int ToolbarHeight
    {
        get => toolbarHeight;
        set
        {
            if (toolbarHeight == value)
                return;
            toolbarHeight = value;
            // Pages take their bounds from DisplayRectangle when the control resizes.
            base.OnResize(EventArgs.Empty);
        }
    }

    // Dots after a tab's title (".", "..", "...") that show its folder is still changing.
    internal void SetChangingDots(TabPage? page, int dots)
    {
        if (changingPage == page && changingDots == dots)
            return;

        TabPage? previous = changingPage;
        changingPage = dots > 0 ? page : null;
        changingDots = dots;
        if (previous is not null)
            InvalidateTab(previous);
        if (changingPage is not null && changingPage != previous)
            InvalidateTab(changingPage);
    }

    internal int HeaderBottom => IsHandleCreated && TabCount > 0 ? GetTabRect(0).Bottom : ItemSize.Height;

    public override Rectangle DisplayRectangle
    {
        get
        {
            Rectangle display = base.DisplayRectangle;
            int top = Math.Max(display.Top, HeaderBottom + toolbarHeight);
            return Rectangle.FromLTRB(0, top, ClientSize.Width, Math.Max(top, ClientSize.Height));
        }
    }

    internal IEnumerable<ExplorerTab> Pages => TabPages.OfType<ExplorerTab>();
    internal int PageCount => TabCount - 1;
    internal event Action? AddTabRequested;
    internal event Action<ExplorerTab>? CloseTabRequested;
    internal event Action<Point>? FavoritesRequested;
    internal event Action<ExplorerTab, Point>? PageContextMenuRequested;
    internal event Action? PageOrderChanged;
    // A tab was dragged well away from the header row; the mouse button may still be down.
    internal event Action<ExplorerTab>? DetachPageRequested;

    internal ExplorerTabs()
    {
        Dock = DockStyle.Fill;
        DrawMode = TabDrawMode.OwnerDrawFixed;
        Appearance = TabAppearance.FlatButtons;
        // Tabs share the width like Windows Explorer's, shrinking as more are opened.
        SizeMode = TabSizeMode.Fixed;
        // The whole header row is painted here: the native flat buttons would add a pressed frame to the
        // selected tab and paint the empty part of the row in the system face colour.
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabPages.Add(newTab);
    }

    internal void AddPage(ExplorerTab page) => TabPages.Insert(PageCount, page);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            appIcon?.Dispose();
            appIcon = null;
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Flat buttons get separators between them; the tabs here draw their own dividers.
        const int SetExtendedStyle = 0x1334; // TCM_SETEXTENDEDSTYLE
        const int FlatSeparators = 0x1; // TCS_EX_FLATSEPARATORS
        SendMessage(Handle, SetExtendedStyle, FlatSeparators, 0);
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    internal void SetFavoriteCount(int count)
    {
        favoriteCount = count;
        // The native tab control measures this label to reserve room for both drawn buttons.
        newTab.Text = $"+    ★ ({count})";
        newTab.AccessibleName = $"새 탭, 즐겨 찾기 {count}개";
        Invalidate();
    }

    internal void ApplyDpi(int newDpi, int points)
    {
        dpi = newDpi;
        fontSize = points;
        Padding = new Point(Px(21), Px(7));
        appIcon?.Dispose();
        appIcon = null;
        UpdateTabWidth();
        Invalidate();
    }

    private int ItemHeight
    {
        get
        {
            int textHeight = (int)Math.Ceiling(fontSize * dpi / 72.0
                * Font.FontFamily.GetLineSpacing(Font.Style) / Font.FontFamily.GetEmHeight(Font.Style));
            return Math.Max(Px(38), textHeight + Px(18));
        }
    }

    private bool updatingTabWidth;

    private void UpdateTabWidth()
    {
        // Setting ItemSize nudges the control's size, which comes back here through OnResize.
        if (updatingTabWidth)
            return;

        int available = ClientSize.Width - IconWidth - reservedRight - Px(8);
        int count = Math.Max(1, TabCount);
        int width = Math.Clamp(available / count, Px(96), Px(240));
        var size = new Size(width, ItemHeight);
        if (ItemSize == size)
            return;

        updatingTabWidth = true;
        try
        {
            ItemSize = size;
        }
        finally
        {
            updatingTabWidth = false;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateTabWidth();
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        UpdateTabWidth();
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        base.OnControlRemoved(e);
        UpdateTabWidth();
    }

    internal bool MoveSelection(bool previous)
    {
        if (PageCount < 2)
            return false;

        SelectedIndex = (SelectedIndex + (previous ? -1 : 1) + PageCount) % PageCount;
        return true;
    }

    protected override void OnSelecting(TabControlCancelEventArgs e)
    {
        base.OnSelecting(e);
        if (e.TabPage == newTab && PageCount > 0)
            e.Cancel = true;
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        // The native control repaints the tabs where it lays them out, not where they are drawn.
        Invalidate();
        if (!reordering)
            base.OnSelectedIndexChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var background = new SolidBrush(ExplorerColors.TitleBar);
        e.Graphics.FillRectangle(background, ClientRectangle);
        DrawAppIcon(e.Graphics);
        // The tabs are drawn IconWidth to the right of where the native control lays them out.
        e.Graphics.TranslateTransform(IconWidth, 0);
        for (int index = 0; index < TabCount; index++)
        {
            Rectangle bounds = GetTabRect(index);
            if (bounds.Width > 0 && bounds.Height > 0 && e.ClipRectangle.IntersectsWith(Shift(bounds)))
                DrawTab(e.Graphics, TabPages[index], bounds, index);
        }
    }

    // Room left of the first tab for the program's icon.
    private int IconWidth => Px(IconMargin + IconSize + IconMargin / 2);
    private const int IconSize = 16;
    private const int IconMargin = 12;

    // From the native control's layout to where the tab is drawn in the client area.
    private Rectangle Shift(Rectangle bounds) => bounds with { X = bounds.X + IconWidth };

    private void DrawAppIcon(Graphics graphics)
    {
        if (TabCount == 0)
            return;
        int size = Px(IconSize);
        appIcon ??= LoadAppIcon(size);
        if (appIcon is null)
            return;
        // Centred on the tabs' rounded shape, which starts Px(6) below the row's top.
        Rectangle row = GetTabRect(0);
        int top = row.Top + Px(6) + (row.Height - Px(6) - size) / 2;
        graphics.DrawIcon(appIcon, new Rectangle(Px(IconMargin), top, size, size));
    }

    private static Icon? LoadAppIcon(int size)
    {
        using Stream? stream = typeof(ExplorerForm).Assembly.GetManifestResourceStream(typeof(ExplorerForm), "Assets.TinyExplorer.ico");
        return stream is null ? null : new Icon(stream, size, size);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= TabCount)
            return;

        TabPage page = TabPages[e.Index];
        Rectangle bounds = GetTabRect(e.Index);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        using BufferedGraphics frame = BufferedGraphicsManager.Current.Allocate(e.Graphics, Shift(bounds));
        frame.Graphics.TranslateTransform(IconWidth, 0);
        DrawTab(frame.Graphics, page, bounds, e.Index);
        frame.Render();
    }

    private void DrawTab(Graphics graphics, TabPage page, Rectangle bounds, int index)
    {
        using var background = new SolidBrush(ExplorerColors.TitleBar);
        graphics.FillRectangle(background, bounds);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle button = GetButtonBounds(page, bounds);
        if (page == newTab)
        {
            DrawButton(graphics, page, button, plus: true);
            DrawFavoritesButton(graphics, GetFavoritesBounds(bounds));
            DrawDropMarker(graphics, bounds, index);
            return;
        }

        bool selected = SelectedIndex == index;
        var shape = Rectangle.Inflate(bounds, -Px(2), 0);
        shape.Y += Px(6);
        shape.Height -= Px(6);
        if (shape.Width <= Px(12) || shape.Height <= Px(8))
            return;

        using var outline = new GraphicsPath();
        int curve = Math.Min(Px(14), Math.Min(shape.Width, shape.Height));
        outline.AddArc(shape.Left, shape.Top, curve, curve, 180, 90);
        outline.AddArc(shape.Right - curve, shape.Top, curve, curve, 270, 90);
        outline.AddLine(shape.Right, shape.Top + curve / 2, shape.Right, shape.Bottom);
        outline.AddLine(shape.Right, shape.Bottom, shape.Left, shape.Bottom);
        outline.CloseFigure();
        // The selected tab takes the address bar's colour and joins it, as in Windows Explorer.
        if (selected)
        {
            using var fill = new SolidBrush(ExplorerColors.Chrome);
            graphics.FillPath(fill, outline);
        }
        else if (index + 1 < PageCount && SelectedIndex != index + 1)
        {
            using var divider = new Pen(ExplorerColors.Divider);
            graphics.DrawLine(divider, bounds.Right - 1, shape.Top + Px(8), bounds.Right - 1, shape.Bottom - Px(8));
        }

        int textLeft = shape.Left + Px(10);
        var textBounds = Rectangle.FromLTRB(textLeft, shape.Top, Math.Max(textLeft, button.Left - Px(3)), shape.Bottom);
        using var textBrush = new SolidBrush(ExplorerColors.Text);
        using var textFormat = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        string title = string.IsNullOrEmpty(page.Text) ? "내 PC" : page.Text;
        if (page == changingPage && changingDots > 0)
        {
            // Room for the longest run is kept while the folder changes, so the title does not shift as dots come
            // and go, and the dots stay visible when the title is cut short.
            using var measureFormat = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
            int dotsWidth = (int)Math.Ceiling(graphics.MeasureString("...", Font, PointF.Empty, measureFormat).Width) + Px(2);
            var titleBounds = textBounds with { Width = Math.Max(0, textBounds.Width - dotsWidth) };
            graphics.DrawString(title, Font, textBrush, titleBounds, textFormat);
            int titleWidth = Math.Min(titleBounds.Width,
                (int)Math.Ceiling(graphics.MeasureString(title, Font, PointF.Empty, measureFormat).Width) + Px(2));
            var dotsBounds = textBounds with { X = titleBounds.X + titleWidth, Width = dotsWidth };
            graphics.DrawString(new string('.', changingDots), Font, textBrush, dotsBounds, textFormat);
        }
        else
        {
            graphics.DrawString(title, Font, textBrush, textBounds, textFormat);
        }
        DrawButton(graphics, page, button, plus: false);
        DrawDropMarker(graphics, bounds, index);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Dragging from the favourites tab's + or star button moves the window instead of clicking it.
        if (pressedButton is { } pressed && pressed.Page == newTab &&
            (Math.Abs(e.X - buttonPressOrigin.X) >= Px(5) || Math.Abs(e.Y - buttonPressOrigin.Y) >= Px(5)))
        {
            MoveWindowWithMouse();
            return;
        }
        if (dragPage is not null)
        {
            UpdateDrag(e.Location);
            return;
        }
        SetHoveredButton(HitButton(e.Location));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Right)
            return;

        if (HitPage(e.Location) is { } page)
            PageContextMenuRequested?.Invoke(page, e.Location with { X = e.X + IconWidth });
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHoveredButton(null);
    }

    protected override void WndProc(ref Message message)
    {
        // The tabs are drawn IconWidth to the right of the native layout: give the native control, and the
        // mouse handlers below, positions in its layout. Everything in this class works in those positions;
        // only drawing, invalidating and points handed out are shifted back.
        if (message.Msg is (>= 0x0200 and <= 0x0209) or (>= 0x020B and <= 0x020D) or 0x02A1) // client-area mouse
        {
            Point location = MousePositionInClient(message.LParam);
            message.LParam = (nint)(((location.Y & 0xFFFF) << 16) | ((location.X - IconWidth) & 0xFFFF));
        }

        // Outside the tabs the header row is title bar: let the form answer, so it can be dragged, double-clicked
        // to maximize and resized from its top edge.
        if (message.Msg == HitTest)
        {
            Point location = PointToClient(new Point(unchecked((short)(long)message.LParam),
                unchecked((short)((long)message.LParam >> 16))));
            location.X -= IconWidth;
            // The favourites tab is title bar too, apart from its + and star buttons.
            bool titleBar = !IsOverTab(location) || (IsOverNewTab(location) && HitButton(location) is null);
            if (location.Y < TopResizeBorder || (location.Y < HeaderBottom && titleBar))
            {
                message.Result = TransparentHit;
                return;
            }
        }

        // Handle the embedded buttons before the native tab control changes selection.
        if (message.Msg == LeftButtonDown && HitButton(MousePositionInClient(message.LParam)) is { } button)
        {
            pressedButton = button;
            buttonPressOrigin = MousePositionInClient(message.LParam);
            SetHoveredButton(button);
            Capture = true;
            InvalidateTab(button.Page);
            return;
        }

        if (message.Msg == LeftButtonUp && pressedButton is { } pressed)
        {
            bool activate = HitButton(MousePositionInClient(message.LParam)) == pressed;
            pressedButton = null;
            Capture = false;
            InvalidateTab(pressed.Page);
            if (activate)
            {
                if (pressed.Favorites)
                {
                    Rectangle bounds = Shift(GetFavoritesBounds(GetTabRect(PageCount)));
                    FavoritesRequested?.Invoke(new Point(bounds.Left, bounds.Bottom));
                }
                else if (pressed.Page == newTab)
                    AddTabRequested?.Invoke();
                else if (pressed.Page is ExplorerTab page)
                    CloseTabRequested?.Invoke(page);
            }
            return;
        }

        if (message.Msg == LeftButtonDown)
        {
            Point location = MousePositionInClient(message.LParam);
            ExplorerTab? page = HitPage(location);
            base.WndProc(ref message);
            if (PageCount > 1 && page is not null && TabPages.Contains(page))
            {
                dragPage = page;
                dragOrigin = location;
                Capture = true;
            }
            return;
        }

        if (message.Msg == LeftButtonUp && dragPage is { } source)
        {
            Point location = MousePositionInClient(message.LParam);
            UpdateDrag(location);
            if (dragPage is null)
            {
                // The release itself was far enough away to detach the tab.
                base.WndProc(ref message);
                return;
            }
            bool clicked = !dragging && HitPage(location) == source;
            int? destination = dropIndex;
            ClearDrag();
            Capture = false;
            base.WndProc(ref message);
            if (destination is { } index)
                MovePage(source, index);
            else if (clicked && TabPages.Contains(source))
                SelectedTab = source;
            return;
        }

        if (message.Msg == CaptureChanged)
        {
            if (pressedButton is { } captured)
            {
                pressedButton = null;
                InvalidateTab(captured.Page);
            }
            ClearDrag();
        }
        base.WndProc(ref message);
    }

    private Point buttonPressOrigin;

    private bool IsOverNewTab(Point location) => GetTabRect(PageCount).Contains(location);

    private void MoveWindowWithMouse()
    {
        TabButton? pressed = pressedButton;
        pressedButton = null;
        SetHoveredButton(null);
        if (pressed is { } button)
            InvalidateTab(button.Page);
        Capture = false;
        if (FindForm() is not { } form)
            return;

        // Hand the drag to Windows as if the title bar had been pressed, so it moves and snaps the window.
        const int NonClientLeftButtonDown = 0x00A1; // WM_NCLBUTTONDOWN
        const int CaptionHit = 2; // HTCAPTION
        Point screen = Cursor.Position;
        ReleaseCapture();
        SendMessage(form.Handle, NonClientLeftButtonDown, CaptionHit, (screen.Y << 16) | (screen.X & 0xFFFF));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    private bool IsOverTab(Point location)
    {
        for (int index = 0; index < TabCount; index++)
        {
            if (GetTabRect(index).Contains(location))
                return true;
        }
        return false;
    }

    private ExplorerTab? HitPage(Point location)
    {
        for (int index = 0; index < PageCount; index++)
        {
            if (GetTabRect(index).Contains(location))
                return TabPages[index] as ExplorerTab;
        }
        return null;
    }

    private void UpdateDrag(Point location)
    {
        if (!dragging)
        {
            int threshold = Px(5);
            if (Math.Abs(location.X - dragOrigin.X) < threshold && Math.Abs(location.Y - dragOrigin.Y) < threshold)
                return;
            dragging = true;
            SetHoveredButton(null);
        }

        if (dragPage is { } page && IsFarFromHeader(location))
        {
            ClearDrag();
            Capture = false;
            // Posted, so the tab is not removed while the tab control is still handling this mouse message.
            BeginInvoke(() =>
            {
                if (PageCount > 1 && TabPages.Contains(page))
                    DetachPageRequested?.Invoke(page);
            });
            return;
        }

        SetDropIndex(FindDropIndex(location));
    }

    private bool IsFarFromHeader(Point location)
    {
        var header = new Rectangle(-IconWidth, 0, ClientSize.Width, HeaderBottom);
        int distance = Px(DetachDistance);
        return !Rectangle.Inflate(header, distance, distance).Contains(location);
    }

    // How far outside the header row a dragged tab leaves the window, in 96-DPI pixels.
    private const int DetachDistance = 40;

    // Where the middle of the first tab's title is drawn, for placing a detached window under the mouse.
    internal Point FirstTabGrip => new(IconWidth + Px(50), HeaderBottom / 2 + Px(3));

    private int? FindDropIndex(Point location)
    {
        Rectangle first = GetTabRect(0);
        if (!ClientRectangle.Contains(location with { X = location.X + IconWidth }) || location.Y < first.Top || location.Y >= first.Bottom)
            return null;

        for (int index = 0; index < PageCount; index++)
        {
            Rectangle bounds = GetTabRect(index);
            if (location.X < bounds.Left + bounds.Width / 2)
                return index;
        }
        return PageCount;
    }

    private void ClearDrag()
    {
        dragPage = null;
        dragging = false;
        SetDropIndex(null);
    }

    private void SetDropIndex(int? index)
    {
        if (dropIndex == index)
            return;

        int? previous = dropIndex;
        dropIndex = index;
        if (previous is { } oldIndex)
            InvalidateTab(oldIndex);
        if (index is { } newIndex)
            InvalidateTab(newIndex);
    }

    private void MovePage(ExplorerTab page, int insertionIndex)
    {
        int current = TabPages.IndexOf(page);
        if (current < 0)
            return;

        int destination = insertionIndex > current ? insertionIndex - 1 : insertionIndex;
        if (destination == current)
            return;

        bool selectionChanged = SelectedTab != page;
        reordering = true;
        try
        {
            TabPages.Remove(page);
            TabPages.Insert(destination, page);
            SelectedTab = page;
        }
        finally
        {
            reordering = false;
        }
        if (selectionChanged)
            OnSelectedIndexChanged(EventArgs.Empty);
        PageOrderChanged?.Invoke();
    }

    private void DrawDropMarker(Graphics graphics, Rectangle bounds, int index)
    {
        if (dropIndex != index)
            return;

        using var marker = new SolidBrush(ExplorerColors.Accent);
        graphics.FillRectangle(marker, bounds.Left, bounds.Top + Px(3), Px(3), bounds.Height - Px(6));
    }

    private int Px(int value) => ExplorerForm.ScalePixels(value, dpi);

    private static Point MousePositionInClient(nint value) =>
        new(unchecked((short)(long)value), unchecked((short)((long)value >> 16)));

    private Rectangle GetButtonBounds(TabPage page, Rectangle bounds)
    {
        int size = Math.Min(Px(22), bounds.Height);
        int x = page == newTab ? bounds.Left + Px(6) : bounds.Right - size - Px(6);
        return new Rectangle(x, bounds.Top + (bounds.Height - size) / 2, size, size);
    }

    private Rectangle GetFavoritesBounds(Rectangle bounds)
    {
        Rectangle plus = GetButtonBounds(newTab, bounds);
        int left = plus.Right + Px(4);
        // Just the star and the count, as DrawFavoritesButton lays them out; the rest of the tab is title bar.
        int countWidth = TextRenderer.MeasureText($"({favoriteCount})", Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int right = Math.Min(bounds.Right - Px(4), left + Px(24) + countWidth + Px(8));
        return Rectangle.FromLTRB(left, plus.Top, Math.Max(left, right), plus.Bottom);
    }

    private TabButton? HitButton(Point location)
    {
        for (int i = 0; i < TabCount; i++)
        {
            var page = TabPages[i];
            Rectangle bounds = GetTabRect(i);
            if (!bounds.Contains(location))
                continue;
            if (GetButtonBounds(page, bounds).Contains(location))
                return new TabButton(page);
            if (page == newTab && GetFavoritesBounds(bounds).Contains(location))
                return new TabButton(page, Favorites: true);
        }
        return null;
    }

    private void SetHoveredButton(TabButton? button)
    {
        if (button == hoveredButton)
            return;
        TabPage? previousPage = hoveredButton?.Page;
        hoveredButton = button;
        if (previousPage is not null)
            InvalidateTab(previousPage);
        if (button is { } next && next.Page != previousPage)
            InvalidateTab(next.Page);
    }

    private void InvalidateTab(TabPage page) => InvalidateTab(TabPages.IndexOf(page));

    private void InvalidateTab(int index)
    {
        if (!IsHandleCreated || index < 0 || index >= TabCount)
            return;

        Rectangle bounds = Shift(GetTabRect(index));
        var rect = new NativeRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        // Each owner-drawn header paints its own background in the buffer.
        InvalidateRect(Handle, ref rect, false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect(int left, int top, int right, int bottom)
    {
        public int Left = left, Top = top, Right = right, Bottom = bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(nint window, ref NativeRect bounds, bool erase);

    private void DrawButton(Graphics graphics, TabPage page, Rectangle button, bool plus)
    {
        var action = new TabButton(page);
        bool hovered = hoveredButton == action;
        if (hovered)
        {
            using var highlight = new SolidBrush(pressedButton == action ? SystemColors.Highlight : ExplorerColors.Selection);
            graphics.FillEllipse(highlight, button);
        }

        Color glyphColor = hovered
            ? pressedButton == action ? SystemColors.HighlightText : ExplorerColors.SelectionText
            : ExplorerColors.Text;
        using var pen = new Pen(glyphColor, Math.Max(1, Px(1)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        int x = button.Left + button.Width / 2;
        int y = button.Top + button.Height / 2;
        int radius = Px(plus ? 5 : 4);
        if (plus)
        {
            graphics.DrawLine(pen, x - radius, y, x + radius, y);
            graphics.DrawLine(pen, x, y - radius, x, y + radius);
        }
        else
        {
            graphics.DrawLine(pen, x - radius, y - radius, x + radius, y + radius);
            graphics.DrawLine(pen, x - radius, y + radius, x + radius, y - radius);
        }
    }

    private void DrawFavoritesButton(Graphics graphics, Rectangle bounds)
    {
        var action = new TabButton(newTab, Favorites: true);
        bool pressed = pressedButton == action && hoveredButton == action;
        bool hovered = hoveredButton == action;
        if (hovered)
        {
            using var background = new SolidBrush(pressed ? SystemColors.Highlight : ExplorerColors.Selection);
            graphics.FillRectangle(background, bounds);
        }

        Color textColor = pressed ? SystemColors.HighlightText : hovered ? ExplorerColors.SelectionText : ExplorerColors.Text;
        Color starColor = favoriteCount > 0 && !SystemInformation.HighContrast && !pressed
            ? Color.FromArgb(163, 102, 12) : textColor;
        int radius = Px(8);
        int centerX = bounds.Left + Px(12);
        int centerY = bounds.Top + bounds.Height / 2;
        var points = new PointF[10];
        for (int i = 0; i < points.Length; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI / 5;
            double distance = (i % 2 == 0 ? 1.0 : 0.46) * radius;
            points[i] = new PointF(centerX + (float)(Math.Cos(angle) * distance),
                centerY + (float)(Math.Sin(angle) * distance));
        }
        if (favoriteCount > 0)
        {
            using var fill = new SolidBrush(starColor);
            graphics.FillPolygon(fill, points);
        }
        using var outline = new Pen(starColor, Math.Max(1, Px(1))) { LineJoin = LineJoin.Round };
        graphics.DrawPolygon(outline, points);
        var countBounds = Rectangle.FromLTRB(centerX + radius + Px(4), bounds.Top, bounds.Right, bounds.Bottom);
        TextRenderer.DrawText(graphics, $"({favoriteCount})", Font, countBounds, textColor,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.PreserveGraphicsTranslateTransform);
    }

    private readonly record struct TabButton(TabPage Page, bool Favorites = false);
}
