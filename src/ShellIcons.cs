using System.Runtime.InteropServices;

namespace TinyExplorer;

internal static class ShellIcons
{
    private const uint Folder = 3; // SIID_FOLDER
    private const uint IconHandle = 0x100; // SHGSI_ICON / SHGFI_ICON
    private const uint UseFileAttributes = 0x10; // SHGFI_USEFILEATTRIBUTES
    private const uint NormalFile = 0x80; // FILE_ATTRIBUTE_NORMAL

    internal static Icon? LoadFolder()
    {
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
        return SHGetStockIconInfo(Folder, IconHandle, ref info) >= 0 ? CopyAndRelease(info.Icon) : null;
    }

    internal static Icon? LoadFileType(string fileName)
    {
        // Ask for the registered type icon without opening the file.
        nint result = SHGetFileInfo(fileName, NormalFile, out FileIconInfo info,
            (uint)Marshal.SizeOf<FileIconInfo>(), IconHandle | UseFileAttributes);
        return result != 0 ? CopyAndRelease(info.Icon) : null;
    }

    private static Icon? CopyAndRelease(nint handle)
    {
        if (handle == 0)
            return null;

        try
        {
            using Icon borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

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
