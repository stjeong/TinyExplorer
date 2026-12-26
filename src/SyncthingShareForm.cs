namespace TinyExplorer;

// Asks for the name the folder gets in Syncthing and the devices to share it with.
internal sealed class SyncthingShareForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
    private readonly Label pathLabel = new() { AutoSize = true };
    private readonly Label labelCaption = new() { AutoSize = true, Text = "폴더 이름" };
    private readonly TextBox label = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "폴더 이름" };
    private readonly Label devicesCaption = new() { AutoSize = true, Text = "공유할 기기" };
    private readonly CheckedListBox devices = new()
    {
        CheckOnClick = true, IntegralHeight = false, AccessibleName = "공유할 기기", BorderStyle = BorderStyle.FixedSingle
    };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
    private readonly Button share = new() { Text = "공유", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    private readonly Button cancel = new()
    {
        Text = "취소", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, DialogResult = DialogResult.Cancel
    };
    private readonly IReadOnlyList<SyncthingShare.Device> deviceList;

    internal string FolderLabel => label.Text.Trim();
    internal IEnumerable<string> SelectedDevices => devices.CheckedIndices.Cast<int>().Select(i => deviceList[i].Id);

    internal SyncthingShareForm(string path, IReadOnlyList<SyncthingShare.Device> deviceList, Font font)
    {
        this.deviceList = deviceList;
        Text = "Syncthing 공유";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = share;
        CancelButton = cancel;
        pathLabel.Text = path;
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        label.Text = Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed.TrimEnd(':');
        // Every other device is offered checked: the folder is being shared, and one not wanted is unchecked.
        foreach (var device in deviceList)
            devices.Items.Add(device.Name, isChecked: true);
        if (deviceList.Count == 0)
            devicesCaption.Text = "공유할 기기 (Syncthing에 추가된 다른 기기가 없습니다)";
        share.Click += (_, _) =>
        {
            if (FolderLabel.Length == 0)
            {
                MessageBox.Show(this, "폴더 이름을 입력하세요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                label.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
        };
        buttons.Controls.AddRange([share, cancel]);
        layout.Controls.Add(pathLabel, 0, 0);
        layout.Controls.Add(labelCaption, 0, 1);
        layout.Controls.Add(label, 0, 2);
        layout.Controls.Add(devicesCaption, 0, 3);
        layout.Controls.Add(devices, 0, 4);
        layout.Controls.Add(buttons, 0, 5);
        Controls.Add(layout);
    }

    protected override void OnLoad(EventArgs e)
    {
        ApplyDpi(DeviceDpi);
        base.OnLoad(e);
        label.Focus();
        label.SelectAll();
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
        int width = ExplorerForm.ScalePixels(320, dpi);
        layout.Padding = new Padding(2 * gap);
        pathLabel.MaximumSize = new Size(width, 0);
        pathLabel.Margin = new Padding(0, 0, 0, 2 * gap);
        labelCaption.Margin = devicesCaption.Margin = new Padding(0, 0, 0, gap / 2);
        label.Width = width;
        label.Margin = new Padding(0, 0, 0, 2 * gap);
        devicesCaption.MaximumSize = new Size(width, 0);
        // Room for up to six devices before it scrolls, measured in the current font.
        int rows = Math.Clamp(deviceList.Count, 1, 6);
        devices.Size = new Size(width, rows * devices.ItemHeight + ExplorerForm.ScalePixels(4, dpi));
        devices.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 2 * gap, 0, 0);
        share.Margin = new Padding(0, 0, gap, 0);
        cancel.Margin = Padding.Empty;
        share.MinimumSize = cancel.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        layout.PerformLayout();
    }
}
