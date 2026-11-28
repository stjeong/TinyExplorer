using System.Runtime.InteropServices;

namespace TinyExplorer;

internal static class ListViewSortHeader
{
    private const uint GetHeader = 0x101F;
    private const uint GetHeaderItem = 0x120B;
    private const uint SetHeaderItem = 0x120C;
    private const uint HeaderFormat = 0x0004;
    private const int SortUp = 0x0400;
    private const int SortDown = 0x0200;

    internal static void Set(ListView list, FolderSort? sort)
    {
        if (!list.IsHandleCreated)
            return;

        nint header = SendMessage(list.Handle, GetHeader, 0, 0);
        if (header == 0)
            return;

        for (int index = 0; index < list.Columns.Count; index++)
        {
            var item = new HeaderItem { Mask = HeaderFormat };
            if (SendMessage(header, GetHeaderItem, index, ref item) == 0)
                continue;

            int format = item.Format & ~(SortUp | SortDown);
            if (sort is { } active && index == (int)active.Column)
                format |= active.Descending ? SortDown : SortUp;
            if (format == item.Format)
                continue;

            item.Format = format;
            SendMessage(header, SetHeaderItem, index, ref item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeaderItem
    {
        internal uint Mask;
        internal int Width;
        internal nint Text;
        internal nint Bitmap;
        internal int TextCapacity;
        internal int Format;
        internal nint Data;
        internal int Image;
        internal int Order;
        internal uint Type;
        internal nint Filter;
        internal uint State;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, ref HeaderItem lParam);
}
