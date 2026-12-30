using System.Runtime.InteropServices;

namespace TinyExplorer;

// The list's columns, one per EntryColumn and in its order, then "위치" while search results show. Right-clicking
// the header offers fitting a column, or all of them, to their contents, and choosing which columns show.
// A ListView cannot hide a column, and removing one would shift the rows' cells, so a hidden column is one
// kept at zero width that the user cannot drag open.
internal sealed partial class ExplorerTab
{
    // Widths at 100% and the default font, as ColumnWidth takes them.
    private static readonly int[] DefaultColumnWidths = [300, 100, 185, 150, 185];
    // Created shows only when chosen, as in Windows Explorer.
    internal static readonly EntryColumn[] DefaultHiddenColumns = [EntryColumn.Created];
    // The menu lists the columns in Windows Explorer's order.
    private static readonly EntryColumn[] MenuColumns =
        [EntryColumn.Name, EntryColumn.Modified, EntryColumn.Type, EntryColumn.Size, EntryColumn.Created];

    private readonly HashSet<EntryColumn> hiddenColumns = [.. DefaultHiddenColumns];
    // The width each column had when it was hidden, to show it again as it was.
    private readonly Dictionary<EntryColumn, int> hiddenWidths = [];
    private readonly ContextMenuStrip columnMenu = new();
    private readonly ToolStripMenuItem fitColumn = new("Size Column to Fit");
    private readonly ToolStripMenuItem fitAllColumns = new("Size All Columns to Fit");
    private readonly Dictionary<EntryColumn, ToolStripMenuItem> columnItems = [];
    private HeaderMenuHook? headerHook;
    private bool settingColumnWidth;

    // The columns hidden after the user chose them in the header's menu.
    internal event Action<EntryColumn[]>? HiddenColumnsChanged;

    internal EntryColumn[] HiddenColumns => [.. hiddenColumns.Order()];

    private void InitializeColumns()
    {
        files.Columns.Add("이름");
        files.Columns.Add("크기", 100, HorizontalAlignment.Right);
        files.Columns.Add("수정한 날짜");
        files.Columns.Add("타입");
        files.Columns.Add("생성 날짜");

        files.ColumnWidthChanging += (_, e) =>
        {
            // Dragging the divider of a hidden column would show it; only the menu does.
            if (!settingColumnWidth && e.ColumnIndex <= (int)EntryColumn.Created && hiddenColumns.Contains((EntryColumn)e.ColumnIndex))
            {
                e.NewWidth = 0;
                e.Cancel = true;
            }
        };
        files.ColumnWidthChanged += (_, e) =>
        {
            // Ctrl+Plus sizes every column to fit, the hidden ones too.
            if (!settingColumnWidth && e.ColumnIndex <= (int)EntryColumn.Created &&
                hiddenColumns.Contains((EntryColumn)e.ColumnIndex) && files.Columns[e.ColumnIndex].Width != 0)
                SetColumnWidth(files.Columns[e.ColumnIndex], 0);
        };

        fitColumn.Click += (_, _) =>
        {
            if (fitColumn.Tag is ColumnHeader column)
                FitColumn(column);
        };
        fitAllColumns.Click += (_, _) =>
        {
            files.BeginUpdate();
            try
            {
                foreach (ColumnHeader column in files.Columns)
                {
                    if (!IsHidden(column))
                        FitColumn(column);
                }
            }
            finally
            {
                files.EndUpdate();
            }
        };
        columnMenu.Items.AddRange([fitColumn, fitAllColumns, new ToolStripSeparator()]);
        foreach (EntryColumn column in MenuColumns)
        {
            var item = new ToolStripMenuItem(files.Columns[(int)column].Text) { Tag = column };
            // The name is always shown, as in Windows Explorer.
            if (column == EntryColumn.Name)
                item.Enabled = false;
            else
                item.Click += (_, _) => ToggleColumn(column);
            columnItems[column] = item;
            columnMenu.Items.Add(item);
        }

        files.HandleCreated += (_, _) =>
        {
            headerHook?.ReleaseHandle();
            nint header = SendMessage(files.Handle, GetHeader, 0, 0);
            if (header == 0)
                return;
            headerHook ??= new HeaderMenuHook(ShowColumnMenu);
            headerHook.AssignHandle(header);
        };
    }

