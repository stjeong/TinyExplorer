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
    private readonly Button apply = new() { Text = "확인", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly Button cancel = new() { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };

    internal int FontSize => (int)fontSize.Value;
    internal bool HideHiddenItems => !showHiddenItems.Checked;
    internal bool RunAtStartup => runAtStartup.Checked;

    internal SettingsForm(Font font, int points, bool hideHiddenItems, bool? startWithWindows)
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
        layout.Controls.Add(fontLabel, 0, 0);
        layout.Controls.Add(fontSize, 1, 0);
        layout.Controls.Add(showHiddenItems, 0, 1);
        layout.SetColumnSpan(showHiddenItems, 2);
        layout.Controls.Add(runAtStartup, 0, 2);
        layout.SetColumnSpan(runAtStartup, 2);
        buttons.Controls.AddRange([apply, cancel]);
        layout.Controls.Add(buttons, 0, 3);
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
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        apply.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        layout.PerformLayout();
    }
}
