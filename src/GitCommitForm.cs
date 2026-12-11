namespace TinyExplorer;

// Asks for a commit message, listing the changes the commit takes (git status --porcelain lines).
internal sealed class GitCommitForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label changesLabel = new() { AutoSize = true };
    private readonly ListBox changes = new() { IntegralHeight = false, HorizontalScrollbar = true, SelectionMode = SelectionMode.None };
    private readonly Label messageLabel = new() { AutoSize = true, Text = "커밋 메시지 (Ctrl+Enter: 커밋)" };
    private readonly TextBox message = new()
    {
        Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "커밋 메시지"
    };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
    // GrowAndShrink, so the buttons can get smaller again when the DPI drops.
    private readonly Button commit = new()
    {
        Text = "커밋", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = false
    };
    private readonly Button cancel = new()
    {
        Text = "취소", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, DialogResult = DialogResult.Cancel
    };

    internal string CommitMessage => message.Text.Trim();

    internal GitCommitForm(string repositoryName, IReadOnlyList<string> changedFiles, Font font)
    {
        Text = $"git commit — {repositoryName}";
        changesLabel.Text = $"커밋할 변경 사항 ({changedFiles.Count:N0}개)";
        changes.AccessibleName = changesLabel.Text;
        changes.Items.AddRange([.. changedFiles]);
        // The boxes inherit the font, so WinForms rescales them with the form's on a DPI change.
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        CancelButton = cancel;
        commit.Click += (_, _) =>
        {
            if (CommitMessage.Length > 0)
                DialogResult = DialogResult.OK;
        };
        message.TextChanged += (_, _) => commit.Enabled = CommitMessage.Length > 0;
        message.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && e.Control)
            {
                e.SuppressKeyPress = true;
                commit.PerformClick();
            }
        };
        buttons.Controls.AddRange([commit, cancel]);
        layout.Controls.Add(changesLabel, 0, 0);
        layout.Controls.Add(changes, 0, 1);
        layout.Controls.Add(messageLabel, 0, 2);
        layout.Controls.Add(message, 0, 3);
        layout.Controls.Add(buttons, 0, 4);
        Controls.Add(layout);
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
        message.Focus();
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
        int width = ExplorerForm.ScalePixels(480, dpi);
        layout.Padding = new Padding(2 * gap);
        changesLabel.Margin = messageLabel.Margin = new Padding(0, 0, 0, gap);
        changes.Size = new Size(width, ExplorerForm.ScalePixels(140, dpi));
        changes.Margin = new Padding(0, 0, 0, 2 * gap);
        message.Size = new Size(width, ExplorerForm.ScalePixels(100, dpi));
        message.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        commit.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        commit.MinimumSize = cancel.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }
}
