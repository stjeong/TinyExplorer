using System.Runtime.InteropServices;

namespace TinyExplorer;

// Pastes the clipboard into a folder through the folder's own shell "paste" verb, as Explorer does.
// Used for clipboard content that has no file paths, such as files copied inside a Remote Desktop
// session, which arrive as virtual files (FileGroupDescriptorW + FileContents).
internal static class ShellPaste
{
    private static readonly Guid SFUIObjectHandler = new("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject

    internal static bool ClipboardHasVirtualFiles() =>
        Clipboard.ContainsData("FileGroupDescriptorW") || Clipboard.ContainsData("FileGroupDescriptor");

    // Whether the clipboard holds a list of files on this PC. Clipboard.GetFileDropList also answers with the path
    // in FileNameW, which in a copy made over Remote Desktop is a path on the other PC.
    internal static bool ClipboardHasFileList() =>
        Clipboard.GetDataObject()?.GetDataPresent(DataFormats.FileDrop, autoConvert: false) == true;

    private const int ShellUserCancelled = unchecked((int)0x80270000); // COPYENGINE_E_USER_CANCELLED
    private const int UserCancelled = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)

    // False when the shell could not paste the clipboard, so the caller copies the files itself: for some
    // clipboards the folder's paste fails with DV_E_FORMATETC, or with E_NOTIMPL, which .NET turns into a
    // NotImplementedException rather than a COMException. True also when the user cancelled the shell's copy.
    internal static bool TryPasteInto(string folderPath, nint owner)
    {
        try
        {
            PasteInto(folderPath, owner);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex.HResult < 0)
        {
            return ex.HResult is ShellUserCancelled or UserCancelled;
        }
    }

    private static void PasteInto(string folderPath, nint owner)
    {
        Guid itemId = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(folderPath, 0, in itemId, out var folder);
        try
        {
            Guid menuId = typeof(IContextMenu).GUID;
            folder.BindToHandler(0, in SFUIObjectHandler, in menuId, out var menu);
            nint popup = CreatePopupMenu();
            try
            {
                // Some handlers only accept a verb after the menu has been built.
                menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0); // CMF_NORMAL
                var command = new InvokeCommandInfo
                {
                    Size = (uint)Marshal.SizeOf<InvokeCommandInfo>(),
                    Owner = owner,
                    Verb = "paste",
                    Show = 1 // SW_SHOWNORMAL
                };
                menu.InvokeCommand(in command);
            }
            finally
            {
                DestroyMenu(popup);
                Marshal.ReleaseComObject(menu);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(folder);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyMenu(nint menu);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, in Guid handler, in Guid iid, out IContextMenu menu);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint firstCommand, uint lastCommand, uint flags);
        void InvokeCommand(in InvokeCommandInfo command);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct InvokeCommandInfo
    {
        public uint Size;
        public uint Mask;
        public nint Owner;
        [MarshalAs(UnmanagedType.LPStr)] public string Verb;
        public nint Parameters;
        public nint Directory;
        public int Show;
        public uint HotKey;
        public nint Icon;
    }
}
