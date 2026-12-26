namespace TinyExplorer;

// The progress of a copy or move TinyExplorer does itself (see LinkTransfer), with a button to stop it.
internal sealed class LinkTransferForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label status = new() { AutoSize = true, AutoEllipsis = false };
    private readonly Label current = new() { AutoSize = false, AutoEllipsis = true };
    private readonly ProgressBar bar = new() { Minimum = 0, Maximum = 1000 };
    private readonly Button stop = new() { Text = "취소", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right };
    private readonly LinkTransfer.Scan scan;

    internal LinkTransferForm(string verb, LinkTransfer.Scan scan, CancellationTokenSource cancel, Font font)
    {
        this.scan = scan;
        Text = $"{verb} 중";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;
        stop.Click += (_, _) =>
        {
            cancel.Cancel();
            stop.Enabled = false;
            status.Text = "취소하는 중… (지금 복사 중인 파일까지 정리합니다)";
        };
        layout.Controls.Add(status, 0, 0);
        layout.Controls.Add(current, 0, 1);
        layout.Controls.Add(bar, 0, 2);
        layout.Controls.Add(stop, 0, 3);
        Controls.Add(layout);
        ShowProgress(new LinkTransfer.Progress(0, 0, ""));
    }

    internal void ShowProgress(LinkTransfer.Progress progress)
    {
        if (IsDisposed || !stop.Enabled)
            return;
        status.Text = $"{progress.Files:N0} / {scan.Files:N0}개 파일 · {FormatSize(progress.Bytes)} / {FormatSize(scan.Bytes)}";
        current.Text = progress.Current;
        bar.Value = scan.Bytes > 0 ? (int)Math.Clamp(progress.Bytes * 1000 / scan.Bytes, 0, 1000)
            : scan.Files > 0 ? (int)Math.Clamp(progress.Files * 1000 / scan.Files, 0, 1000) : 0;
    }

    private static string FormatSize(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):N1} MB" : $"{bytes / 1024.0:N0} KB";

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
        if (Owner is { } owner)
            Location = new Point(owner.Left + (owner.Width - Width) / 2, owner.Top + (owner.Height - Height) / 2);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!e.Cancel)
        {
            ApplyDpi(e.DeviceDpiNew);
            Location = e.SuggestedRectangle.Location;
        }
    }

    private void ApplyDpi(int dpi)
    {
        int gap = ExplorerForm.ScalePixels(8, dpi);
        int width = ExplorerForm.ScalePixels(420, dpi);
        layout.Padding = new Padding(2 * gap);
        status.Margin = new Padding(0, 0, 0, gap);
        status.MaximumSize = new Size(width, 0);
        current.Size = new Size(width, TextRenderer.MeasureText("가", Font).Height);
        current.Margin = new Padding(0, 0, 0, gap);
        bar.Size = new Size(width, ExplorerForm.ScalePixels(18, dpi));
        bar.Margin = Padding.Empty;
        stop.Margin = new Padding(0, 2 * gap, 0, 0);
        stop.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }
}
