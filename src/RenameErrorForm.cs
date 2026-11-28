namespace TinyExplorer;

internal sealed class RenameErrorForm : Form
{
    private const string Checking = "⌛ 확인 중";
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label message = new() { AutoSize = true };
    private readonly Label processesLabel = new() { Text = "파일을 사용 중인 프로세스", AutoSize = true };
    private readonly TextBox processes = new()
    {
        Text = Checking,
        AccessibleName = "파일을 사용 중인 프로세스",
        ReadOnly = true,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        TabStop = false
    };
    private readonly Button close = new()
    {
        Text = "취소", Anchor = AnchorStyles.Right, AutoSize = true, DialogResult = DialogResult.Cancel
    };
    private readonly Func<CancellationToken, string[]> findProcesses;
    private readonly CancellationTokenSource lookupCancellation = new();
    private readonly System.Windows.Forms.Timer checkingTimer = new() { Interval = 300 };
    private int dotCount;
    private bool lookupPending = true;

    internal RenameErrorForm(string error, Font font, Func<CancellationToken, string[]> findProcesses)
    {
        this.findProcesses = findProcesses;
        Text = "이름 바꾸기";
        Font = font;
        message.Text = error;
        checkingTimer.Tick += (_, _) =>
        {
            dotCount = (dotCount + 1) % 4;
            processes.Text = Checking + new string('.', dotCount);
        };
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = CancelButton = close;
        layout.Controls.Add(message, 0, 0);
        layout.Controls.Add(processesLabel, 0, 1);
        layout.Controls.Add(processes, 0, 2);
        layout.Controls.Add(close, 0, 3);
        Controls.Add(layout);
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        checkingTimer.Start();
        CancellationToken token = lookupCancellation.Token;
        string[] result;
        try
        {
            result = await Task.Run(() => findProcesses(token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        if (token.IsCancellationRequested || IsDisposed || Disposing)
            return;

        lookupPending = false;
        checkingTimer.Stop();
        close.Text = "확인";
        close.DialogResult = DialogResult.OK;
        processes.Text = result.Length > 0
            ? string.Join(Environment.NewLine, result)
            : "파일을 사용 중인 프로세스를 확인할 수 없습니다.";
        processes.SelectionStart = processes.SelectionLength = 0;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
            CancelLookup();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelLookup();
            checkingTimer.Dispose();
            lookupCancellation.Dispose();
        }
        base.Dispose(disposing);
    }

    private void CancelLookup()
    {
        if (!lookupPending)
            return;

        lookupPending = false;
        checkingTimer.Stop();
        lookupCancellation.Cancel();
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
        int width = ExplorerForm.ScalePixels(440, dpi);
        layout.Padding = new Padding(2 * gap);
        message.MaximumSize = new Size(width, 0);
        message.Margin = new Padding(0, 0, 0, 2 * gap);
        processesLabel.Margin = new Padding(0, 0, 0, gap);
        processes.Margin = Padding.Empty;
        processes.MinimumSize = new Size(width, 0);
        processes.Height = Math.Max(ExplorerForm.ScalePixels(92, dpi), processes.Font.Height * 4 + gap);
        close.Margin = new Padding(0, 2 * gap, 0, 0);
        layout.PerformLayout();
    }
}
