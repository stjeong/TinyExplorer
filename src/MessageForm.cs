using System.Runtime.InteropServices;

namespace TinyExplorer;

// A message box that follows the dark theme, which the Windows one does not. Takes MessageBox.Show's arguments
// for the OK and Yes/No button sets.
internal sealed class MessageForm : Form
{
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
    private readonly PictureBox icon = new() { SizeMode = PictureBoxSizeMode.StretchImage, Anchor = AnchorStyles.Top | AnchorStyles.Left };
    private readonly Label message = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly FlowLayoutPanel buttons = new() { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
    private readonly StockIconId iconId;

    internal static DialogResult Show(Form owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        using var form = new MessageForm(text, caption, buttons, icon, defaultButton, owner.Font);
        return form.ShowDialog(owner);
    }

    // Buttons of its own: each label with the result it gives. The first is the default; Escape gives the first too.
    internal static DialogResult Show(Form owner, string text, string caption, MessageBoxIcon icon,
        params (string Label, DialogResult Result)[] choices)
    {
        using var form = new MessageForm(text, caption, MessageBoxButtons.OK, icon, MessageBoxDefaultButton.Button1, owner.Font,
            [.. choices.Select(choice => CreateButton(choice.Label, choice.Result))]);
        return form.ShowDialog(owner);
    }

    internal MessageForm(string text, string caption, MessageBoxButtons buttonSet, MessageBoxIcon kind,
        MessageBoxDefaultButton defaultButton, Font font, Button[]? customChoices = null)
    {
        Text = caption;
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;

        iconId = kind switch
        {
            MessageBoxIcon.Error => StockIconId.Error,
            MessageBoxIcon.Warning => StockIconId.Warning,
            MessageBoxIcon.Question => StockIconId.Help,
            _ => StockIconId.Info
        };
        message.Text = text;
        Button[] choices = customChoices ?? buttonSet switch
        {
            MessageBoxButtons.OK => [CreateButton("확인", DialogResult.OK)],
            MessageBoxButtons.YesNo => [CreateButton("예(&Y)", DialogResult.Yes), CreateButton("아니요(&N)", DialogResult.No)],
            _ => throw new ArgumentOutOfRangeException(nameof(buttonSet))
        };
        buttons.Controls.AddRange(choices);
        Button initial = defaultButton == MessageBoxDefaultButton.Button2 ? choices[^1] : choices[0];
        AcceptButton = initial;
        // Escape and the close button take the last, harmless choice; with buttons of its own, the first.
        CancelButton = customChoices is null ? choices[^1] : choices[0];

        layout.Controls.Add(icon, 0, 0);
        layout.Controls.Add(message, 1, 0);
        layout.Controls.Add(buttons, 0, 1);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        ActiveControl = initial;
    }

    private static Button CreateButton(string text, DialogResult result) => new()
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, DialogResult = result
    };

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

    // Ctrl+C copies the message, as in a Windows message box.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.C))
            return base.ProcessCmdKey(ref msg, keyData);
        try
        {
            Clipboard.SetText(message.Text);
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open.
        }
        return true;
    }

    private void ApplyDpi(int dpi)
    {
        int gap = ExplorerForm.ScalePixels(8, dpi);
        int iconSize = ExplorerForm.ScalePixels(32, dpi);
        layout.Padding = new Padding(2 * gap);
        icon.Size = new Size(iconSize, iconSize);
        icon.Margin = new Padding(0, 0, 2 * gap, 0);
        Image? previous = icon.Image;
        using (Icon stock = SystemIcons.GetStockIcon(iconId, iconSize))
            icon.Image = stock.ToBitmap();
        previous?.Dispose();
        // Longer lines wrap.
        message.MaximumSize = new Size(ExplorerForm.ScalePixels(560, dpi), 0);
        message.Margin = Padding.Empty;
        buttons.Margin = new Padding(0, 3 * gap, 0, 0);
        foreach (Button button in buttons.Controls)
        {
            button.Margin = new Padding(gap, 0, 0, 0);
            button.MinimumSize = new Size(ExplorerForm.ScalePixels(75, dpi), 0);
        }
        layout.PerformLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            icon.Image?.Dispose();
        base.Dispose(disposing);
    }
}
