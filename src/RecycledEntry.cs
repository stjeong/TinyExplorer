using System.Runtime.InteropServices;

namespace TinyExplorer;

internal sealed class RecycledEntry(string originalPath, RecycledEntry.IShellItem item)
{
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid RecycleBinFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    private const uint NoConfirmation = 0x0010;
    private const uint NoErrorUi = 0x0400;
    private const uint WarnBeforePermanentDelete = 0x4000;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint EarlyFailure = 0x00100000;
    private const uint AddUndoRecord = 0x20000000;

    internal string OriginalPath { get; } = originalPath;

    internal static RecycledEntry? Recycle(string path, nint owner)
    {
        Guid shellItemId = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, 0, in shellItemId, out var source);
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
        var result = new DeleteResult();
        try
        {
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(NoConfirmation | NoErrorUi | WarnBeforePermanentDelete |
                RecycleOnDelete | EarlyFailure | AddUndoRecord);
            operation.DeleteItem(source, result);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (result.RecycledItem is { } recycledItem)
                return new RecycledEntry(path, recycledItem);
            if (aborted && result.DeleteError == 0)
                return null;
            if (result.DeleteError < 0)
                Marshal.ThrowExceptionForHR(result.DeleteError);
            throw new IOException("Windows 휴지통에서 삭제된 항목을 확인할 수 없습니다.");
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            Marshal.ReleaseComObject(source);
        }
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object source, out nint id);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint ILFindLastID(nint id);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetKnownFolderIDList(in Guid folder, uint flags, nint token, out nint id);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHBindToObject(nint folder, nint id, nint bindContext, in Guid iid, out IShellFolder result);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem;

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

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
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
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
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

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeleteResult : IFileOperationProgressSink
    {
        private const uint RecycleIfPossible = 0x80;
        internal IShellItem? RecycledItem { get; private set; }
        internal int DeleteError { get; private set; }

        public void PreDeleteItem(uint flags, IShellItem item)
        {
            if ((flags & RecycleIfPossible) == 0)
                throw new COMException("이 항목은 휴지통으로 보낼 수 없습니다.", unchecked((int)0x80004005));
        }

        public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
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
