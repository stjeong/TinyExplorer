namespace TinyExplorer;

// Asks for a commit message and which of the working tree's changes to commit; diff shows a file's change.
internal sealed class GitCommitForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label changesLabel = new() { AutoSize = true };
    private readonly ListView changes = new()
    {
        View = View.Details,
        CheckBoxes = true,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable
    };
    private readonly ColumnHeader statusColumn = new() { Text = "상태" };
    private readonly ColumnHeader pathColumn = new() { Text = "파일" };
    private readonly FlowLayoutPanel listButtons = new() { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left };
    private readonly Button diff = new() { Text = "diff", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = false };
    private readonly Button checkAll = new() { Text = "모두 선택", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    private readonly Button checkNone = new() { Text = "모두 해제", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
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
    private readonly string repository;
    private readonly string repositoryName;
    private bool showingDiff;

    internal string CommitMessage => message.Text.Trim();

    internal GitChange[] SelectedChanges => CheckedChanges.ToArray();

    private IEnumerable<GitChange> CheckedChanges => changes.CheckedItems.Cast<ListViewItem>().Select(item => (GitChange)item.Tag!);

    internal GitCommitForm(string repository, string repositoryName, IReadOnlyList<GitChange> changedFiles, Font font)
    {
        this.repository = repository;
        this.repositoryName = repositoryName;
        Text = $"git commit — {repositoryName}";
        changes.AccessibleName = "커밋할 변경 사항";
        changes.Columns.AddRange([statusColumn, pathColumn]);
        foreach (GitChange change in changedFiles)
            changes.Items.Add(new ListViewItem([change.Description, change.DisplayPath]) { Tag = change, Checked = true });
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
            if (CanCommit)
                DialogResult = DialogResult.OK;
        };
        message.TextChanged += (_, _) => UpdateButtons();
        changes.ItemChecked += (_, _) => UpdateButtons();
        changes.SelectedIndexChanged += (_, _) => UpdateButtons();
        changes.ItemActivate += (_, _) => _ = ShowDiffAsync();
        diff.Click += (_, _) => _ = ShowDiffAsync();
        checkAll.Click += (_, _) => SetAllChecked(true);
        checkNone.Click += (_, _) => SetAllChecked(false);
        message.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && e.Control)
            {
                e.SuppressKeyPress = true;
                commit.PerformClick();
            }
        };

        listButtons.Controls.AddRange([diff, checkAll, checkNone]);
        buttons.Controls.AddRange([commit, cancel]);
        layout.Controls.Add(changesLabel, 0, 0);
        layout.Controls.Add(changes, 0, 1);
        layout.Controls.Add(listButtons, 0, 2);
        layout.Controls.Add(messageLabel, 0, 3);
        layout.Controls.Add(message, 0, 4);
        layout.Controls.Add(buttons, 0, 5);
        Controls.Add(layout);
        if (changes.Items.Count > 0)
            changes.Items[0].Selected = changes.Items[0].Focused = true;
        UpdateButtons();
    }

    private bool CanCommit => CommitMessage.Length > 0 && changes.CheckedItems.Count > 0;

    private void UpdateButtons()
    {
        commit.Enabled = CanCommit;
        diff.Enabled = !showingDiff && changes.SelectedItems.Count > 0;
        changesLabel.Text = $"커밋할 변경 사항 ({changes.CheckedItems.Count:N0} / {changes.Items.Count:N0}개 선택)";
    }

    private void SetAllChecked(bool check)
    {
        changes.BeginUpdate();
        try
        {
            foreach (ListViewItem item in changes.Items)
                item.Checked = check;
        }
        finally
        {
            changes.EndUpdate();
        }
    }

    private async Task ShowDiffAsync()
    {
        if (showingDiff || changes.SelectedItems.Count == 0 || changes.SelectedItems[0].Tag is not GitChange change)
            return;

        showingDiff = true;
        UpdateButtons();
        try
        {
            var (text, error) = await GitSync.DiffAsync(repository, change);
            if (IsDisposed)
                return;
            if (text is null)
            {
                MessageBox.Show(this, error, "diff", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var view = new GitDiffForm($"{change.DisplayPath} — {repositoryName}", text, Font);
            view.ShowDialog(this);
        }
        finally
        {
            showingDiff = false;
            if (!IsDisposed)
                UpdateButtons();
        }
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
        int width = ExplorerForm.ScalePixels(560, dpi);
        layout.Padding = new Padding(2 * gap);
        changesLabel.Margin = messageLabel.Margin = new Padding(0, 0, 0, gap);
        changes.Size = new Size(width, ExplorerForm.ScalePixels(220, dpi));
        changes.Margin = Padding.Empty;
        statusColumn.Width = ExplorerForm.ScalePixels(80, dpi);
        // The rest of the list, less the vertical scroll bar.
        pathColumn.Width = width - statusColumn.Width - SystemInformation.GetVerticalScrollBarWidthForDpi(dpi) -
            ExplorerForm.ScalePixels(6, dpi);
        listButtons.Margin = new Padding(0, gap, 0, 2 * gap);
        diff.Margin = checkAll.Margin = new Padding(0, 0, gap, 0);
        checkNone.Margin = Padding.Empty;
        diff.MinimumSize = checkAll.MinimumSize = checkNone.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        message.Size = new Size(width, ExplorerForm.ScalePixels(100, dpi));
        message.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        commit.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        commit.MinimumSize = cancel.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }
}
