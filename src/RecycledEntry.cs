using System.Runtime.InteropServices;
using static TinyExplorer.ShellFileOperation;

namespace TinyExplorer;

internal sealed class RecycledEntry(string originalPath, IShellItem item)
{
    private static readonly Guid RecycleBinFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    private const uint NoConfirmation = 0x0010;
    private const uint NoErrorUi = 0x0400;
    private const uint WarnBeforePermanentDelete = 0x4000;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint EarlyFailure = 0x00100000;
    private const uint AddUndoRecord = 0x20000000;
    private const int RequiresElevation = unchecked((int)0x80270002); // COPYENGINE_E_REQUIRES_ELEVATION
    private const int SourceAccessDenied = unchecked((int)0x80270021);
    private const int SourceInUse = unchecked((int)0x80270027); // COPYENGINE_E_SHARING_VIOLATION_SRC
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int ShellUserCancelled = unchecked((int)0x80270000);
    private const int UserCancelled = unchecked((int)0x800704C7);

    internal string OriginalPath { get; } = originalPath;

    // Null when the user cancelled. Throws ElevationRequiredException when only an administrator may delete it.
    internal static RecycledEntry? Recycle(string path, nint owner) =>
        DeleteAll([path], owner, permanent: false, elevated: false) is { } outcomes ? Unwrap(outcomes[0]) : null;

    // Deletes without the Recycle Bin, so nothing can bring the item back. False when the user cancelled.
    internal static bool DeletePermanently(string path, nint owner)
    {
        if (DeleteAll([path], owner, permanent: true, elevated: false) is not { } outcomes)
            return false;
        Unwrap(outcomes[0]);
        return true;
    }

    // Deletes, as an administrator, items only an administrator may delete (most folders under Program Files):
    // Windows asks once, with its UAC prompt, for all of them. Null when the prompt was declined or the delete
    // cancelled; otherwise, for each path in order, the recycled entry (null for a permanent delete) or the error.
    internal static Outcome[]? DeleteAsAdministrator(string[] paths, nint owner, bool permanent) =>
        DeleteAll(paths, owner, permanent, elevated: true);