    private bool IsHidden(ColumnHeader column) =>
        column.Index <= (int)EntryColumn.Created && hiddenColumns.Contains((EntryColumn)column.Index);

    // Takes HiddenColumns from another tab or the saved session; the name column always shows.
    internal void ApplyHiddenColumns(EntryColumn[] hidden)
    {
        foreach (EntryColumn column in Enum.GetValues<EntryColumn>())
        {
            if (column != EntryColumn.Name)
                ShowColumn(column, !hidden.Contains(column));
        }
    }

    private void ToggleColumn(EntryColumn column)
    {
        ShowColumn(column, hiddenColumns.Contains(column));
        HiddenColumnsChanged?.Invoke(HiddenColumns);
    }

    private void ShowColumn(EntryColumn column, bool shown)
    {
        ColumnHeader header = files.Columns[(int)column];
        if (shown && hiddenColumns.Remove(column))
        {
            SetColumnWidth(header, hiddenWidths.Remove(column, out int width) && width > 0
                ? width : ColumnWidth(DefaultColumnWidths[(int)column]));
        }
        else if (!shown && hiddenColumns.Add(column))
        {
            hiddenWidths[column] = header.Width;
            SetColumnWidth(header, 0);
        }
    }

    // The widths for the DPI and font size: the defaults, and zero for a hidden column.
    private void ApplyColumnWidths()
    {
        hiddenWidths.Clear();
        foreach (EntryColumn column in Enum.GetValues<EntryColumn>())
        {
            SetColumnWidth(files.Columns[(int)column],
                hiddenColumns.Contains(column) ? 0 : ColumnWidth(DefaultColumnWidths[(int)column]));
        }
    }

    private void SetColumnWidth(ColumnHeader column, int width)
    {
        settingColumnWidth = true;
        try
        {
            column.Width = width;
        }
        finally
        {
            settingColumnWidth = false;
        }
    }

    // Wide enough for the column's longest cell, and never narrower than its header text and sort arrow.
    private void FitColumn(ColumnHeader column)
    {
        settingColumnWidth = true;
        try
        {
            column.AutoResize(ColumnHeaderAutoResizeStyle.ColumnContent);
            int header = TextRenderer.MeasureText(column.Text, files.Font).Width + Px(28);
            if (column.Width < header)
                column.Width = header;
        }
        finally
        {
            settingColumnWidth = false;
        }
    }

    // At a point on the screen over the header: "Size Column to Fit" takes the column under it.
    private void ShowColumnMenu(Point screen)
    {
        if (IsDisposed || files.View != View.Details || headerHook is not { Handle: not 0 } hook)
            return;

        var hit = new HeaderHitTest { Point = screen };
        ScreenToClient(hook.Handle, ref hit.Point);
        int index = (int)SendMessage(hook.Handle, HeaderHitTestMessage, 0, ref hit);
        ColumnHeader? column = index >= 0 && index < files.Columns.Count && !IsHidden(files.Columns[index])
            ? files.Columns[index] : null;
        fitColumn.Tag = column;
        fitColumn.Enabled = column is not null;
        foreach (var (entryColumn, item) in columnItems)
            item.Checked = !hiddenColumns.Contains(entryColumn);
        MenuLayout.ApplyDpi(columnMenu, files.Font, dpi);
        MenuLayout.ShowAt(columnMenu, screen, dpi);
    }

    // The header is the list's child window; its WM_CONTEXTMENU comes on a right click there.
    private sealed class HeaderMenuHook(Action<Point> show) : NativeWindow
    {
        private const int ContextMenuMessage = 0x007B; // WM_CONTEXTMENU

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ContextMenuMessage)
            {
                long position = m.LParam;
                int x = (short)(position & 0xFFFF), y = (short)((position >> 16) & 0xFFFF);
                show(x == -1 && y == -1 ? Cursor.Position : new Point(x, y));
                return;
            }
            base.WndProc(ref m);
        }
    }

    private const uint GetHeader = 0x101F; // LVM_GETHEADER
    private const uint HeaderHitTestMessage = 0x1206; // HDM_HITTEST

    [StructLayout(LayoutKind.Sequential)]
    private struct HeaderHitTest
    {
        internal Point Point;
        internal uint Flags;
        internal int Item;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, ref HeaderHitTest lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref Point point);
}
