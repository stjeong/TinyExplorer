using System.Runtime.InteropServices;

namespace TinyExplorer;

// Public, with its IShellItem and IFileOperationProgressSink: COM finds a .NET object's interface for another process
// (the shell's file operation run as an administrator) only when that interface is public.
public static class ShellFileOperation
{
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    internal static IFileOperation CreateOperation() =>
        (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!)!;

    internal static IShellItem CreateItem(string path)
    {
        Guid id = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, 0, in id, out var item);
        return item;
    }

    // Both return the paths of the items created directly in the destination, which can differ from the
    // source names (a "- Copy" name, or one the user picked in a conflict).
    internal static Task<string[]> CopyAsync(string[] paths, string destinationPath, nint owner) =>
        RunAsync(owner, () => Transfer(paths, destinationPath, owner, move: false));

    internal static Task<string[]> MoveAsync(string[] paths, string destinationPath, nint owner) =>
        RunAsync(owner, () => Transfer(paths, destinationPath, owner, move: true));

    private static readonly Dictionary<nint, int> running = [];

    // Whether a file operation shown over this window is still running; closing the window would take its
    // progress and conflict windows with it.
    internal static bool IsRunning(nint owner)
    {
        lock (running)
            return running.ContainsKey(owner);
    }

    // Runs a shell file operation on a thread of its own, as Windows Explorer does: PerformOperations does all
    // the copying on the thread that calls it, so on the UI thread a large copy left the window not responding.
    // The shell's progress and conflict windows still belong to owner. It is a foreground thread, so quitting
    // TinyExplorer does not cut a move off halfway.
    internal static Task<T> RunAsync<T>(nint owner, Func<T> operation)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (running)
            running[owner] = running.GetValueOrDefault(owner) + 1;
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(operation());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            finally
            {
                lock (running)
                {
                    if (--running[owner] == 0)
                        running.Remove(owner);
                }
            }
        })
        { Name = "Shell file operation", IsBackground = false };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    // The name for a copy made beside its original: "name - Copy.ext", then "name - Copy (2).ext" and so on.
    // Names already given out are in taken, and the new one is added to it.
    internal static string NameForCopy(string source, HashSet<string> taken)
    {
        string folder = Path.GetDirectoryName(source)!;
        string name = Path.GetFileName(source);
        // A folder's name has no extension, and neither has a name such as .gitignore.
        string extension = Directory.Exists(source) ? "" : Path.GetExtension(name);
        if (extension.Length == name.Length)
            extension = "";
        string stem = name[..^extension.Length] + " - Copy";
        for (int number = 1; ; number++)
        {
            string candidate = (number == 1 ? stem : $"{stem} ({number})") + extension;
            if (!Path.Exists(Path.Combine(folder, candidate)) && taken.Add(candidate))
                return candidate;
        }
    }

    private static string[] Transfer(string[] paths, string destinationPath, nint owner, bool move)
    {
        var result = new TransferResult(destinationPath);
        var operation = CreateOperation();
        var copyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nativeNames = new List<nint>();
        string target = Path.TrimEndingDirectorySeparator(destinationPath);
        try
        {
            var destination = CreateItem(destinationPath);
            try
            {
                operation.SetOwnerWindow(owner);
                foreach (string path in paths)
                {
                    var item = CreateItem(path);
                    try
                    {
                        if (move)
                            operation.MoveItem(item, destination, 0, result);
                        else
                        {
                            // A copy into the folder the item is in gets a new name instead of a conflict.
                            string source = Path.TrimEndingDirectorySeparator(path);
                            nint name = 0;
                            if (string.Equals(Path.GetDirectoryName(source), target, StringComparison.OrdinalIgnoreCase))
                            {
                                name = Marshal.StringToCoTaskMemUni(NameForCopy(source, copyNames));
                                nativeNames.Add(name);
                            }
                            operation.CopyItem(item, destination, name, result);
                        }
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                operation.PerformOperations();
            }
            finally { Marshal.ReleaseComObject(destination); }
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            foreach (nint name in nativeNames)
                Marshal.FreeCoTaskMem(name);
        }
        return [.. result.Created];
    }

    internal static string? GetFileSystemPath(IShellItem item)
    {
        const uint FileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
        try
        {
            item.GetDisplayName(FileSystemPath, out string path);
            return path;
        }
        catch (COMException)
        {
            return null;
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class TransferResult(string destinationPath) : IFileOperationProgressSink
    {
        private readonly string destination = Path.TrimEndingDirectorySeparator(destinationPath);
        internal List<string> Created { get; } = [];

        private void Add(int result, IShellItem? created)
        {
            // Items inside a copied folder are reported too; keep only the top-level ones.
            if (result >= 0 && created is not null && GetFileSystemPath(created) is { } path &&
                string.Equals(Path.GetDirectoryName(path), destination, StringComparison.OrdinalIgnoreCase))
                Created.Add(path);
        }

        public void PostCopyItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created) =>
            Add(result, created);
        public void PostMoveItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created) =>
            Add(result, created);
        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IShellItem item, nint name) { }
        public void PostRenameItem(uint flags, IShellItem item, nint name, int result, IShellItem? created) { }
        public void PreMoveItem(uint flags, IShellItem item, IShellItem destination, nint name) { }
        public void PreCopyItem(uint flags, IShellItem item, IShellItem destination, nint name) { }
        public void PreDeleteItem(uint flags, IShellItem item) { }
        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) { }
        public void PreNewItem(uint flags, IShellItem destination, nint name) { }
        public void PostNewItem(uint flags, IShellItem destination, nint name, nint template, uint attributes, int result, IShellItem? created) { }
        public void UpdateProgress(uint total, uint completed) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        // Unused members preserve the Windows COM vtable slots.
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        // Unused members preserve the Windows COM vtable slots.
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem(IShellItem item, IShellItem destination, nint name, IFileOperationProgressSink? sink);
        void MoveItems();
        void CopyItem(IShellItem item, IShellItem destination, nint name, IFileOperationProgressSink? sink);
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, IShellItem item, nint name);
        void PostRenameItem(uint flags, IShellItem item, nint name, int result, IShellItem? created);
        void PreMoveItem(uint flags, IShellItem item, IShellItem destination, nint name);
        void PostMoveItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created);
        void PreCopyItem(uint flags, IShellItem item, IShellItem destination, nint name);
        void PostCopyItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created);
        void PreDeleteItem(uint flags, IShellItem item);
        void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        void PreNewItem(uint flags, IShellItem destination, nint name);
        void PostNewItem(uint flags, IShellItem destination, nint name, nint template, uint attributes, int result, IShellItem? created);
        void UpdateProgress(uint total, uint completed);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }
}
