using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TinyExplorer;

// The data object Windows Explorer itself drags. Besides the file list it carries the shell item list, which the
// desktop and Explorer folders need to offer "바로 가기 만들기" for a drop.
internal static class ShellDataObject
{
    // Null when the items don't share one folder or the shell can't describe them.
    internal static ComDataObject? Create(string[] paths)
    {
        if (paths.Length == 0)
            return null;
        string? folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0]));
        if (folder is null || paths.Any(path => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
            folder, StringComparison.OrdinalIgnoreCase)))
            return null;

        nint parent = ILCreateFromPathW(folder);
        var items = new nint[paths.Length];
        try
        {
            if (parent == 0)
                return null;
            var children = new nint[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                items[i] = ILCreateFromPathW(paths[i]);
                if (items[i] == 0)
                    return null;
                children[i] = ILFindLastID(items[i]);
            }
            // The data object keeps copies of the item IDs.
            return SHCreateDataObject(parent, children.Length, children, 0, typeof(ComDataObject).GUID, out var data) >= 0
                ? data : null;
        }
        finally
        {
            foreach (nint item in items)
                ILFree(item);
            ILFree(parent);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    private static extern nint ILFindLastID(nint item);

    [DllImport("shell32.dll")]
    private static extern void ILFree(nint item);

    [DllImport("shell32.dll")]
    private static extern int SHCreateDataObject(nint folder, int count, nint[] children, nint inner, in Guid iid,
        out ComDataObject data);
}
