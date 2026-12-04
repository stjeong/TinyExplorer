namespace TinyExplorer;

// A flat icon button like the back/forward/up/refresh buttons of Windows Explorer. It never takes focus,
// so keyboard focus stays in the file list while it is clicked.
internal sealed class NavigationButton : Control
{
    internal static readonly string GlyphFamily = FindGlyphFamily();
    private readonly string glyph;
    private readonly ToolTip toolTip = new();
    private Font? glyphFont;
    private bool hovered;
    private bool pressed;

    internal NavigationButton(string glyph, string name)
    {
        this.glyph = glyph;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.PushButton;
        TabStop = false;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        // An opaque background keeps ClearType from tinting the glyph's edges.
        BackColor = ExplorerColors.Chrome;
        Margin = Padding.Empty;
        toolTip.SetToolTip(this, name);
    }

    internal void ApplyDpi(int dpi)
    {
        int size = ExplorerForm.ScalePixels(36, dpi);
        Size = new Size(size, size);
        glyphFont?.Dispose();
        glyphFont = new Font(GlyphFamily, ExplorerForm.ScalePixels(14, dpi), GraphicsUnit.Pixel);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Enabled && (hovered || pressed))
        {
            int inset = Math.Max(1, ClientSize.Width / 12);
            Rectangle bounds = Rectangle.Inflate(ClientRectangle, -inset, -inset);
            using var fill = new SolidBrush(pressed ? ExplorerColors.Pressed : ExplorerColors.Hover);
            e.Graphics.FillRectangle(fill, bounds);
        }

        Color color = Enabled ? ExplorerColors.Text : ExplorerColors.DisabledText;
        TextRenderer.DrawText(e.Graphics, glyph, glyphFont ?? Font, ClientRectangle, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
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
        {
            toolTip.Dispose();
            glyphFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    // Segoe Fluent Icons ships with Windows 11; Segoe MDL2 Assets with Windows 10. Both use the same code points.
    private static string FindGlyphFamily()
    {
        string[] installed = FontFamily.Families.Select(family => family.Name).ToArray();
        return installed.FirstOrDefault(name => name == "Segoe Fluent Icons")
            ?? installed.FirstOrDefault(name => name == "Segoe MDL2 Assets")
            ?? "Segoe UI Symbol";
    }
}
