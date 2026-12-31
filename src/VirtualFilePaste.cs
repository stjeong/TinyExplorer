using System.Runtime.InteropServices;
using System.Text;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using ComIStream = System.Runtime.InteropServices.ComTypes.IStream;
using FORMATETC = System.Runtime.InteropServices.ComTypes.FORMATETC;
using STGMEDIUM = System.Runtime.InteropServices.ComTypes.STGMEDIUM;
using TYMED = System.Runtime.InteropServices.ComTypes.TYMED;
using DVASPECT = System.Runtime.InteropServices.ComTypes.DVASPECT;

namespace TinyExplorer;

// Copies virtual files on the clipboard (FileGroupDescriptorW + FileContents), such as files copied on the
// other side of a Remote Desktop connection, by reading each file's contents itself. Used when the shell's
// own paste refuses the clipboard.
internal static class VirtualFilePaste
{
    private const int FileDescriptorSize = 592; // FILEDESCRIPTORW
    private const uint FdAttributes = 0x4;
    private const uint FdWriteTime = 0x20;
    private const uint FileAttributeDirectory = 0x10;

    internal sealed record Entry(int Index, string RelativePath, bool IsDirectory, DateTime? LastWriteTimeUtc);

    // Reads the descriptor list; null when the clipboard has none.
    internal static Entry[]? ReadEntries()
    {
        Entry[]? entries = null;
        RunOnStaThread(() => entries = WithClipboard(ReadEntries));
        return entries;
    }

    // Copies the entries into destination on a background thread; skip names entries not to write.
    // Returns the top-level paths created.
    internal static Task<string[]> CopyAsync(string destination, IReadOnlySet<int> skip, IProgress<string> progress)
    {
        var completion = new TaskCompletionSource<string[]>();
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(WithClipboard(data => Copy(data, destination, skip, progress)) ?? []);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        { IsBackground = true, Name = "Virtual file paste" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static string TargetPath(string destination, Entry entry) => Path.Combine(destination, entry.RelativePath);

    // The items the entries make directly in destination: each file or folder at the top of what was copied.
    internal static string[] TopLevelPaths(string destination, IEnumerable<Entry> entries) =>
        entries.Select(entry => Path.Combine(destination, entry.RelativePath.Split('\\')[0]))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string[] Copy(ComIDataObject data, string destination, IReadOnlySet<int> skip, IProgress<string> progress)
    {
        Entry[] entries = ReadEntries(data) ?? throw new IOException("클립보드에 붙여넣을 파일이 없습니다.");
        short contents = (short)DataFormats.GetFormat("FileContents").Id;
        int done = 0;
        foreach (Entry entry in entries)
        {
            string target = TargetPath(destination, entry);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(target);
            }
            else if (!skip.Contains(entry.Index))
            {
                progress.Report($"붙여넣는 중… ({++done}/{entries.Count(e => !e.IsDirectory)}) {entry.RelativePath}");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                WriteContents(data, contents, entry.Index, target);
                if (entry.LastWriteTimeUtc is { } time)
                    File.SetLastWriteTimeUtc(target, time);
            }
            else
            {
                done++;
            }
        }
        return TopLevelPaths(destination, entries);
    }

    private static void WriteContents(ComIDataObject data, short format, int index, string target)
    {
        var request = new FORMATETC
        {
            cfFormat = format,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = index,
            tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
        };
        data.GetData(ref request, out STGMEDIUM medium);
        try
        {
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            if (medium.tymed == TYMED.TYMED_ISTREAM)
            {
                var stream = (ComIStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                try
                {
                    CopyStream(stream, output);
                }
                finally
                {
                    Marshal.ReleaseComObject(stream);
                }
            }
            else if (medium.tymed == TYMED.TYMED_HGLOBAL)
            {
                nint pointer = GlobalLock(medium.unionmember);
                try
                {
                    var bytes = new byte[(int)GlobalSize(medium.unionmember)];
                    Marshal.Copy(pointer, bytes, 0, bytes.Length);
                    output.Write(bytes);
                }
                finally
                {
                    GlobalUnlock(medium.unionmember);
                }
            }
            else
            {
                throw new IOException("클립보드의 파일 내용을 읽을 수 없습니다.");
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static void CopyStream(ComIStream stream, Stream output)
    {
        var buffer = new byte[1 << 20];
        nint countPointer = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            while (true)
            {
                stream.Read(buffer, buffer.Length, countPointer);
                int count = Marshal.ReadInt32(countPointer);
                if (count <= 0)
                    break;
                output.Write(buffer, 0, count);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(countPointer);
        }
    }

    private static Entry[]? ReadEntries(ComIDataObject data)
    {
        var request = new FORMATETC
        {
            cfFormat = (short)DataFormats.GetFormat("FileGroupDescriptorW").Id,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL
        };
        if (data.QueryGetData(ref request) != 0)
            return null;

        data.GetData(ref request, out STGMEDIUM medium);
        try
        {
            nint pointer = GlobalLock(medium.unionmember);
            try
            {
                int count = Marshal.ReadInt32(pointer);
                var entries = new Entry[count];
                for (int i = 0; i < count; i++)
                {
                    nint descriptor = pointer + 4 + i * FileDescriptorSize;
                    uint flags = (uint)Marshal.ReadInt32(descriptor);
                    uint attributes = (uint)Marshal.ReadInt32(descriptor + 36);
                    long writeTime = Marshal.ReadInt64(descriptor + 56);
                    string name = Marshal.PtrToStringUni(descriptor + 72, 260);
                    int end = name.IndexOf('\0');
                    name = (end >= 0 ? name[..end] : name).Replace('/', '\\').TrimStart('\\');
                    entries[i] = new Entry(i, SafeRelativePath(name), (flags & FdAttributes) != 0 &&
                        (attributes & FileAttributeDirectory) != 0,
                        (flags & FdWriteTime) != 0 && writeTime > 0 ? DateTime.FromFileTimeUtc(writeTime) : null);
                }
                return entries;
            }
            finally
            {
                GlobalUnlock(medium.unionmember);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    // Keeps a descriptor's name inside the destination folder.
    private static string SafeRelativePath(string name)
    {
        var parts = name.Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part is not "." and not "..")
            .Select(part =>
            {
                var builder = new StringBuilder(part);
                foreach (char invalid in Path.GetInvalidFileNameChars())
                    builder.Replace(invalid, '_');
                return builder.ToString();
            })
            .ToArray();
        if (parts.Length == 0)
            throw new IOException($"잘못된 파일 이름입니다: {name}");
        return string.Join('\\', parts);
    }

    private static T? WithClipboard<T>(Func<ComIDataObject, T?> read)
    {
        OleInitialize(0);
        try
        {
            Marshal.ThrowExceptionForHR(OleGetClipboard(out ComIDataObject data));
            try
            {
                return read(data);
            }
            finally
            {
                Marshal.ReleaseComObject(data);
            }
        }
        finally
        {
            OleUninitialize();
        }
    }

    private static void RunOnStaThread(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            action();
            return;
        }
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            throw error;
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(nint reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();

    [DllImport("ole32.dll")]
    private static extern int OleGetClipboard(out ComIDataObject data);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint memory);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint memory);
}
