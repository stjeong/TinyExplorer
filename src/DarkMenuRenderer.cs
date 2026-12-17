using System.Drawing.Drawing2D;

namespace TinyExplorer;

// Draws the context menus in the dark theme.
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    internal DarkMenuRenderer() : base(new DarkColors()) => RoundedEdges = false;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        // The status bar's labels keep their own colours.
        if (e.ToolStrip is ToolStripDropDown)
            e.TextColor = TextColor(e.Item);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = TextColor(e.Item);
        base.OnRenderArrow(e);
    }

    // The standard check mark is black.
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle box = e.ImageRectangle;
        using var pen = new Pen(TextColor(e.Item), Math.Max(1.5f, box.Width / 10f));
        SmoothingMode previous = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen,
        [
            new PointF(box.Left + box.Width * 0.2f, box.Top + box.Height * 0.52f),
            new PointF(box.Left + box.Width * 0.42f, box.Top + box.Height * 0.74f),
            new PointF(box.Left + box.Width * 0.82f, box.Top + box.Height * 0.28f)
        ]);
        e.Graphics.SmoothingMode = previous;
    }

    private static Color TextColor(ToolStripItem? item) =>
        item?.Enabled == false ? ExplorerColors.DisabledText : ExplorerColors.Text;

    private sealed class DarkColors : ProfessionalColorTable
    {
        private static Color Background => ExplorerColors.MenuBackground;

        public override Color ToolStripDropDownBackground => Background;
        public override Color ImageMarginGradientBegin => Background;
        public override Color ImageMarginGradientMiddle => Background;
        public override Color ImageMarginGradientEnd => Background;
        public override Color MenuBorder => ExplorerColors.Divider;
        public override Color MenuItemBorder => ExplorerColors.Pressed;
        public override Color MenuItemSelected => ExplorerColors.Pressed;
        public override Color SeparatorDark => ExplorerColors.Divider;
        public override Color SeparatorLight => Background;
        public override Color StatusStripGradientBegin => ExplorerColors.Surface;
        public override Color StatusStripGradientEnd => ExplorerColors.Surface;
        public override Color StatusStripBorder => ExplorerColors.Surface;
    }
}
