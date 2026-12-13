using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// While Alt is held over a .png row of the list, shows the image in a popup next to the pointer.
// Alt is read with GetAsyncKeyState on a timer, so the popup follows the key even when another
// window has the focus and when the key goes up outside this window.
internal sealed class ImagePreview : IDisposable
{
    private const int MenuKey = 0x12; // VK_MENU
    private readonly ListView list;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private ImagePreviewPopup? popup;

    // Set while a preview was shown during the current Alt press: releasing Alt then should not
    // enter the window's menu mode (SC_KEYMENU), as a lone Alt press does.
    internal static bool SuppressKeyMenu { get; private set; }

    internal ImagePreview(ListView list)
    {
        this.list = list;
        timer.Tick += (_, _) => Update();
        list.MouseEnter += (_, _) => timer.Start();
        list.MouseMove += (_, _) => timer.Start();
        list.Disposed += (_, _) => Dispose();
    }

    private void Update()
    {
        bool alt = (GetAsyncKeyState(MenuKey) & 0x8000) != 0;
        if (!alt)
            SuppressKeyMenu = false;

        Point screen = Cursor.Position;
        bool over = list.IsHandleCreated && list.Visible && WindowFromPoint(screen) == list.Handle;
        if (!over)
        {
            Hide();
            timer.Stop();
            return;
        }

        string? path = alt ? PngAt(list.PointToClient(screen)) : null;
        if (path is null)
        {
            Hide();
            return;
        }

        popup ??= new ImagePreviewPopup();
        if (popup.ShowImage(path, screen, list.DeviceDpi, list.Font))
            SuppressKeyMenu = true;
        else
            Hide();
    }

    private string? PngAt(Point client)
    {
        ListViewItem? item = list.HitTest(client).Item;
        return item?.Tag is FileInfo file && file.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            ? file.FullName : null;
    }

    private void Hide() => popup?.HidePreview();

    public void Dispose()
    {
        timer.Dispose();
        popup?.Dispose();
        popup = null;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);
}

internal sealed class ImagePreviewPopup : Form
{
    private Bitmap? image;
    private string? imagePath;
    private DateTime imageWriteTime;
    private string caption = "";
    private int dpi = 96;

    internal ImagePreviewPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = ExplorerColors.Surface;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int NoActivate = 0x08000000, ToolWindow = 0x80, Transparent = 0x20; // WS_EX_*
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= NoActivate | ToolWindow | Transparent;
            return parameters;
        }
    }

    protected override void WndProc(ref Message m)
    {
        // Clicks and the pointer go to the window underneath.
        const int HitTest = 0x0084, TransparentHit = -1; // WM_NCHITTEST, HTTRANSPARENT
        if (m.Msg == HitTest)
        {
            m.Result = TransparentHit;
            return;
        }
        base.WndProc(ref m);
    }

    // False when the file cannot be read as an image.
    internal bool ShowImage(string path, Point pointer, int listDpi, Font font)
    {
        if (!Load(path))
            return false;

        dpi = listDpi;
        if (!Equals(Font, font))
            Font = font;
        Rectangle area = Screen.FromPoint(pointer).WorkingArea;
        int padding = Px(6);
        int captionHeight = TextRenderer.MeasureText(caption, Font).Height + Px(4);
        // At most 60% of the screen, never enlarged past the image's own pixels.
        int maxWidth = area.Width * 6 / 10 - 2 * padding;
        int maxHeight = area.Height * 6 / 10 - 2 * padding - captionHeight;
        double scale = Math.Min(1.0, Math.Min((double)maxWidth / image!.Width, (double)maxHeight / image.Height));
        var imageSize = new Size(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
        int captionWidth = TextRenderer.MeasureText(caption, Font).Width;
        var size = new Size(Math.Max(imageSize.Width, Math.Min(captionWidth, maxWidth)) + 2 * padding,
            imageSize.Height + captionHeight + 2 * padding);

        // Below and right of the pointer, flipped to the other side where the screen ends.
        int gap = Px(20);
        int x = pointer.X + gap + size.Width <= area.Right ? pointer.X + gap : pointer.X - gap - size.Width;
        int y = pointer.Y + gap + size.Height <= area.Bottom ? pointer.Y + gap : pointer.Y - gap - size.Height;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - size.Width));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
        var bounds = new Rectangle(new Point(x, y), size);

        if (Bounds != bounds)
            Bounds = bounds;
        if (!Visible)
            Show();
        return true;
    }

    internal void HidePreview()
    {
        if (Visible)
            Hide();
    }

    private bool Load(string path)
    {
        DateTime writeTime;
        try
        {
            writeTime = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (image is not null && string.Equals(path, imagePath, StringComparison.OrdinalIgnoreCase) && writeTime == imageWriteTime)
            return true;

        Bitmap loaded;
        try
        {
            // Read into memory: Image.FromFile would keep the file locked while it is shown.
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            using var decoded = Image.FromStream(stream);
            loaded = new Bitmap(decoded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            return false;
        }

        image?.Dispose();
        image = loaded;
        imagePath = path;
        imageWriteTime = writeTime;
        caption = $"{Path.GetFileName(path)}  ·  {loaded.Width:N0} × {loaded.Height:N0}";
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(ExplorerColors.Surface);
        using (var border = new Pen(ExplorerColors.Divider))
            graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (image is null)
            return;

        int padding = Px(6);
        int captionHeight = TextRenderer.MeasureText(caption, Font).Height + Px(4);
        var imageArea = Rectangle.FromLTRB(padding, padding, Width - padding, Height - padding - captionHeight);
        double scale = Math.Min(1.0, Math.Min((double)imageArea.Width / image.Width, (double)imageArea.Height / image.Height));
        var size = new Size(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
        var target = new Rectangle(imageArea.Left + (imageArea.Width - size.Width) / 2,
            imageArea.Top + (imageArea.Height - size.Height) / 2, size.Width, size.Height);

        // A checkerboard behind the image shows where it is transparent.
        using (var checker = new HatchBrush(HatchStyle.LargeCheckerBoard, Color.FromArgb(224, 224, 224), Color.White))
            graphics.FillRectangle(checker, target);
        graphics.InterpolationMode = scale < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(image, target);

        var captionBounds = Rectangle.FromLTRB(padding, Height - padding - captionHeight + Px(4), Width - padding, Height - padding);
        TextRenderer.DrawText(graphics, caption, Font, captionBounds, ExplorerColors.SecondaryText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    private int Px(int value) => ExplorerForm.ScalePixels(value, dpi);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            image?.Dispose();
            image = null;
        }
        base.Dispose(disposing);
    }
}
