namespace TinyExplorer;

// Minimize, maximize/restore and close, drawn in the client area because the form draws its own title bar.
internal sealed class CaptionButton : Control
{
    internal enum Kind { Minimize, Maximize, Close }

    private const int HitTest = 0x0084; // WM_NCHITTEST
    private const int TransparentHit = -1; // HTTRANSPARENT
    private static readonly string GlyphFamily = NavigationButton.GlyphFamily;
    private static readonly Color CloseHover = Color.FromArgb(196, 43, 28);
    private static readonly Color ClosePressed = Color.FromArgb(200, 64, 49);
    // A shade darker than the title bar, which is darker than the address bar where the other buttons sit.
    private static Color CaptionHover => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(214, 214, 214);
    private static Color CaptionPressed => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(200, 200, 200);
    private readonly Kind kind;
    private Font? glyphFont;
    private bool hovered;
    private bool pressed;

    internal CaptionButton(Kind kind)
    {
        this.kind = kind;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = kind switch { Kind.Minimize => "최소화", Kind.Maximize => "최대화", _ => "닫기" };
        TabStop = false;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        BackColor = ExplorerColors.TitleBar;
        Margin = Padding.Empty;
    }

    // The window's top resize edge runs over the buttons while the window is not maximized.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int TopResizeBorder { get; set; }

    internal void ApplyDpi(int dpi, int height)
    {
        Size = new Size(ExplorerForm.ScalePixels(46, dpi), height);
        glyphFont?.Dispose();
        glyphFont = new Font(GlyphFamily, ExplorerForm.ScalePixels(10, dpi), GraphicsUnit.Pixel);
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == HitTest && TopResizeBorder > 0)
        {
            Point location = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            if (location.Y < TopResizeBorder)
            {
                m.Result = TransparentHit;
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color glyphColor = ExplorerColors.Text;
        if (hovered || pressed)
        {
            Color fill = kind == Kind.Close
                ? pressed ? ClosePressed : CloseHover
                : pressed ? CaptionPressed : CaptionHover;
            using var brush = new SolidBrush(fill);
            e.Graphics.FillRectangle(brush, ClientRectangle);
            if (kind == Kind.Close && !SystemInformation.HighContrast)
                glyphColor = Color.White;
        }

        bool maximized = FindForm()?.WindowState == FormWindowState.Maximized;
        // Segoe Fluent Icons / MDL2: ChromeMinimize, ChromeMaximize, ChromeRestore, ChromeClose.
        string glyph = kind switch
        {
            Kind.Minimize => "",
            Kind.Maximize => maximized ? "" : "",
            _ => ""
        };
        TextRenderer.DrawText(e.Graphics, glyph, glyphFont ?? Font, ClientRectangle, glyphColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (FindForm() is not { } form)
            return;

        switch (kind)
        {
            case Kind.Minimize:
                form.WindowState = FormWindowState.Minimized;
                break;
            case Kind.Maximize:
                form.WindowState = form.WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal : FormWindowState.Maximized;
                break;
            default:
                form.Close();
                break;
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hovered = pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            pressed = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        pressed = false;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            glyphFont?.Dispose();
        base.Dispose(disposing);
    }
}
