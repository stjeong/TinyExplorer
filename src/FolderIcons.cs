using System.Drawing.Drawing2D;

namespace TinyExplorer;

// The folder icon with badges: a git working tree's in the lower left corner, a folder Syncthing shares in the
// lower right; a folder's link has the shell's link arrow in the lower left, and its git badge goes above it.
internal static class FolderIcons
{
    internal static Bitmap? Load(int size, bool gitRoot, bool shared, bool link = false)
    {
        if (ShellIcons.LoadFolder(size, link) is not { } icon)
            return null;
        if (!gitRoot && !shared)
            return icon;

        using Graphics graphics = Graphics.FromImage(icon);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // Two badges share the width, so they are smaller together.
        float badge = size * (gitRoot && shared ? 0.56f : 0.62f);
        if (gitRoot)
            DrawBadge(graphics, 0, link ? 0 : size - badge, badge, DrawGit);
        if (shared)
            DrawBadge(graphics, size - badge, size - badge, badge, DrawShare);
        return icon;
    }

    // The drawing gets a square one unit wide.
    private static void DrawBadge(Graphics graphics, float left, float top, float size, Action<Graphics> draw)
    {
        GraphicsState state = graphics.Save();
        graphics.TranslateTransform(left, top);
        graphics.ScaleTransform(size, size);
        draw(graphics);
        graphics.Restore(state);
    }

    // Three joined dots in a blue disc, the usual sign for sharing.
    private static void DrawShare(Graphics graphics)
    {
        using var white = new SolidBrush(Color.White);
        using var disc = new SolidBrush(Color.FromArgb(0, 120, 212));
        graphics.FillEllipse(white, 0, 0, 1, 1);
        graphics.FillEllipse(disc, 0.07f, 0.07f, 0.86f, 0.86f);
        using var line = new Pen(Color.White, 0.08f);
        PointF left = new(0.32f, 0.5f), top = new(0.65f, 0.31f), bottom = new(0.65f, 0.69f);
        graphics.DrawLine(line, left, top);
        graphics.DrawLine(line, left, bottom);
        foreach (PointF dot in new[] { left, top, bottom })
            graphics.FillEllipse(white, dot.X - 0.115f, dot.Y - 0.115f, 0.23f, 0.23f);
    }

    // A branch in an orange diamond, after git's own logo.
    private static void DrawGit(Graphics graphics)
    {
        static PointF[] Diamond(float inset) =>
            [new(0.5f, inset), new(1 - inset, 0.5f), new(0.5f, 1 - inset), new(inset, 0.5f)];
        using var white = new SolidBrush(Color.White);
        using var orange = new SolidBrush(Color.FromArgb(240, 80, 50));
        using (var outline = new GraphicsPath())
        {
            outline.AddPolygon(Diamond(0));
            graphics.FillPath(white, outline);
        }
        graphics.FillPolygon(orange, Diamond(0.09f));

        using var line = new Pen(Color.White, 0.08f);
        PointF trunkTop = new(0.42f, 0.3f), trunkBottom = new(0.42f, 0.7f), branch = new(0.64f, 0.46f);
        graphics.DrawLine(line, trunkTop, trunkBottom);
        graphics.DrawBezier(line, new PointF(0.42f, 0.36f), new PointF(0.5f, 0.42f), new PointF(0.56f, 0.44f), branch);
        foreach (PointF dot in new[] { trunkTop, trunkBottom, branch })
            graphics.FillEllipse(white, dot.X - 0.085f, dot.Y - 0.085f, 0.17f, 0.17f);
    }
}
