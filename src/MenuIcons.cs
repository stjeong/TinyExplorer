using System.Drawing.Drawing2D;

namespace TinyExplorer;

// A menu item whose icon is drawn in code; MenuLayout.ApplyDpi redraws it at the menu's icon size.
internal sealed class IconMenuItem(string text, Func<int, Bitmap> drawIcon) : ToolStripMenuItem(text)
{
    internal void LoadIcon(int size)
    {
        if (Image is { } current && current.Width == size && current.Height == size)
            return;

        Image? previous = Image;
        Image = drawIcon(size);
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Image? image = Image;
            Image = null;
            image?.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class MenuIcons
{
    // A console window: a dark rounded square with a ">_" prompt.
    internal static Bitmap Terminal(int size)
    {
        var bitmap = new Bitmap(size, size);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float unit = size / 16f;
        bool highContrast = SystemInformation.HighContrast;
        Color background = highContrast ? SystemColors.WindowText : Color.FromArgb(44, 44, 44);
        Color prompt = highContrast ? SystemColors.Window : Color.White;

        var frame = new RectangleF(1 * unit, 2 * unit, 14 * unit, 12 * unit);
        using (GraphicsPath path = RoundedRectangle(frame, 2 * unit))
        using (var fill = new SolidBrush(background))
            graphics.FillPath(fill, path);

        using var pen = new Pen(prompt, Math.Max(1f, 1.5f * unit))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        graphics.DrawLines(pen, new[]
        {
            new PointF(4 * unit, 5.5f * unit), new PointF(7 * unit, 8 * unit), new PointF(4 * unit, 10.5f * unit)
        });
        graphics.DrawLine(pen, 8.5f * unit, 11 * unit, 12 * unit, 11 * unit);
        return bitmap;
    }

    // A five-pointed star in the favorites button's colour.
    internal static Bitmap Star(int size)
    {
        var bitmap = new Bitmap(size, size);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color color = SystemInformation.HighContrast ? SystemColors.MenuText : Color.FromArgb(222, 150, 20);
        Color outline = SystemInformation.HighContrast ? SystemColors.MenuText : Color.FromArgb(163, 102, 12);

        float center = size / 2f;
        float radius = size * 0.47f;
        var points = new PointF[10];
        for (int i = 0; i < points.Length; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI / 5;
            double distance = (i % 2 == 0 ? 1.0 : 0.46) * radius;
            points[i] = new PointF(center + (float)(Math.Cos(angle) * distance),
                center + 0.04f * size + (float)(Math.Sin(angle) * distance));
        }
        using (var fill = new SolidBrush(color))
            graphics.FillPolygon(fill, points);
        using var pen = new Pen(outline, Math.Max(1f, size / 16f)) { LineJoin = LineJoin.Round };
        graphics.DrawPolygon(pen, points);
        return bitmap;
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        float diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
