using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TinyExplorer;

// Mounting and ejecting VHD/VHDX files the way Windows Explorer does: through the shell's "mount" verb of the
// disk image and the "eject" verb of its drive, which need no elevation from the app.
internal static class VirtualDisk
{
    internal static bool IsDiskImage(string path) =>
        Path.GetExtension(path) is { } extension &&
        (extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase));

    internal static bool IsDriveRoot(string path) =>
        Path.IsPathFullyQualified(path) && path.Length <= 3 && Path.GetPathRoot(path) is { Length: > 0 } root &&
        string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase);

    internal static void Mount(string imagePath) => RunVerb(imagePath, "mount");

    // The drive's Eject comes from a shell extension that adds it to the drive's context menu at run time, so
    // ShellExecute's registry verbs do not include it: build the menu as Explorer does and run that item.
    internal static void Eject(string driveRoot, nint owner)
    {
        if (!InvokeContextMenuVerb(driveRoot, "eject", owner))
            throw new IOException("이 드라이브에는 꺼내기 메뉴가 없습니다.");
    }

    internal static bool CanEject(string driveRoot) => FindContextMenuVerb(driveRoot, "eject", invoke: false, 0);

    private static bool InvokeContextMenuVerb(string path, string verb, nint owner) =>
        FindContextMenuVerb(path, verb, invoke: true, owner);

    private static bool FindContextMenuVerb(string path, string verb, bool invoke, nint owner)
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
            for (int position = 0; position < GetMenuItemCount(menu); position++)
            {
                uint id = GetMenuItemID(menu, position);
                if (id is 0 or uint.MaxValue || id < firstCommand)
                    continue;

                name.Clear();
                uint offset = id - firstCommand;
                if (contextMenu.GetCommandString(offset, 4 /* GCS_VERBW */, 0, name, (uint)name.Capacity) != 0 ||
                    !string.Equals(name.ToString(), verb, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!invoke)
                    return true;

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

    private static void RunVerb(string path, string verb)
    {
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb });
    }

    // The disk image a drive is mounted from: its full path, "" when the drive is a virtual disk whose file
    // cannot be named, or null for any other drive. Needs no elevation.
    internal static string? FindImageFile(string driveRoot)
    {
        if (!IsDriveRoot(driveRoot))
            return null;

        using SafeFileHandle volume = CreateFile($@"\\.\{driveRoot[0]}:", 0, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
        if (volume.IsInvalid)
            return null;

        const int bufferSize = 8192;
        nint buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            Marshal.Copy(new byte[bufferSize], 0, buffer, bufferSize);
            Marshal.WriteInt32(buffer, 0, 2); // STORAGE_DEPENDENCY_INFO_VERSION_2
            int used = 0;
            if (GetStorageDependencyInformation(volume, HostVolumes, bufferSize, buffer, ref used) != 0 ||
                Marshal.ReadInt32(buffer, 4) == 0)
                return null;

            // STORAGE_DEPENDENCY_INFO_TYPE_2: two flags (8 bytes), VIRTUAL_STORAGE_TYPE (20), AncestorLevel (4),
            // then DependencyDeviceName, HostVolumeName, DependentVolumeName, DependentVolumeRelativePath.
            nint entry = buffer + 8;
            string? hostVolume = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 32 + IntPtr.Size));
            string? relativePath = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 32 + 3 * IntPtr.Size));
            if (string.IsNullOrEmpty(hostVolume) || string.IsNullOrEmpty(relativePath))
                return "";

            var mountPoints = new StringBuilder(1024);
            if (!GetVolumePathNamesForVolumeName(hostVolume + @"\", mountPoints, mountPoints.Capacity, out _) ||
                mountPoints.Length == 0)
                return "";
            return Path.Combine(mountPoints.ToString(), relativePath.TrimStart('\\'));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const int HostVolumes = 0x1; // GET_STORAGE_DEPENDENCY_FLAG_HOST_VOLUMES
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition,
        uint flags, nint template);

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern int GetStorageDependencyInformation(SafeFileHandle handle, int flags, int size, nint info, ref int used);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNamesForVolumeName(string volume, StringBuilder names, int length, out int returned);
}
