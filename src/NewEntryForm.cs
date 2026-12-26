namespace TinyExplorer;

internal sealed class NewEntryForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label nameLabel = new() { AutoSize = true };
    private readonly TextBox name = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
    // GrowAndShrink, so the buttons can get smaller again when the DPI drops.
    private readonly Button create = new() { Text = "만들기", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    private readonly Button cancel = new()
    {
        Text = "취소", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, DialogResult = DialogResult.Cancel
    };
    private readonly string parentPath;
    private readonly bool textDocument;

    internal string? CreatedPath { get; private set; }

    internal NewEntryForm(string parentPath, Font font, bool textDocument)
    {
        this.parentPath = parentPath;
        this.textDocument = textDocument;
        Text = textDocument ? "새 텍스트 문서" : "새 폴더";
        nameLabel.Text = name.AccessibleName = textDocument ? "파일 이름" : "폴더 이름";
        // The name box inherits the font, so WinForms rescales it with the form's on a DPI change.
        Font = font;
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
        create.Click += (_, _) => CreateEntry();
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
        // Set the width each time: an anchored box keeps its stretched width, which would hold the form wide.
        name.Width = ExplorerForm.ScalePixels(260, dpi);
        name.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        create.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        create.MinimumSize = cancel.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }

    private void CreateEntry()
    {
        string entryName = name.Text.Trim();
        if (entryName.Length == 0 || entryName.EndsWith('.') ||
            entryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowError($"사용할 수 있는 {nameLabel.Text}을 입력하세요.");
            return;
        }

        try
        {
            if (textDocument && !HasExtension(entryName))
                entryName += ".txt";
            string path = Path.Combine(parentPath, entryName);
            if (!Directory.Exists(parentPath))
                throw new DirectoryNotFoundException("현재 폴더를 찾을 수 없습니다.");
            if (Path.Exists(path))
                throw new IOException("같은 이름의 파일 또는 폴더가 이미 있습니다.");
            if (textDocument)
            {
                using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            }
            else
            {
                Directory.CreateDirectory(path);
            }
            CreatedPath = path;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError(ex.Message);
        }
    }

    // A name given with its own extension (notes.md, .gitignore) is created as typed; others become .txt files.
    // What follows the last dot counts as an extension only without spaces, so "v1.2 notes" still gets .txt.
    internal static bool HasExtension(string name)
    {
        string extension = Path.GetExtension(name);
        return extension.Length > 1 && !extension.Any(char.IsWhiteSpace);
    }

    private void ShowError(string message)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        name.Focus();
        name.SelectAll();
    }
}
