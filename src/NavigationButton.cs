namespace TinyExplorer;

// A flat icon button like the back/forward/up/refresh buttons of Windows Explorer. It never takes focus,
// so keyboard focus stays in the file list while it is clicked.
internal sealed class NavigationButton : Control
{
    internal static readonly string GlyphFamily = FindGlyphFamily();
    private readonly string glyph = "";
    // A program's icon in place of the glyph, loaded at the button's DPI.
    private readonly Func<int, Bitmap?>? imageSource;
    private Bitmap? image;
    private readonly ToolTip toolTip = new();
    private Font? glyphFont;
    private bool hovered;
    private bool pressed;

    internal NavigationButton(string glyph, string name) : this(name)
    {
        this.glyph = glyph;
    }

    internal NavigationButton(Func<int, Bitmap?> imageSource, string name) : this(name)
    {
        this.imageSource = imageSource;
    }

    private NavigationButton(string name)
    {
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

    // Shown as hovered while files are dragged over the button, which gets no mouse messages then.
    internal void SetDropTarget(bool over)
    {
        if (hovered == over)
            return;
        hovered = over;
        Invalidate();
    }

    internal void ApplyDpi(int dpi)
    {
        int size = ExplorerForm.ScalePixels(36, dpi);
        Size = new Size(size, size);
        glyphFont?.Dispose();
        glyphFont = new Font(GlyphFamily, ExplorerForm.ScalePixels(14, dpi), GraphicsUnit.Pixel);
        if (imageSource is not null)
        {
            image?.Dispose();
            image = imageSource(ExplorerForm.ScalePixels(16, dpi));
        }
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

        if (image is not null)
        {
            var bounds = new Rectangle((ClientSize.Width - image.Width) / 2, (ClientSize.Height - image.Height) / 2,
                image.Width, image.Height);
            if (Enabled)
                e.Graphics.DrawImage(image, bounds);
            else
                ControlPaint.DrawImageDisabled(e.Graphics, image, bounds.X, bounds.Y, BackColor);
            return;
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
            image?.Dispose();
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
