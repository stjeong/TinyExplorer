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
    private int dpi = 96;

    /// <summary>Raised with the drive's root path when one of its rows is double-clicked.</summary>
    internal event Action<string>? DriveActivated;

    internal DriveOverview()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        AccessibleName = "드라이브 사용량";
        Controls.Add(rows);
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
        var controls = new List<Control>();
        foreach (DriveUsage usage in usages)
        {
            int first = controls.Count;
            controls.Add(CreateLabel(usage.Path));
            if (usage.TotalBytes > 0)
            {
                double fraction = Math.Clamp((double)usage.UsedBytes / usage.TotalBytes, 0, 1);
                double relativeCapacity = (double)usage.TotalBytes / largestCapacity;
                bool lowSpace = usage.TotalBytes - usage.UsedBytes < usage.TotalBytes / 10m;
                var bar = new UsageBar(relativeCapacity, fraction, lowSpace)
                {
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    AccessibleRole = AccessibleRole.ProgressBar,
                    AccessibleName = $"{usage.Path} 전체 {FormatBytes(usage.TotalBytes)}, 사용량 {fraction:P0}"
                };
                controls.Add(bar);
                controls.Add(CreateLabel($"사용 {FormatBytes(usage.UsedBytes)} / 전체 {FormatBytes(usage.TotalBytes)} ({fraction:P0})"));
            }
            else
            {
                controls.Add(CreateLabel("용량 정보를 확인할 수 없습니다."));
            }

            string path = usage.Path;
            foreach (Control control in controls.Skip(first))
                control.DoubleClick += (_, _) => DriveActivated?.Invoke(path);
        }

        ReplaceRows(controls.Count > 0 ? controls : [CreateLabel("표시할 드라이브가 없습니다.")]);
    }

    internal void ApplyDpi(int newDpi)
    {
        dpi = newDpi;
        int gap = ExplorerForm.ScalePixels(6, dpi);
        rows.Padding = new Padding(3 * gap);
        int barHeight = ExplorerForm.ScalePixels(16, dpi);
        foreach (Control control in rows.Controls)
        {
            control.Margin = new Padding(0, 0, 0, control is UsageBar ? gap : 2 * gap);
            if (control is UsageBar)
                control.Height = barHeight;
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

    private static DriveUsage ReadUsage(string path)
    {
        try
        {
            var drive = new DriveInfo(path);
            if (drive.IsReady)
            {
                long total = drive.TotalSize;
                return new DriveUsage(path, total, Math.Clamp(total - drive.TotalFreeSpace, 0, total));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A drive can be removed or become unavailable while it is being read.
        }
        return new DriveUsage(path, 0, 0);
    }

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

    private readonly record struct DriveUsage(string Path, long TotalBytes, long UsedBytes);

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
            e.Graphics.FillRectangle(SystemBrushes.ControlLight, track);
            int usedWidth = (int)Math.Round(trackWidth * usedFraction);
            if (usedWidth > 0)
            {
                using var fill = new SolidBrush(lowSpace ? Red : Blue);
                e.Graphics.FillRectangle(fill, 0, 0, usedWidth, ClientSize.Height);
            }
            ControlPaint.DrawBorder(e.Graphics, track, SystemColors.ControlDark, ButtonBorderStyle.Solid);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }
    }
}
