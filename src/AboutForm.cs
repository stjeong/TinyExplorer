namespace TinyExplorer;

internal sealed class AboutForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly PictureBox icon = new() { SizeMode = PictureBoxSizeMode.StretchImage, Anchor = AnchorStyles.Left };
    private readonly Label description = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    // A link in a text box as wide as the description: a longer path scrolls inside it instead of widening the
    // window, and can be selected and copied.
    private readonly TextBox programPath = new()
    {
        ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Cursor = Cursors.Hand,
        AccessibleName = "실행 파일 경로", AccessibleRole = AccessibleRole.Link
    };
    private readonly ToolTip toolTip = new();
    private Font? linkFont;
    private readonly Button close = new()
    {
        Text = "확인", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right,
        DialogResult = DialogResult.OK
    };

    // The program path's link was clicked, which also closes the window.
    internal bool OpenFolderRequested { get; private set; }

    internal AboutForm(string version, string program, Font font)
    {
        Text = "TinyExplorer 정보";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = close;
        CancelButton = close;

        description.Text = $"TinyExplorer v{version}\n\nWindows용 탭 기반 파일 탐색기입니다.\n" +
            "여러 폴더를 탭으로 열고, 즐겨 찾기를 등록하거나 파일 이름을 검색할 수 있습니다.\n" +
            "현재 폴더의 변경 사항은 목록에 자동으로 반영됩니다.";
        programPath.Text = program;
        programPath.BackColor = ExplorerColors.Surface;
        programPath.ForeColor = ExplorerColors.Accent;
        toolTip.SetToolTip(programPath, program);
        // Dragging over the path selects text; only a plain click follows the link.
        programPath.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && programPath.SelectionLength == 0 &&
                programPath.ClientRectangle.Contains(e.Location))
                OpenFolder();
        };
        // Enter would otherwise press the OK button.
        programPath.PreviewKeyDown += (_, e) => e.IsInputKey |= e.KeyCode == Keys.Enter;
        programPath.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            OpenFolder();
        };
        layout.Controls.Add(icon, 0, 0);
        layout.Controls.Add(description, 0, 1);
        layout.Controls.Add(programPath, 0, 2);
        layout.Controls.Add(close, 0, 3);
        Controls.Add(layout);
        ActiveControl = close;
    }

    private void OpenFolder()
    {
        OpenFolderRequested = true;
        Close();
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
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
        int iconSize = ExplorerForm.ScalePixels(32, dpi);
        layout.Padding = new Padding(2 * gap);
        icon.Size = new Size(iconSize, iconSize);
        icon.Margin = new Padding(0, 0, 0, gap);
        Image? previous = icon.Image;
        using (var source = new Icon(typeof(ExplorerForm), "Assets.TinyExplorer.ico"))
        using (var sized = new Icon(source, iconSize, iconSize))
            icon.Image = sized.ToBitmap();
        previous?.Dispose();
        description.Margin = Padding.Empty;
        Font? previousFont = linkFont;
        programPath.Font = linkFont = new Font(Font, FontStyle.Underline);
        previousFont?.Dispose();
        // Set the width each time: an anchored box keeps its stretched width, which would hold the form wide.
        programPath.Width = ExplorerForm.ScalePixels(260, dpi);
        programPath.Margin = new Padding(0, 2 * gap, 0, 0);
        close.Margin = new Padding(0, 2 * gap, 0, 0);
        close.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            icon.Image?.Dispose();
            toolTip.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            linkFont?.Dispose();
    }
}
