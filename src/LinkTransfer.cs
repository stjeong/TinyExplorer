using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TinyExplorer;

// Copies or moves items that hold symbolic links or junctions, which the shell's copy engine cannot take to
// another drive: it copies what a link points to instead of the link, and on a link whose target is gone (as in
// a Hugging Face cache, once its blobs folder has moved ahead of the snapshot links) it retries forever.
// Here every link is made again as the same kind of link with the same target, and everything else is copied.
internal static class LinkTransfer
{
    internal sealed record Scan(int Links, long Files, long Bytes);

    internal sealed record Progress(long Files, long Bytes, string Current);

    internal sealed record Result(string[] Created, IReadOnlyList<string> Failures, bool Cancelled);

    // The links among the items and, for the progress, how many files and bytes there are. A link is counted,
    // not followed.
    internal static Scan Count(string[] sources)
    {
        int links = 0;
        long files = 0, bytes = 0;
        var pending = new Stack<FileSystemInfo>();
        foreach (string source in sources)
        {
            if (Info(source) is { } info)
                pending.Push(info);
        }
        while (pending.Count > 0)
        {
            FileSystemInfo entry = pending.Pop();
            if (IsLink(entry))
                links++;
            else if (entry is DirectoryInfo directory)
            {
                try
                {
                    foreach (FileSystemInfo child in directory.EnumerateFileSystemInfos("*", Shallow))
                        pending.Push(child);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else if (entry is FileInfo file)
            {
                files++;
                bytes += file.Length;
            }
        }
        return new Scan(links, files, bytes);
    }

    internal static Result Run(string[] sources, string destination, bool move, Func<string, string> targetName,
        IProgress<Progress> progress, CancellationToken cancel)
    {
        var state = new State(progress, cancel);
        var created = new List<string>();
        foreach (string source in sources)
        {
            if (cancel.IsCancellationRequested)
                break;
            string trimmed = Path.TrimEndingDirectorySeparator(source);
            string target = Path.Combine(destination, targetName(trimmed));
            if (Info(trimmed) is not { } info)
            {
                state.Fail(trimmed, "찾을 수 없습니다.");
                continue;
            }
            if (info is DirectoryInfo && !IsLink(info) && IsSameOrInside(target, trimmed))
            {
                state.Fail(trimmed, "폴더를 자기 자신 안으로 복사하거나 이동할 수 없습니다.");
                continue;
            }

            int failuresBefore = state.Failures.Count;
            Transfer(info, target, state);
            if (Info(target) is not null)
                created.Add(target);
            // A move takes the original away only once all of it arrived.
            if (move && !cancel.IsCancellationRequested && state.Failures.Count == failuresBefore)
                Delete(info, state);
        }
        state.Report(force: true);
        return new Result([.. created], state.Failures, cancel.IsCancellationRequested);
    }

    private sealed class State(IProgress<Progress> progress, CancellationToken cancel)
    {
        internal List<string> Failures { get; } = [];
        internal CancellationToken Cancel { get; } = cancel;
        internal long Files;
        internal long Bytes;
        internal string Current = "";
        private long lastReport;

        internal void Fail(string path, string message) => Failures.Add($"{path} — {message}");

        internal void Report(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && now - lastReport < 200)
                return;
            lastReport = now;
            progress.Report(new Progress(Files, Bytes, Current));
        }
    }

    private static void Transfer(FileSystemInfo source, string target, State state)
    {
        if (state.Cancel.IsCancellationRequested)
            return;
        state.Current = source.FullName;
        state.Report();
        try
        {
            if (IsLink(source))
                CopyLink(source, target);
            else if (source is DirectoryInfo directory)
            {
                if (File.Exists(target))
                    throw new IOException("같은 이름의 파일이 있습니다.");
                Directory.CreateDirectory(target);
                foreach (FileSystemInfo child in directory.EnumerateFileSystemInfos("*", Shallow))
                    Transfer(child, Path.Combine(target, child.Name), state);
                var copied = new DirectoryInfo(target);
                copied.Attributes = directory.Attributes & ~FileAttributes.ReparsePoint;
                copied.LastWriteTimeUtc = directory.LastWriteTimeUtc;
            }
            else
            {
                CopyFile((FileInfo)source, target, state);
                state.Files++;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            state.Fail(source.FullName, ex.Message);
        }
    }

    // The link is made again with the target it was given, so a relative one keeps pointing inside the copy.
    private static void CopyLink(FileSystemInfo source, string target)
    {
        string linkTarget = source.LinkTarget ?? throw new IOException("링크의 대상을 읽을 수 없습니다.");
        if (Info(target) is { } existing)
        {
            if (IsLink(existing) || existing is FileInfo)
                RemoveEntry(existing);
            else
                throw new IOException("같은 이름의 폴더가 있습니다.");
        }

        if (source is DirectoryInfo && ReparseTag(source.FullName) == MountPointTag)
            CreateJunction(target, linkTarget);
        else if (source is DirectoryInfo)
            Directory.CreateSymbolicLink(target, linkTarget);
        else
            File.CreateSymbolicLink(target, linkTarget);
    }

    private static void CopyFile(FileInfo source, string target, State state)
    {
        if (Directory.Exists(target))
            throw new IOException("같은 이름의 폴더가 있습니다.");
        if (File.Exists(target))
            File.SetAttributes(target, FileAttributes.Normal);
        long before = state.Bytes;
        CopyProgressRoutine callback = (_, transferred, _, _, _, _, _, _, _) =>
        {
            state.Bytes = before + transferred;
            state.Report();
            return state.Cancel.IsCancellationRequested ? ProgressCancel : ProgressContinue;
        };
        int cancelFlag = 0;
        if (!CopyFileEx(source.FullName, target, callback, 0, ref cancelFlag, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == RequestAborted && state.Cancel.IsCancellationRequested)
                throw new OperationCanceledException();
            throw new Win32Exception(error);
        }
        GC.KeepAlive(callback);
        state.Bytes = before + source.Length;
    }

    private static void Delete(FileSystemInfo entry, State state)
    {
        try
        {
            if (entry is DirectoryInfo directory && !IsLink(directory))
            {
                foreach (FileSystemInfo child in directory.EnumerateFileSystemInfos("*", Shallow))
                    Delete(child, state);
            }
            RemoveEntry(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.Fail(entry.FullName, "옮긴 뒤 원본을 지우지 못했습니다: " + ex.Message);
        }
    }

    // Removes one entry; a link goes, never what it points to.
    private static void RemoveEntry(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
            entry.Attributes &= ~FileAttributes.ReadOnly;
        if (entry is DirectoryInfo)
            Directory.Delete(entry.FullName, recursive: false);
        else
            File.Delete(entry.FullName);
    }

    internal static bool IsLink(FileSystemInfo? entry) =>
        entry is not null && entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;

    // The entry itself, also a link whose target is gone; null when there is nothing at the path.
    internal static FileSystemInfo? Info(string path)
    {
        var file = new FileInfo(path);
        if ((int)file.Attributes == -1)
            return null;
        return file.Attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : file;
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly EnumerationOptions Shallow = new()
    {
        RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false
    };

    private const uint MountPointTag = 0xA0000003; // IO_REPARSE_TAG_MOUNT_POINT

    internal static uint ReparseTag(string path)
    {
        using SafeFindHandle find = FindFirstFile(path, out FindData data);
        return find.IsInvalid ? 0 : data.Reserved0;
    }

    // A junction holds an absolute path; it is made as a junction again, not as a directory symbolic link,
    // because making those needs Developer Mode or administrator rights while junctions do not.
    private static void CreateJunction(string path, string target)
    {
        string full = Path.GetFullPath(target);
        string substitute = @"\??\" + full;
        byte[] substituteBytes = System.Text.Encoding.Unicode.GetBytes(substitute);
        byte[] printBytes = System.Text.Encoding.Unicode.GetBytes(full);
        // REPARSE_DATA_BUFFER for a mount point: both names, each followed by a null character.
        int pathBuffer = substituteBytes.Length + 2 + printBytes.Length + 2;
        int dataLength = 8 + pathBuffer;
        byte[] buffer = new byte[8 + dataLength];
        BitConverter.GetBytes(MountPointTag).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)dataLength).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8); // substitute name offset
        BitConverter.GetBytes((ushort)substituteBytes.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(substituteBytes.Length + 2)).CopyTo(buffer, 12); // print name offset
        BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buffer, 14);
        substituteBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + substituteBytes.Length + 2);

        Directory.CreateDirectory(path);
        try
        {
            using SafeFileHandle handle = CreateFile(path, GenericWrite, 0, 0, OpenExisting,
                BackupSemantics | OpenReparsePoint, 0);
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!DeviceIoControl(handle, SetReparsePoint, buffer, buffer.Length, 0, 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            Directory.Delete(path);
            throw;
        }
    }

    private delegate uint CopyProgressRoutine(long totalSize, long transferred, long streamSize, long streamTransferred,
        uint stream, uint reason, nint source, nint destination, nint data);

    private const uint ProgressContinue = 0, ProgressCancel = 1;
    private const int RequestAborted = 1235; // ERROR_REQUEST_ABORTED
    private const uint GenericWrite = 0x40000000, OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint SetReparsePoint = 0x000900A4; // FSCTL_SET_REPARSE_POINT

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(string source, string destination, CopyProgressRoutine progress, nint data,
        ref int cancel, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation,
        uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, nint output,
        int outputSize, out int returned, nint overlapped);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes;
        public long Created, Accessed, Written; // FILETIME, aligned to 4 bytes
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
    }

    private sealed class SafeFindHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFindHandle FindFirstFile(string path, out FindData data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(nint handle);
}
