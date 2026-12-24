using System.Runtime.InteropServices;
using IPersistFile = System.Runtime.InteropServices.ComTypes.IPersistFile;

namespace TinyExplorer;

// Shortcuts (.lnk) as Windows Explorer's "바로 가기 만들기" makes them: "name - 바로 가기.lnk" in the folder, with a
// number added when that name is taken.
internal static class ShellShortcut
{
    // Returns the shortcut's path.
    internal static string Create(string target, string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        // A drive root ("C:\") has no file name.
        if (name.Length == 0)
            name = target.TrimEnd('\\', ':') + " 드라이브";
        string path = UniquePath(folder, $"{name} - 바로 가기");

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target)) is { } directory && File.Exists(target))
                link.SetWorkingDirectory(directory);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
        return path;
    }

    private static string UniquePath(string folder, string stem)
    {
        for (int number = 1; ; number++)
        {
            string path = Path.Combine(folder, (number == 1 ? stem : $"{stem} ({number})") + ".lnk");
            if (!Path.Exists(path))
                return path;
        }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        // Unused members keep the vtable slots in place.
        void GetPath();
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments();
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey();
        void SetHotkey(short hotkey);
        void GetShowCmd();
        void SetShowCmd(int show);
        void GetIconLocation();
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(nint window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;
}
