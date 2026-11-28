using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TinyExplorer;

internal static class FileLockProcesses
{
    private const int MoreData = 234;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenExisting = 3;
    private const uint ProcessIdsUsingFile = 47;
    private static readonly EnumerationOptions Descendants = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static string[] Find(FileSystemInfo entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var processes = new Dictionary<uint, string>();
        if (entry is DirectoryInfo directory)
        {
            AddDirectoryProcesses(directory.FullName, processes, token);
            try
            {
                foreach (string child in Directory.EnumerateDirectories(directory.FullName, "*", Descendants))
                    AddDirectoryProcesses(child, processes, token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Retain results already found if a directory disappears during enumeration.
            }
        }
        foreach (ProcessInfo process in FindWithRestartManager(entry, token))
            processes.TryAdd(process.Process.Id, Describe(process));
        token.ThrowIfCancellationRequested();
        return processes.Values.ToArray();
    }

    private static ProcessInfo[] FindWithRestartManager(FileSystemInfo entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (RmStartSession(out uint session, 0, new StringBuilder(33)) != 0)
            return [];

        try
        {
            IEnumerable<string> paths = entry is DirectoryInfo
                ? Directory.EnumerateFiles(entry.FullName, "*", Descendants)
                : [entry.FullName];
            bool registered = false;
            foreach (string[] batch in paths.Chunk(256))
            {
                token.ThrowIfCancellationRequested();
                registered |= RmRegisterResources(session, (uint)batch.Length, batch, 0, 0, 0, 0) == 0;
            }
            if (!registered)
                return [];

            ProcessInfo[]? processes = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                token.ThrowIfCancellationRequested();
                uint count = (uint)(processes?.Length ?? 0);
                int result = RmGetList(session, out uint needed, ref count, processes, out _);
                if (result == 0)
                    return processes?.Take((int)count).ToArray() ?? [];
                if (result != MoreData || needed == 0)
                    return [];

                processes = new ProcessInfo[needed];
            }
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        finally
        {
            RmEndSession(session);
        }
    }

    private static void AddDirectoryProcesses(string path, Dictionary<uint, string> processes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A process's working directory is held by an open directory handle, even in an empty folder.
        using SafeFileHandle directory = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0,
            OpenExisting, BackupSemantics, 0);
        if (directory.IsInvalid)
            return;

        for (int size = 256; size <= 1024 * 1024; size *= 2)
        {
            token.ThrowIfCancellationRequested();
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint status = NtQueryInformationFile(directory, out _, buffer, (uint)size, ProcessIdsUsingFile);
                if (status is 0x80000005 or 0xC0000004 or 0xC0000023)
                    continue;
                if (status != 0)
                    return;

                // A ULONG count is followed by a pointer-aligned array of ULONG_PTR process IDs.
                int count = Marshal.ReadInt32(buffer);
                if (count < 0 || count > size / IntPtr.Size - 1)
                    return;

                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    long id = Marshal.ReadIntPtr(buffer, (i + 1) * IntPtr.Size).ToInt64();
                    if (id > 0 && id <= int.MaxValue && id != Environment.ProcessId && !processes.ContainsKey((uint)id))
                        processes.Add((uint)id, DescribeDirectoryProcess((int)id));
                }
                return;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static string DescribeDirectoryProcess(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            string name = process.ProcessName;
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name += ".exe";
            return $"{name} (PID {id})";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return $"PID {id}";
        }
    }

    private static string Describe(ProcessInfo process)
    {
        string? name = !string.IsNullOrWhiteSpace(process.ApplicationName)
            ? process.ApplicationName : process.ServiceName;
        return string.IsNullOrWhiteSpace(name) ? $"PID {process.Process.Id}" : $"{name} (PID {process.Process.Id})";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        internal uint Id;
        internal FILETIME StartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        internal UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string ApplicationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string ServiceName;
        internal uint ApplicationType;
        internal uint ApplicationStatus;
        internal uint TerminalSessionId;
        internal int Restartable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        internal nint Status;
        internal nuint Information;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint NtQueryInformationFile(SafeFileHandle file, out IoStatusBlock ioStatus,
        nint information, uint length, uint informationClass);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, uint flags, StringBuilder sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint fileCount,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] files,
        uint appCount, nint apps, uint serviceCount, nint services);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] ProcessInfo[]? processes, out uint rebootReasons);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
