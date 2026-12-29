using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// Icons come from the shell's system image lists, the same images Windows Explorer draws. The list whose
// size is closest at or above the requested size is used, so at 100% the 16-pixel icon is drawn as is
// instead of shrinking the 32-pixel one.
internal static class ShellIcons
{
    private const uint Folder = 3; // SIID_FOLDER
    private const uint StockSystemIndex = 0x4000; // SHGSI_SYSICONINDEX
    private const uint SystemIndex = 0x4000; // SHGFI_SYSICONINDEX
    private const uint IconHandle = 0x100; // SHGFI_ICON
    private const uint OverlayIndex = 0x40; // SHGFI_OVERLAYINDEX
    private const uint UseFileAttributes = 0x10; // SHGFI_USEFILEATTRIBUTES
    private const uint NormalFile = 0x80; // FILE_ATTRIBUTE_NORMAL
    private const uint DirectoryAttribute = 0x10; // FILE_ATTRIBUTE_DIRECTORY
    private const uint TypeNameFlag = 0x400; // SHGFI_TYPENAME
    private const int TransparentDraw = 0x1; // ILD_TRANSPARENT
    // SHIL_SMALL, SHIL_LARGE, SHIL_EXTRALARGE, SHIL_JUMBO
    private static readonly int[] ImageLists = [1, 0, 2, 4];
    private static Guid imageListId = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    // With link, the shell's link arrow is drawn over it, as on a folder's symbolic link or junction.
    internal static Bitmap? LoadFolder(int size, bool link = false)
    {
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
        return SHGetStockIconInfo(Folder, StockSystemIndex, ref info) >= 0
            ? LoadImage(info.SystemImageIndex, size, link ? LinkOverlay : 0)
            : null;
    }

    // The overlay number of the link arrow (IDO_SHGIOI_LINK), 0 (none) when the shell has none.
    private static int LinkOverlay => linkOverlay ??= Math.Max(SHGetIconOverlayIndex(null, 0x0FFFFFFE), 0);
    private static int? linkOverlay;

