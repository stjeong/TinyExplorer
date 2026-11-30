namespace TinyExplorer;

internal static class MenuLayout
{
    internal static void ApplyDpi(ToolStrip strip, Font font, int dpi)
    {
        int iconSize = ExplorerForm.ScalePixels(16, dpi);
        strip.SuspendLayout();
        try
        {
            strip.Font = font;
            strip.ImageScalingSize = new Size(iconSize, iconSize);
            if (strip is MenuStrip)
                strip.Padding = new Padding(ExplorerForm.ScalePixels(6, dpi), ExplorerForm.ScalePixels(2, dpi), 0,
                    ExplorerForm.ScalePixels(2, dpi));

            foreach (ToolStripItem item in strip.Items)
            {
                if (item is ToolStripDropDownItem { HasDropDownItems: true } parent)
                    ApplyDpi(parent.DropDown, font, dpi);
            }
        }
        finally
        {
            strip.ResumeLayout(performLayout: true);
        }
    }
}