    // A network share has no Recycle Bin, so what is deleted from it is gone for good, as in Windows Explorer.
    internal static bool HasRecycleBin(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal) &&
                !full.StartsWith(@"\\?\", StringComparison.Ordinal) && !full.StartsWith(@"\\.\", StringComparison.Ordinal))
                return false;
            return Path.GetPathRoot(full) is not { Length: > 0 } root || new DriveInfo(root).DriveType != DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return true;
        }
    }

    internal readonly record struct Outcome(RecycledEntry? Recycled, Exception? Error);

    private static RecycledEntry? Unwrap(Outcome outcome) =>
        outcome.Error is { } error ? throw error : outcome.Recycled;

    // Null when the user cancelled; else one outcome per path.
    private static Outcome[]? DeleteAll(string[] paths, nint owner, bool permanent, bool elevated)
    {
        IFileOperation operation;
        try
        {
            operation = elevated ? CreateElevatedOperation(owner) : CreateOperation();
        }
        catch (COMException ex) when (ex.HResult is ShellUserCancelled or UserCancelled)
        {
            return null;
        }

        var sources = new List<IShellItem>();
        var results = new DeleteResult[paths.Length];
        try
        {
            operation.SetOwnerWindow(owner);
            // Without the shell's own elevation prompt: an item that needs it fails with RequiresElevation, and the app
            // asks once for all such items before deleting them as an administrator.
            uint flags = NoConfirmation | NoErrorUi | EarlyFailure |
                (permanent ? 0 : WarnBeforePermanentDelete | RecycleOnDelete | AddUndoRecord);
            operation.SetOperationFlags(flags);
            for (int index = 0; index < paths.Length; index++)
            {
                IShellItem source = CreateItem(paths[index]);
                sources.Add(source);
                results[index] = new DeleteResult(permanent);
                operation.DeleteItem(source, results[index]);
            }

            bool aborted;
            try
            {
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out aborted);
            }
            catch (COMException ex) when (ex.HResult is ShellUserCancelled or UserCancelled)
            {
                return null;
            }
            // One item with an error (EarlyFailure) stops the rest; each sink then tells what became of its item.
            catch (COMException ex) when (paths.Length == 1)
            {
                return [new Outcome(null, results[0].NotRecyclable ? new NotRecyclableException() : Describe(ex.HResult, ex, elevated))];
            }
            catch (COMException)
            {
                aborted = true;
            }

            // A single item the user stopped before it started is a cancel, not an error.
            if (paths.Length == 1 && aborted && results[0].DeleteError == 0 && results[0].RecycledItem is null &&
                Path.Exists(paths[0]))
                return null;

            var outcomes = new Outcome[paths.Length];
            for (int index = 0; index < paths.Length; index++)
            {
                DeleteResult result = results[index];
                if (result.DeleteError is ShellUserCancelled or UserCancelled)
                    return null;
                outcomes[index] = result.NotRecyclable ? new Outcome(null, new NotRecyclableException())
                    : result.RecycledItem is { } recycled ? new Outcome(new RecycledEntry(paths[index], recycled), null)
                    : result.DeleteError < 0 ? new Outcome(null, Describe(result.DeleteError, null, elevated))
                    : Path.Exists(paths[index]) ? new Outcome(null, new IOException("항목을 삭제하지 못했습니다."))
                    : !permanent ? new Outcome(null, new IOException("Windows 휴지통에서 삭제된 항목을 확인할 수 없습니다."))
                    : default;
            }
            return outcomes;
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            foreach (IShellItem source in sources)
                Marshal.ReleaseComObject(source);
        }
    }

    // The copy engine's codes share their facility number with Network Access Protection, so Windows describes
    // some of them with NAP's texts ("An SoH was missing from the NAP packet." for the need of administrator
    // rights); these get texts of their own. Access denied to this process, not run as an administrator, may be
    // granted to an administrator (most folders under Program Files), so it is offered to delete it as one.
    private static Exception Describe(int error, Exception? inner, bool elevated) => error switch
    {
        RequiresElevation or SourceAccessDenied or AccessDenied when !elevated && !Environment.IsPrivilegedProcess =>
            new ElevationRequiredException(inner),
        SourceInUse => new IOException("다른 프로그램이 사용 중인 파일이 있어 삭제하지 못했습니다.", inner),
        RequiresElevation or SourceAccessDenied or AccessDenied => new UnauthorizedAccessException(
            "Windows가 항목의 삭제 권한을 거부했습니다. 폴더와 상위 폴더의 보안 권한을 확인하세요.", inner),
        _ when (error & 0xFFFF0000) == 0x80270000 =>
            new IOException($"Windows 파일 작업 오류 (0x{error:X8})", inner),
        _ => inner ?? Marshal.GetExceptionForHR(error) ?? new IOException($"오류 0x{error:X8}")
    };

    // The shell's file operation object, run as an administrator through the COM elevation moniker; Windows shows
    // its UAC prompt over the owner window.
    private static IFileOperation CreateElevatedOperation(nint owner)
    {
        var options = new BindOptions3
        {
            Size = (uint)Marshal.SizeOf<BindOptions3>(),
            ClassContext = 4, // CLSCTX_LOCAL_SERVER
            Window = owner
        };
        Guid id = typeof(IFileOperation).GUID;
        CoGetObject("Elevation:Administrator!new:{3AD05575-8857-4850-9277-11B85BDB8E09}", ref options, in id, out object created);
        return (IFileOperation)created;
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void CoGetObject(string name, ref BindOptions3 options, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out object result);

    [StructLayout(LayoutKind.Sequential)]
    private struct BindOptions3
    {
        public uint Size;
        public uint Flags;
        public uint Mode;
        public uint TickCountDeadline;
        public uint TrackFlags;
        public uint ClassContext;
        public uint Locale;
        public nint ServerInfo;
        public nint Window;
    }

    internal void Restore(nint owner)
    {
        if (Path.Exists(OriginalPath))
            throw new IOException("원래 위치에 같은 이름의 항목이 있습니다.");

        SHGetIDListFromObject(item, out nint recycledId);
        try
        {
            RestoreFromRecycleBin(ILFindLastID(recycledId), owner);
            if (!Path.Exists(OriginalPath))
                throw new IOException("Windows 휴지통에서 항목을 복원하지 못했습니다.");
        }
        finally
        {
            Marshal.FreeCoTaskMem(recycledId);
        }
    }

    private static void RestoreFromRecycleBin(nint recycledId, nint owner)
    {
        SHGetKnownFolderIDList(in RecycleBinFolder, 0, 0, out nint binId);
        try
        {
            Guid folderId = typeof(IShellFolder).GUID;
            SHBindToObject(0, binId, 0, in folderId, out var bin);
            try
            {
                bin.EnumObjects(owner, 0x60, out var children); // SHCONTF_FOLDERS | SHCONTF_NONFOLDERS
                if (children is null)
                    throw new FileNotFoundException("휴지통에 복원할 항목이 없습니다.");
                try
                {
                    while (children.Next(1, out nint child, out _) == 0)
                    {
                        try
                        {
                            if (bin.CompareIDs(0x10000000, recycledId, child) == 0) // SHCIDS_CANONICALONLY
                            {
                                InvokeRestore(bin, child, owner);
                                return;
                            }
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem(child);
                        }
                    }
                    throw new FileNotFoundException("휴지통에 복원할 항목이 없습니다.");
                }
                finally
                {
                    Marshal.ReleaseComObject(children);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(bin);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(binId);
        }
    }

    private static void InvokeRestore(IShellFolder bin, nint child, nint owner)
    {
        Guid contextMenuId = typeof(IContextMenu).GUID;
        bin.GetUIObjectOf(owner, 1, in child, in contextMenuId, 0, out var menu);
        try
        {
            var command = new InvokeCommandInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeCommandInfo>(),
                Mask = 0x4000, // CMIC_MASK_NOASYNC
                Owner = owner,
                Verb = "undelete",
                Show = 1
            };
            menu.InvokeCommand(in command);
        }
        finally
        {
            Marshal.ReleaseComObject(menu);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object source, out nint id);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint ILFindLastID(nint id);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetKnownFolderIDList(in Guid folder, uint flags, nint token, out nint id);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHBindToObject(nint folder, nint id, nint bindContext, in Guid iid, out IShellFolder result);

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects(nint owner, uint flags, out IEnumIdList? items);
        void BindToObject();
        void BindToStorage();
        [PreserveSig] int CompareIDs(nint flags, nint first, nint second);
        void CreateViewObject();
        void GetAttributesOf();
        void GetUIObjectOf(nint owner, uint count, in nint items, in Guid iid, nint reserved, out IContextMenu menu);
    }

    [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumIdList
    {
        [PreserveSig] int Next(uint count, out nint item, out uint fetched);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        void QueryContextMenu();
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

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeleteResult(bool permanent) : IFileOperationProgressSink
    {
        private const uint RecycleIfPossible = 0x80;
        internal IShellItem? RecycledItem { get; private set; }
        internal int DeleteError { get; private set; }
        internal bool NotRecyclable { get; private set; }

        public void PreDeleteItem(uint flags, IShellItem item)
        {
            if (!permanent && (flags & RecycleIfPossible) == 0)
            {
                NotRecyclable = true;
                throw new COMException("이 항목은 휴지통으로 보낼 수 없습니다.", unchecked((int)0x80004005));
            }
        }

        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
            // A permanent delete reports every item inside a folder; the first failure is the one to show.
            if (!permanent || DeleteError >= 0)
                DeleteError = result;
            if (result >= 0)
                RecycledItem = created;
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IShellItem item, nint name) { }
        public void PostRenameItem(uint flags, IShellItem item, nint name, int result, IShellItem? created) { }
        public void PreMoveItem(uint flags, IShellItem item, IShellItem destination, nint name) { }
        public void PostMoveItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created) { }
        public void PreCopyItem(uint flags, IShellItem item, IShellItem destination, nint name) { }
        public void PostCopyItem(uint flags, IShellItem item, IShellItem destination, nint name, int result, IShellItem? created) { }
        public void PreNewItem(uint flags, IShellItem destination, nint name) { }
        public void PostNewItem(uint flags, IShellItem destination, nint name, nint template, uint attributes, int result, IShellItem? created) { }
        public void UpdateProgress(uint total, uint completed) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}

// Windows lets only an administrator delete the item.
internal sealed class ElevationRequiredException(Exception? inner)
    : IOException("관리자 권한이 있어야 삭제할 수 있습니다.", inner);

// The item's drive has no Recycle Bin (a network share), so it can only be deleted for good.
internal sealed class NotRecyclableException()
    : IOException("휴지통으로 이동할 수 없는 위치입니다. Shift+Delete로 완전히 삭제하세요.");
