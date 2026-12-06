using System.Runtime.InteropServices;
using System.Text;

namespace TinyExplorer;

// Items that shell extensions add to an item's context menu at run time (a drive's Eject, Pin to Start), which
// ShellExecute's registry verbs do not reach: the shell's own menu is built, as Explorer does, and the item
// with the given canonical verb is looked up or run.
internal static class ShellContextMenu
{
    // The first of the verbs the item's menu has, with the shell's label for it (without its & mnemonic).
    internal static (string Verb, string Label)? FindVerb(string path, params string[] verbs)
    {
        (string, string)? found = null;
        Visit(path, 0, (verb, label, _) =>
        {
            if (!verbs.Contains(verb, StringComparer.OrdinalIgnoreCase))
                return false;
            found = (verb, label.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&"));
            return true;
        });
        return found;
    }

    internal static bool Invoke(string path, string verb, nint owner) =>
        Visit(path, owner, (candidate, _, run) =>
        {
            if (!string.Equals(candidate, verb, StringComparison.OrdinalIgnoreCase))
                return false;
            run();
            return true;
        });

    // Walks the item's context menu; visit gets each item's canonical verb, label and a way to run it, and
    // returns true to stop.
    private static bool Visit(string path, nint owner, Func<string, string, Action, bool> visit)
    {
        if (SHParseDisplayName(path, 0, out nint itemList, 0, out _) != 0 || itemList == 0)
            return false;

        nint menu = 0;
        object? parent = null, contextMenuObject = null;
        try
        {
            Guid folderId = typeof(IShellFolder).GUID;
            if (SHBindToParent(itemList, ref folderId, out parent, out nint child) != 0 || parent is not IShellFolder folder)
                return false;

            Guid menuId = typeof(IContextMenu).GUID;
            if (folder.GetUIObjectOf(owner, 1, [child], ref menuId, 0, out contextMenuObject) != 0 ||
                contextMenuObject is not IContextMenu contextMenu)
                return false;

            const uint firstCommand = 1;
            menu = CreatePopupMenu();
            if (contextMenu.QueryContextMenu(menu, 0, firstCommand, 0x7FFF, 0 /* CMF_NORMAL */) < 0)
                return false;

            var name = new StringBuilder(256);
            var label = new StringBuilder(256);
            for (int position = 0; position < GetMenuItemCount(menu); position++)
            {
                uint id = GetMenuItemID(menu, position);
                if (id is 0 or uint.MaxValue || id < firstCommand)
                    continue;

                name.Clear();
                uint offset = id - firstCommand;
                if (contextMenu.GetCommandString(offset, 4 /* GCS_VERBW */, 0, name, (uint)name.Capacity) != 0)
                    continue;
                label.Clear();
                GetMenuString(menu, id, label, label.Capacity, 0 /* MF_BYCOMMAND */);

                void Run()
                {
                    var command = new CommandInfo
                    {
                        Size = (uint)Marshal.SizeOf<CommandInfo>(),
                        Window = owner,
                        Verb = (nint)offset, // MAKEINTRESOURCE(offset)
                        Show = 1 // SW_SHOWNORMAL
                    };
                    int result = contextMenu.InvokeCommand(ref command);
                    if (result < 0)
                        Marshal.ThrowExceptionForHR(result);
                }

                if (visit(name.ToString(), label.ToString(), Run))
                    return true;
            }
            return false;
        }
        finally
        {
            if (menu != 0)
                DestroyMenu(menu);
            if (contextMenuObject is not null)
                Marshal.ReleaseComObject(contextMenuObject);
            if (parent is not null)
                Marshal.ReleaseComObject(parent);
            Marshal.FreeCoTaskMem(itemList);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommandInfo // CMINVOKECOMMANDINFO
    {
        public uint Size;
        public uint Mask;
        public nint Window;
        public nint Verb;
        public nint Parameters;
        public nint Directory;
        public int Show;
        public uint HotKey;
        public nint Icon;
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint firstCommand, uint lastCommand, uint flags);
        [PreserveSig] int InvokeCommand(ref CommandInfo info);
        [PreserveSig] int GetCommandString(nuint command, uint type, nint reserved,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, uint length);
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        [PreserveSig] int GetUIObjectOf(nint owner, uint count, [MarshalAs(UnmanagedType.LPArray)] nint[] children,
            ref Guid id, nint reserved, [MarshalAs(UnmanagedType.Interface)] out object? result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint itemList, uint attributes, out uint result);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(nint itemList, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object? parent,
        out nint child);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(nint menu);

    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(nint menu, int position);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(nint menu, uint item, StringBuilder text, int length, uint flags);
}
