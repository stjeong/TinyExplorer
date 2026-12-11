namespace TinyExplorer;

internal static class MenuLayout
{
    internal static void ApplyDpi(ToolStrip strip, Font font, int dpi)
    {
        int iconSize = ExplorerForm.ScalePixels(16, dpi);
        strip.SuspendLayout();
        try
        {
            strip.Font = FontFor(strip, font, dpi);
            strip.ImageScalingSize = new Size(iconSize, iconSize);
            if (strip is MenuStrip)
                strip.Padding = new Padding(ExplorerForm.ScalePixels(6, dpi), ExplorerForm.ScalePixels(2, dpi), 0,
                    ExplorerForm.ScalePixels(2, dpi));

            foreach (ToolStripItem item in strip.Items)
            {
                if (item is IconMenuItem icon)
                    icon.LoadIcon(iconSize);
                if (item is ToolStripDropDownItem { HasDropDownItems: true } parent)
                    ApplyDpi(parent.DropDown, font, dpi);
            }
        }
        finally
        {
            strip.ResumeLayout(performLayout: true);
        }
    }

    // A drop-down is a top-level window: when its handle is created on a monitor whose DPI differs from its
    // cached DeviceDpi (the primary monitor's until first shown), WinForms assumes the font was sized for that
    // cached DPI and multiplies it by new/cached. The form's font is already sized for the form's DPI, so give
    // the drop-down the size for its cached DPI, which that rescale turns back into the form's size.
    private static Font FontFor(ToolStrip strip, Font font, int dpi)
    {
        if (strip is not ToolStripDropDown dropDown || dropDown.DeviceDpi == dpi || dpi <= 0)
            return font;

        float size = font.Size * dropDown.DeviceDpi / dpi;
        if (strip.Font is { } current && current.Size == size && current.Style == font.Style &&
            current.Unit == font.Unit && current.FontFamily.Equals(font.FontFamily))
            return current;
        return new Font(font.FontFamily, size, font.Style, font.Unit, font.GdiCharSet, font.GdiVerticalFont);
    }
}
