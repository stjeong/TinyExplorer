namespace TinyExplorer;

internal sealed class SettingsForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Label fontLabel = new() { Text = "글꼴 크기(pt)", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly NumericUpDown fontSize = new()
    {
        Minimum = ExplorerForm.MinimumFontSize,
        Maximum = ExplorerForm.MaximumFontSize,
        Anchor = AnchorStyles.Left,
        AccessibleName = "글꼴 크기(pt)"
    };
    private readonly CheckBox showHiddenItems = new()
    {
        Text = "Show hidden files, folders, and drives",
        AutoSize = true,
        Anchor = AnchorStyles.Left
    };
    private readonly CheckBox runAtStartup = new() { Text = "Run at startup", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox openFolders = new()
    {
        Text = "폴더를 더블클릭하면 TinyExplorer로 열기",
        AutoSize = true,
        Anchor = AnchorStyles.Left
    };
    private readonly ToolTip toolTip = new();
    private readonly Button apply = new() { Text = "확인", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly Button cancel = new() { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };

    internal int FontSize => (int)fontSize.Value;
    internal bool HideHiddenItems => !showHiddenItems.Checked;
    internal bool RunAtStartup => runAtStartup.Checked;
    internal bool OpenFolders => openFolders.Checked;

    // startWithWindows and openFoldersHere are null when the setting could not be read.
    internal SettingsForm(Font font, int points, bool hideHiddenItems, bool? startWithWindows, bool? openFoldersHere)
    {
        Text = "설정";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = apply;
        CancelButton = cancel;

        fontSize.Value = points;
        showHiddenItems.Checked = !hideHiddenItems;
        runAtStartup.Checked = startWithWindows == true;
        runAtStartup.Enabled = startWithWindows.HasValue;
        openFolders.Checked = openFoldersHere == true;
        openFolders.Enabled = openFoldersHere.HasValue;
        toolTip.SetToolTip(openFolders, "바탕 화면의 폴더 바로 가기, 드라이브, 윈도우 탐색기 안의 폴더를 열 때 TinyExplorer를 씁니다.\n" +
            "Win+E와 제어판 같은 특수 폴더는 계속 윈도우 탐색기로 열립니다.\n" +
            "TinyExplorer를 지우기 전에 끄세요. 켜 둔 채 지우면 폴더가 열리지 않습니다.");
        layout.Controls.Add(fontLabel, 0, 0);
        layout.Controls.Add(fontSize, 1, 0);
        layout.Controls.Add(showHiddenItems, 0, 1);
        layout.SetColumnSpan(showHiddenItems, 2);
        layout.Controls.Add(runAtStartup, 0, 2);
        layout.SetColumnSpan(runAtStartup, 2);
        buttons.Controls.AddRange([apply, cancel]);
        layout.Controls.Add(openFolders, 0, 3);
        layout.SetColumnSpan(openFolders, 2);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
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
        layout.Padding = new Padding(2 * gap);
        fontLabel.Margin = new Padding(0, 0, gap, 0);
        fontSize.Margin = Padding.Empty;
        fontSize.Width = Math.Max(ExplorerForm.ScalePixels(76, dpi), fontSize.PreferredHeight * 2);
        showHiddenItems.Margin = new Padding(0, 2 * gap, 0, 0);
        runAtStartup.Margin = new Padding(0, gap, 0, 0);
        openFolders.Margin = new Padding(0, gap, 0, 0);
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        apply.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        layout.PerformLayout();
    }
}
