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
    // ShellExecute's registry verbs do not include it: run that item of the shell's own menu.
    internal static void Eject(string driveRoot, nint owner)
    {
        if (!ShellContextMenu.Invoke(driveRoot, "eject", owner))
            throw new IOException("이 드라이브에는 꺼내기 메뉴가 없습니다.");
    }

    internal static bool CanEject(string driveRoot) => ShellContextMenu.FindVerb(driveRoot, "eject") is not null;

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
