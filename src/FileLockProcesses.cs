using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace TinyExplorer;

internal static class FileLockProcesses
{
    private const int MoreData = 234;

    internal static string[] Find(FileSystemInfo entry)
    {
        if (RmStartSession(out uint session, 0, new StringBuilder(33)) != 0)
            return [];

        try
        {
            IEnumerable<string> paths = entry is DirectoryInfo
                ? Directory.EnumerateFiles(entry.FullName, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                })
                : [entry.FullName];
            bool registered = false;
            foreach (string[] batch in paths.Chunk(256))
                registered |= RmRegisterResources(session, (uint)batch.Length, batch, 0, 0, 0, 0) == 0;
            if (!registered)
                return [];

            ProcessInfo[]? processes = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint count = (uint)(processes?.Length ?? 0);
                int result = RmGetList(session, out uint needed, ref count, processes, out _);
                if (result == 0)
                    return processes?.Take((int)count).Select(Describe).ToArray() ?? [];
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