    [DllImport("shell32.dll", EntryPoint = "SHGetIconOverlayIndexW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetIconOverlayIndex(string? iconPath, int iconIndex);

    // The icon of an existing file, such as a shortcut showing its program's icon.
    internal static Bitmap? LoadFile(string path, int size)
    {
        nint result = SHGetFileInfo(path, 0, out FileIconInfo info, (uint)Marshal.SizeOf<FileIconInfo>(), SystemIndex);
        return result != 0 ? LoadImage(info.IconIndex, size) : null;
    }

    // The slow part of LoadFile, which opens the file, and safe off the UI thread: the file's place in the
    // system image list, or -1, with in its top 8 bits the overlay Windows Explorer draws on it (the shortcut
    // arrow on a .lnk). LoadIndex then draws both, on the UI thread that uses the image list.
    internal static int FindFileIconIndex(string path)
    {
        // The overlay index comes only along with an icon handle, which is not needed.
        if (SHGetFileInfo(path, 0, out FileIconInfo info, (uint)Marshal.SizeOf<FileIconInfo>(),
                SystemIndex | IconHandle | OverlayIndex) == 0)
            return -1;
        if (info.Icon != 0)
            DestroyIcon(info.Icon);
        return info.IconIndex;
    }

    internal static Bitmap? LoadIndex(int index, int size) =>
        index == -1 ? null : LoadImage(index & 0xFFFFFF, size, (int)((uint)index >> 24));

    internal static Bitmap? LoadFileType(string fileName, int size)
    {
        // Ask for the registered type icon without opening the file.
        nint result = SHGetFileInfo(fileName, NormalFile, out FileIconInfo info,
            (uint)Marshal.SizeOf<FileIconInfo>(), SystemIndex | UseFileAttributes);
        return result != 0 ? LoadImage(info.IconIndex, size) : null;
    }

    // The type Windows Explorer's "Type" column shows ("파일 폴더", "텍스트 문서"), from the registered type of
    // the extension without opening the file; looked up once per extension. A file's symbolic link has the
    // type ".symlink", whatever its extension, as in Windows Explorer; a folder's stays a folder.
    internal static string TypeName(FileSystemInfo entry)
    {
        string key = entry is DirectoryInfo ? "\\" : IsSymbolicLink(entry) ? ".symlink" : Path.GetExtension(entry.Name).ToLowerInvariant();
        return typeNames.GetOrAdd(key, static key =>
        {
            bool folder = key == "\\";
            if (SHGetFileInfo(folder ? "folder" : "file" + key, folder ? DirectoryAttribute : NormalFile, out FileIconInfo info,
                    (uint)Marshal.SizeOf<FileIconInfo>(), TypeNameFlag | UseFileAttributes) != 0 &&
                !string.IsNullOrEmpty(info.TypeName))
                return info.TypeName;
            return folder ? "파일 폴더" : key.Length > 1 ? $"{key[1..].ToUpperInvariant()} 파일" : "파일";
        });
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> typeNames = new(StringComparer.Ordinal);

    // Other reparse points (cloud placeholders, deduplicated files) have no link target.
    internal static bool IsSymbolicLink(FileSystemInfo entry)
    {
        try
        {
            return entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Bitmap? LoadImage(int index, int size, int overlay = 0)
    {
        if (FindImageList(size) is not { } list)
            return null;

        nint handle = 0;
        try
        {
            // INDEXTOOVERLAYMASK: the shell registers its overlays with every system image list.
            if (list.GetIcon(index, TransparentDraw | (overlay << 8), ref handle) < 0 || handle == 0)
                return null;

            using Icon icon = Icon.FromHandle(handle);
            Bitmap bitmap = icon.ToBitmap();
            if (bitmap.Width == size && bitmap.Height == size)
                return bitmap;

            using (bitmap)
            {
                var scaled = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using Graphics graphics = Graphics.FromImage(scaled);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(bitmap, new Rectangle(0, 0, size, size));
                return scaled;
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException)
        {
            return null;
        }
        finally
        {
            if (handle != 0)
                DestroyIcon(handle);
            Marshal.ReleaseComObject(list);
        }
    }

    // The smallest list at least as large as the request, or the largest one when none is.
    private static IImageList? FindImageList(int size)
    {
        IImageList? best = null;
        int bestSize = 0;
        foreach (int id in ImageLists)
        {
            if (SHGetImageList(id, ref imageListId, out IImageList? list) < 0 || list is null)
                continue;

            int width = 0, height = 0;
            list.GetIconSize(ref width, ref height);
            bool better = best is null ||
                (bestSize < size ? width > bestSize : width >= size && width < bestSize);
            if (better)
            {
                if (best is not null)
                    Marshal.ReleaseComObject(best);
                best = list;
                bestSize = width;
            }
            else
            {
                Marshal.ReleaseComObject(list);
            }
        }
        return best;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        [PreserveSig] int Add(nint image, nint mask, ref int index);
        [PreserveSig] int ReplaceIcon(int index, nint icon, ref int result);
        [PreserveSig] int SetOverlayImage(int image, int overlay);
        [PreserveSig] int Replace(int index, nint image, nint mask);
        [PreserveSig] int AddMasked(nint image, int mask, ref int index);
        [PreserveSig] int Draw(nint parameters);
        [PreserveSig] int Remove(int index);
        [PreserveSig] int GetIcon(int index, int flags, ref nint icon);
        [PreserveSig] int GetImageInfo(int index, nint info);
        [PreserveSig] int Copy(int destination, nint source, int sourceIndex, int flags);
        [PreserveSig] int Merge(int first, nint second, int secondIndex, int dx, int dy, ref Guid id, ref nint result);
        [PreserveSig] int Clone(ref Guid id, ref nint result);
        [PreserveSig] int GetImageRect(int index, nint rectangle);
        [PreserveSig] int GetIconSize(ref int width, ref int height);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int list, ref Guid id, out IImageList? result);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileIconInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetFileInfo(string path, uint attributes, out FileIconInfo info, uint size, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public uint Size;
        public nint Icon;
        public int SystemImageIndex;
        public int IconIndex;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Path;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
