using System.Drawing.Drawing2D;

namespace TinyExplorer;

internal sealed class ExplorerTabs : TabControl
{
    private const int LeftButtonDown = 0x0201;
    private const int LeftButtonUp = 0x0202;
    private const int CaptureChanged = 0x0215;
    private readonly TabPage newTab = new("+") { AccessibleName = "새 탭" };
    private TabPage? hoveredButton;
    private TabPage? pressedButton;
    private int dpi = 96;

    internal IEnumerable<ExplorerTab> Pages => TabPages.OfType<ExplorerTab>();
    internal int PageCount => TabCount - 1;
    internal event Action? AddTabRequested;
    internal event Action<ExplorerTab>? CloseTabRequested;

    internal ExplorerTabs()
    {
        Dock = DockStyle.Fill;
        DrawMode = TabDrawMode.OwnerDrawFixed;
        Appearance = TabAppearance.FlatButtons;
        TabPages.Add(newTab);
    }

    internal void AddPage(ExplorerTab page) => TabPages.Insert(PageCount, page);

    internal void ApplyDpi(int newDpi, int fontSize)
    {
        dpi = newDpi;
        Padding = new Point(Px(21), Px(7));
        int textHeight = (int)Math.Ceiling(fontSize * dpi / 72.0
            * Font.FontFamily.GetLineSpacing(Font.Style) / Font.FontFamily.GetEmHeight(Font.Style));
        ItemSize = new Size(0, Math.Max(Px(34), textHeight + Px(14)));
        Invalidate();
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

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= TabCount)
            return;

        TabPage page = TabPages[e.Index];
        Rectangle bounds = GetTabRect(e.Index);
        Graphics graphics = e.Graphics;
        using var background = new SolidBrush(ExplorerColors.Chrome);
        graphics.FillRectangle(background, bounds);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle button = GetButtonBounds(page, bounds);
        if (page == newTab)
        {
            DrawButton(graphics, page, button, plus: true);
            return;
        }

        bool selected = SelectedIndex == e.Index;
        var shape = Rectangle.Inflate(bounds, -Px(2), 0);
        shape.Y += Px(3);
        shape.Height -= Px(3) + 1;
        if (shape.Width <= Px(12) || shape.Height <= Px(8))
            return;

        using var outline = new GraphicsPath();
        int curve = Math.Min(Px(14), Math.Min(shape.Width, shape.Height));
        outline.AddArc(shape.Left, shape.Top, curve, curve, 180, 90);
        outline.AddArc(shape.Right - curve, shape.Top, curve, curve, 270, 90);
        outline.AddLine(shape.Right, shape.Top + curve / 2, shape.Right, shape.Bottom);
        outline.AddLine(shape.Right, shape.Bottom, shape.Left, shape.Bottom);
        outline.CloseFigure();
        if (selected)
        {
            using var fill = new SolidBrush(ExplorerColors.Surface);
            using var border = new Pen(ExplorerColors.Border);
            using var accent = new SolidBrush(ExplorerColors.Accent);
            graphics.FillPath(fill, outline);
            graphics.DrawPath(border, outline);
            graphics.FillRectangle(accent, shape.Left + Px(10), shape.Bottom - Px(2), shape.Width - Px(20), Px(2));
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
        graphics.DrawString(title, Font, textBrush, textBounds, textFormat);
        DrawButton(graphics, page, button, plus: false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHoveredButton(HitButton(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHoveredButton(null);
    }

    protected override void WndProc(ref Message message)
    {
        // Handle the embedded buttons before the native tab control changes selection.
        if (message.Msg == LeftButtonDown && HitButton(MousePositionInClient(message.LParam)) is { } button)
        {
            pressedButton = button;
            SetHoveredButton(button);
            Capture = true;
            Invalidate();
            return;
        }

        if (message.Msg == LeftButtonUp && pressedButton is { } pressed)
        {
            bool activate = HitButton(MousePositionInClient(message.LParam)) == pressed;
            pressedButton = null;
            Capture = false;
            Invalidate();
            if (activate && pressed == newTab)
                AddTabRequested?.Invoke();
            else if (activate && pressed is ExplorerTab page)
                CloseTabRequested?.Invoke(page);
            return;
        }

        if (message.Msg == CaptureChanged && pressedButton is not null)
        {
            pressedButton = null;
            Invalidate();
        }
        base.WndProc(ref message);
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

    private TabPage? HitButton(Point location)
    {
        for (int i = 0; i < TabCount; i++)
        {
            var page = TabPages[i];
            Rectangle bounds = GetTabRect(i);
            if (bounds.Contains(location) && GetButtonBounds(page, bounds).Contains(location))
                return page;
        }
        return null;
    }

    private void SetHoveredButton(TabPage? page)
    {
        if (page == hoveredButton)
            return;
        hoveredButton = page;
        Invalidate();
    }

    private void DrawButton(Graphics graphics, TabPage page, Rectangle button, bool plus)
    {
        bool hovered = hoveredButton == page;
        if (hovered)
        {
            using var highlight = new SolidBrush(pressedButton == page ? SystemColors.Highlight : ExplorerColors.Selection);
            graphics.FillEllipse(highlight, button);
        }

        Color glyphColor = hovered
            ? pressedButton == page ? SystemColors.HighlightText : ExplorerColors.SelectionText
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
}
