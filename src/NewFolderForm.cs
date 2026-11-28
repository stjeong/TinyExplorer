namespace TinyExplorer;

internal sealed class NewFolderForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label nameLabel = new() { Text = "폴더 이름", AutoSize = true };
    private readonly TextBox name = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "폴더 이름" };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
    private readonly Button create = new() { Text = "만들기", AutoSize = true };
    private readonly Button cancel = new() { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly string parentPath;

    internal NewFolderForm(string parentPath, Font font)
    {
        this.parentPath = parentPath;
        Text = "새 폴더";
        Font = font;
        name.Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = create;
        CancelButton = cancel;
        create.Click += (_, _) => CreateFolder();
        buttons.Controls.AddRange([create, cancel]);
        layout.Controls.Add(nameLabel, 0, 0);
        layout.Controls.Add(name, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
        name.Focus();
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
        layout.Padding = new Padding(2 * gap);
        nameLabel.Margin = new Padding(0, 0, 0, gap);
        name.MinimumSize = new Size(ExplorerForm.ScalePixels(260, dpi), 0);
        name.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        create.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        layout.PerformLayout();
    }

    private void CreateFolder()
    {
        string folderName = name.Text.Trim();
        if (folderName.Length == 0 || folderName.EndsWith('.') ||
            folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowError("사용할 수 있는 폴더 이름을 입력하세요.");
            return;
        }

        try
        {
            string path = Path.Combine(parentPath, folderName);
            if (!Directory.Exists(parentPath))
                throw new DirectoryNotFoundException("현재 폴더를 찾을 수 없습니다.");
            if (Path.Exists(path))
                throw new IOException("같은 이름의 파일 또는 폴더가 이미 있습니다.");
            Directory.CreateDirectory(path);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        MessageBox.Show(this, message, "새 폴더", MessageBoxButtons.OK, MessageBoxIcon.Information);
        name.Focus();
        name.SelectAll();
    }
}
