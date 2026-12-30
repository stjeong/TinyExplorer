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

    // Shows a menu at a point on the screen, on the monitor under that point. WinForms keeps a drop-down on the
    // monitor holding most of its rectangle, so a menu opened near a monitor's edge, reaching mostly onto the
    // monitor next to it, would be moved over there. Placed on the point's monitor first, opening to the left or
    // upwards where it does not fit, as Windows' own menus do, it is already where WinForms keeps it.
    internal static void ShowAt(ToolStripDropDown menu, Point screen, int dpi)
    {
        Rectangle area = Screen.FromPoint(screen).WorkingArea;
        Size size = menu.GetPreferredSize(Size.Empty);
        // Sized for its cached DPI until shown on the form's monitor (see FontFor), then rescaled to that DPI.
        if (dpi > 0 && menu.DeviceDpi > 0 && menu.DeviceDpi != dpi)
            size = new Size(size.Width * dpi / menu.DeviceDpi, size.Height * dpi / menu.DeviceDpi);
        int x = screen.X + size.Width <= area.Right ? screen.X : Math.Max(area.Left, screen.X - size.Width);
        int y = screen.Y + size.Height <= area.Bottom ? screen.Y : Math.Max(area.Top, screen.Y - size.Height);
        menu.Show(new Point(x, y));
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
