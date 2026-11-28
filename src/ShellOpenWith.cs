using System.Runtime.InteropServices;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TinyExplorer;

internal static class ShellOpenWith
{
    private const uint RecommendedOnly = 1;
    private const uint ExecuteSelection = 4;
    private const int Canceled = unchecked((int)0x800704C7);
    private static readonly Guid DataObjectHandler = new("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4");

    internal static IEnumerable<RecommendedApp> GetRecommended(string extension)
    {
        if (extension.Length == 0)
            yield break;

        int result = SHAssocEnumHandlers(extension, RecommendedOnly, out var handlers);
        if (handlers is null)
            yield break;

        try
        {
            if (result < 0)
                yield break;
            while (handlers.Next(1, out var handler, out uint count) == 0 && count == 1 && handler is not null)
            {
                if (handler.GetUIName(out string? name) == 0 && !string.IsNullOrWhiteSpace(name))
                    yield return new RecommendedApp(name, handler);
                else
                    Marshal.ReleaseComObject(handler);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(handlers);
        }
    }

    internal static void ChooseApp(string path, nint owner)
    {
        var info = new OpenAsInfo { File = path, Flags = ExecuteSelection };
        int result = SHOpenWithDialog(owner, in info);
        if (result != Canceled)
            Marshal.ThrowExceptionForHR(result);
    }

    internal sealed class RecommendedApp(string name, IAssocHandler handler) : IDisposable
    {
        internal string Name { get; } = name;

        internal void Open(string path)
        {
            Guid shellItemId = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, 0, in shellItemId, out var item);
            try
            {
                Guid dataObjectId = typeof(IDataObject).GUID;
                item.BindToHandler(0, in DataObjectHandler, in dataObjectId, out var data);
                try
                {
                    handler.Invoke(data);
                }
                finally
                {
                    Marshal.ReleaseComObject(data);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }

        public void Dispose() => Marshal.ReleaseComObject(handler);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        public nint FileClass;
        public uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHAssocEnumHandlers(string extension, uint filter, out IEnumAssocHandlers? handlers);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenWithDialog(nint owner, in OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [ComImport, Guid("973810AE-9599-4B88-9E4D-6EE98C9552DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint requested, out IAssocHandler? handler, out uint fetched);
    }

    [ComImport, Guid("F04061AC-1659-4A3F-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAssocHandler
    {
        // Unused slots precede Invoke in the native vtable.
        void GetName();
        [PreserveSig] int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
        void GetIconLocation();
        void IsRecommended();
        void MakeDefault();
        void Invoke(IDataObject data);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, in Guid handler, in Guid iid, out IDataObject data);
    }
}
