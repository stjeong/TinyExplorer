using System.Runtime.InteropServices;

namespace TinyExplorer;

internal static class ShellFileOperation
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

    internal static void Copy(string[] paths, string destinationPath, nint owner) =>
        Transfer(paths, destinationPath, owner, move: false);

    internal static void Move(string[] paths, string destinationPath, nint owner) =>
        Transfer(paths, destinationPath, owner, move: true);

    private static void Transfer(string[] paths, string destinationPath, nint owner, bool move)
    {
        var operation = CreateOperation();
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
                            operation.MoveItem(item, destination, 0, 0);
                        else
                            operation.CopyItem(item, destination, 0, 0);
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                operation.PerformOperations();
            }
            finally { Marshal.ReleaseComObject(destination); }
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem;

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
        void MoveItem(IShellItem item, IShellItem destination, nint name, nint sink);
        void MoveItems();
        void CopyItem(IShellItem item, IShellItem destination, nint name, nint sink);
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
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
