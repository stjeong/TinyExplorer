namespace TinyExplorer;

internal sealed class DriveOverview : Panel
{
    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
    private readonly TableLayoutPanel rows = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 1
    };
    private int requestVersion;
    private string? selectedPath;
    private int dpi = 96;

    /// <summary>Raised with the drive's root path when one of its rows is double-clicked, or Enter is pressed on it.</summary>
    internal event Action<string>? DriveActivated;

    internal DriveOverview()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        // Focusable like a list, so the arrow keys move the selection between the drives and Enter opens one.
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        ApplyTheme();
        AccessibleName = "드라이브 사용량";
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(rows);
        // A click beside the rows clears the selection, as in a list.
        MouseDown += (_, _) => SelectRow(null);
        rows.MouseDown += (_, _) => SelectRow(null);
    }

    internal void ApplyTheme()
    {
        BackColor = ExplorerColors.Surface;
        ForeColor = ExplorerColors.Text;
        foreach (DriveRow row in rows.Controls.OfType<DriveRow>())
            row.UpdateColors();
        Invalidate(invalidateChildren: true);
    }

    internal async Task LoadDrivesAsync(string[] paths)
    {
        int version = ++requestVersion;
        ReplaceRows([CreateLabel("드라이브 용량을 확인하는 중…")]);
        CreateControl();
        DriveUsage[] usages = await Task.Run(() => paths.Select(ReadUsage).ToArray()).ConfigureAwait(false);
        if (!IsHandleCreated || IsDisposed || Disposing)
            return;

        try
        {
            await InvokeAsync(() =>
            {
                if (!IsDisposed && !Disposing && version == requestVersion)
                    ShowUsage(usages);
            }).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (!IsHandleCreated || IsDisposed || Disposing)
        {
            // The user closed this tab before the drives finished loading.
        }
    }

    private void ShowUsage(DriveUsage[] usages)
    {
        long largestCapacity = usages.Length == 0 ? 0 : usages.Max(usage => usage.TotalBytes);
        var driveRows = new List<Control>();
        foreach (DriveUsage usage in usages)
        {
            string name = usage.TotalBytes > 0
                ? $"{usage.Path} (여유: {FormatFreeSpace(usage.TotalBytes - usage.UsedBytes)})"
                : usage.Path;
            var parts = new List<Control>
            {
                // A drive mounted from a disk image says so, with the image's path when Windows names it.
                CreateLabel(usage.ImageFile switch
                {
                    null => name,
                    "" => $"{name}   ·   VHDX 드라이브",
                    var image => $"{name}   ·   VHDX 드라이브 ({image})"
                })
            };
            if (usage.TotalBytes > 0)
            {
                double fraction = Math.Clamp((double)usage.UsedBytes / usage.TotalBytes, 0, 1);
                double relativeCapacity = (double)usage.TotalBytes / largestCapacity;
                bool lowSpace = usage.TotalBytes - usage.UsedBytes < usage.TotalBytes / 10m;
                parts.Add(new UsageBar(relativeCapacity, fraction, lowSpace)
                {
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    AccessibleRole = AccessibleRole.ProgressBar,
                    AccessibleName = $"{usage.Path} 전체 {FormatBytes(usage.TotalBytes)}, 사용량 {fraction:P0}"
                });
                parts.Add(CreateLabel($"사용 {FormatBytes(usage.UsedBytes)} / 전체 {FormatBytes(usage.TotalBytes)} ({fraction:P0})"));
            }
            else
            {
                parts.Add(CreateLabel("용량 정보를 확인할 수 없습니다."));
            }

            var row = new DriveRow(usage.Path, parts);
            row.Selecting += clicked =>
            {
                SelectRow(clicked);
                Focus();
            };
            row.Activated += () => DriveActivated?.Invoke(row.DrivePath);
            row.Selected = string.Equals(row.DrivePath, selectedPath, StringComparison.OrdinalIgnoreCase);
            driveRows.Add(row);
        }

        ReplaceRows(driveRows.Count > 0 ? driveRows : [CreateLabel("표시할 드라이브가 없습니다.")]);
    }

    // One drive is selected at a time, like a list row; the selection outlives a reload of the drives.
    private void SelectRow(DriveRow? selected)
    {
        selectedPath = selected?.DrivePath;
        foreach (DriveRow row in rows.Controls.OfType<DriveRow>())
            row.Selected = row == selected;
        if (selected is not null)
            ScrollControlIntoView(selected);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Enter ||
        base.IsInputKey(keyData);

    // Up and Down move the selection, Home and End go to the first and last drive, and Enter opens the selected
    // one; with none selected, the first arrow press selects the first (Up: the last) drive.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        DriveRow[] driveRows = rows.Controls.OfType<DriveRow>().ToArray();
        if (driveRows.Length == 0 || e.Modifiers != Keys.None)
            return;

        int current = Array.FindIndex(driveRows, row => row.Selected);
        int? next = e.KeyCode switch
        {
            Keys.Down => current < 0 ? 0 : Math.Min(current + 1, driveRows.Length - 1),
            Keys.Up => current < 0 ? driveRows.Length - 1 : Math.Max(current - 1, 0),
            Keys.Home or Keys.PageUp => 0,
            Keys.End or Keys.PageDown => driveRows.Length - 1,
            _ => null
        };
        if (next is { } index)
        {
            SelectRow(driveRows[index]);
            e.Handled = e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Enter && current >= 0)
        {
            e.Handled = e.SuppressKeyPress = true;
            DriveActivated?.Invoke(driveRows[current].DrivePath);
        }
    }

    // Gives the keyboard to the drives, selecting the first when none is.
    internal void FocusDrives()
    {
        if (!Focus())
            return;
        if (!rows.Controls.OfType<DriveRow>().Any(row => row.Selected) &&
            rows.Controls.OfType<DriveRow>().FirstOrDefault() is { } first)
            SelectRow(first);
    }

    internal void ApplyDpi(int newDpi)
    {
        dpi = newDpi;
        int gap = ExplorerForm.ScalePixels(6, dpi);
        rows.Padding = new Padding(2 * gap);
        DriveRow? last = rows.Controls.OfType<DriveRow>().LastOrDefault();
        foreach (Control control in rows.Controls)
        {
            // Rows touch; the divider at each row's bottom separates them.
            control.Margin = Padding.Empty;
            if (control is DriveRow row)
            {
                row.ShowDivider = row != last;
                row.ApplyDpi(dpi);
            }
        }
        rows.PerformLayout();
    }

    private void ReplaceRows(IEnumerable<Control> controls)
    {
        rows.SuspendLayout();
        try
        {
            foreach (Control control in rows.Controls.Cast<Control>().ToArray())
                control.Dispose();
            foreach (Control control in controls)
                rows.Controls.Add(control, 0, rows.Controls.Count);
            ApplyDpi(dpi);
        }
        finally
        {
            rows.ResumeLayout();
        }
    }

    private static Label CreateLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left
    };

    // A drive's name, usage bar and size line, acting together as one list row: grey while the mouse is over
    // it, a darker grey while selected, and a double-click opens the drive.
    private sealed class DriveRow : TableLayoutPanel
    {
        private readonly List<Control> parts;
        private bool hovered;
        private bool selected;

        internal DriveRow(string drivePath, List<Control> parts)
        {
            DrivePath = drivePath;
            this.parts = parts;
            ColumnCount = 1;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            AccessibleRole = AccessibleRole.ListItem;
            AccessibleName = drivePath;
            foreach (Control part in parts)
                Controls.Add(part, 0, Controls.Count);
            foreach (Control control in parts.Append(this))
            {
                control.MouseEnter += (_, _) => SetHovered(true);
                control.MouseLeave += (_, _) => SetHovered(ClientRectangle.Contains(PointToClient(Cursor.Position)));
                control.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                        Selecting?.Invoke(this);
                };
                control.DoubleClick += (_, _) => Activated?.Invoke();
            }
            UpdateColors();
        }

        internal string DrivePath { get; }

        // A grey line along the bottom, between this drive and the next.
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool ShowDivider { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!ShowDivider || ClientSize.Width == 0)
                return;
            using var divider = new Pen(ExplorerColors.Divider);
            e.Graphics.DrawLine(divider, 0, ClientSize.Height - 1, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        internal event Action<DriveRow>? Selecting;

        internal event Action? Activated;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Selected
        {
            get => selected;
            set
            {
                if (selected == value)
                    return;
                selected = value;
                UpdateColors();
            }
        }

        internal void ApplyDpi(int dpi)
        {
            int gap = ExplorerForm.ScalePixels(6, dpi);
            Padding = new Padding(2 * gap, gap, 2 * gap, gap);
            foreach (Control part in parts)
            {
                part.Margin = new Padding(0, 0, 0, part is UsageBar ? gap : part == parts[^1] ? 0 : gap / 2);
                if (part is UsageBar)
                    part.Height = ExplorerForm.ScalePixels(16, dpi);
            }
        }

        private void SetHovered(bool value)
        {
            if (hovered == value)
                return;
            hovered = value;
            UpdateColors();
        }

        internal void UpdateColors()
        {
            Color background = selected ? ExplorerColors.Pressed : hovered ? ExplorerColors.Hover : ExplorerColors.Surface;
            BackColor = background;
            foreach (Control part in parts)
                part.BackColor = background;
        }
    }

    private static DriveUsage ReadUsage(string path)
    {
        string? imageFile = VirtualDisk.FindImageFile(path);
        try
        {
            var drive = new DriveInfo(path);
            if (drive.IsReady)
            {
                long total = drive.TotalSize;
                return new DriveUsage(path, total, Math.Clamp(total - drive.TotalFreeSpace, 0, total), imageFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A drive can be removed or become unavailable while it is being read.
        }
        return new DriveUsage(path, 0, 0, imageFile);
    }

    // Whole GiB, so the drives compare at a glance; less than one GiB in the smaller unit that fits.
    private static string FormatFreeSpace(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N0} GiB" : FormatBytes(bytes);

    private static string FormatBytes(long bytes)
    {
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes:N0} {Units[unit]}" : $"{value:N1} {Units[unit]}";
    }

    private readonly record struct DriveUsage(string Path, long TotalBytes, long UsedBytes, string? ImageFile = null);

    private sealed class UsageBar(double relativeCapacity, double usedFraction, bool lowSpace) : Control
    {
        private static readonly Color Blue = Color.FromArgb(0, 120, 212);
        private static readonly Color Red = Color.FromArgb(196, 43, 28);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ClientSize.Width == 0 || ClientSize.Height == 0)
                return;

            int trackWidth = Math.Clamp((int)Math.Round(ClientSize.Width * relativeCapacity), 1, ClientSize.Width);
            var track = new Rectangle(0, 0, trackWidth, ClientSize.Height);
            using (var empty = new SolidBrush(ExplorerColors.Pick(SystemColors.ControlLight, SystemColors.ControlLight, 0x3A3A3A)))
                e.Graphics.FillRectangle(empty, track);
            int usedWidth = (int)Math.Round(trackWidth * usedFraction);
            if (usedWidth > 0)
            {
                using var fill = new SolidBrush(lowSpace ? Red : Blue);
                e.Graphics.FillRectangle(fill, 0, 0, usedWidth, ClientSize.Height);
            }
            ControlPaint.DrawBorder(e.Graphics, track,
                ExplorerColors.Pick(SystemColors.ControlDark, SystemColors.ControlDark, 0x5A5A5A), ButtonBorderStyle.Solid);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }
    }
}
