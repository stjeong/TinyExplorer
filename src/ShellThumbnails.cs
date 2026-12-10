using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// Image previews from the shell's thumbnail handlers (and its thumbnail cache), as Windows Explorer shows them.
internal static class ShellThumbnails
{
    private const int ThumbnailOnly = 0x8; // SIIGBF_THUMBNAILONLY: no type icon when there is no preview
    private const int IconOnly = 0x4; // SIIGBF_ICONONLY

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".ico",
        ".webp", ".heic", ".heif", ".avif", ".jxl", ".wdp", ".jxr"
    };

    internal static bool IsImage(FileInfo file) => ImageExtensions.Contains(file.Extension);

    // A size × size bitmap with the preview centred in it, or null when the file has none.
    internal static Bitmap? Load(string path, int size) => Load(path, size, ThumbnailOnly);

    // The icon of a shell item named by its parsing name, such as "shell:AppsFolder\<app ID>" for a packaged app.
    internal static Bitmap? LoadIcon(string parsingName, int size) => Load(parsingName, size, IconOnly);

    private static Bitmap? Load(string path, int size, int flags)
    {
        Guid id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, 0, in id, out IShellItemImageFactory? factory) < 0 || factory is null)
            return null;

        nint bitmap = 0;
        try
        {
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, flags, out bitmap) < 0 ||
                bitmap == 0)
                return null;

            using Bitmap? preview = ToBitmap(bitmap);
            if (preview is null)
                return null;

            var canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using Graphics graphics = Graphics.FromImage(canvas);
            double scale = Math.Min(1.0, Math.Min((double)size / preview.Width, (double)size / preview.Height));
            int width = Math.Max(1, (int)Math.Round(preview.Width * scale));
            int height = Math.Max(1, (int)Math.Round(preview.Height * scale));
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(preview, new Rectangle((size - width) / 2, (size - height) / 2, width, height));
            return canvas;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0)
                DeleteObject(bitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    // Reads the bitmap's 32-bit pixels top-down. The shell gives premultiplied alpha; a preview whose alpha is
    // zero everywhere carries none, so it is drawn opaque.
    private static Bitmap? ToBitmap(nint handle)
    {
        if (GetObject(handle, Marshal.SizeOf<NativeBitmap>(), out NativeBitmap info) == 0 || info.Width <= 0 || info.Height <= 0)
            return null;

        int width = info.Width, height = info.Height;
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32
        };
        byte[] pixels = new byte[width * height * 4];
        nint screen = GetDC(0);
        try
        {
            if (GetDIBits(screen, handle, 0, (uint)height, pixels, ref header, 0) == 0)
                return null;
        }
        finally
        {
            ReleaseDC(0, screen);
        }

        bool hasAlpha = false;
        for (int index = 3; index < pixels.Length && !hasAlpha; index += 4)
            hasAlpha = pixels[index] != 0;
        if (!hasAlpha)
        {
            for (int index = 3; index < pixels.Length; index += 4)
                pixels[index] = 255;
        }

        var result = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        BitmapData data = result.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int row = 0; row < height; row++)
                Marshal.Copy(pixels, row * width * 4, data.Scan0 + row * data.Stride, width * 4);
        }
        finally
        {
            result.UnlockBits(data);
        }
        return result;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW", ExactSpelling = true)]
    private static extern int GetObject(nint handle, int size, out NativeBitmap bitmap);

    // The BITMAPINFO's colour table is empty for 32-bit BI_RGB, so the header alone is enough.
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte[] bits,
        ref BitmapInfoHeader info, uint usage);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint window, nint dc);
}
