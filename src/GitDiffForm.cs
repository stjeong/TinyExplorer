using System.Text;

namespace TinyExplorer;

// Shows a unified diff: added lines green, removed lines red, hunk headers blue.
internal sealed class GitDiffForm : Form
{
    private const float CodePoints = 10f;
    private const int MaxLines = 20000;
    private readonly RichTextBox text = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        WordWrap = false,
        BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.ForcedBoth,
        DetectUrls = false,
        BackColor = ExplorerColors.Surface
    };
    private readonly Button close = new() { DialogResult = DialogResult.Cancel, Size = Size.Empty, TabStop = false };
    private readonly string diff;
    private Font? codeFont;

    internal GitDiffForm(string title, string diff, Font font)
    {
        this.diff = diff;
        Text = $"diff — {title}";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;
        // Escape closes: a cancel button the size of nothing.
        CancelButton = close;
        Controls.Add(text);
        Controls.Add(close);
    }

    protected override void OnLoad(EventArgs e)
    {
        Size = new Size(ExplorerForm.ScalePixels(900, DeviceDpi), ExplorerForm.ScalePixels(640, DeviceDpi));
        ApplyFont(DeviceDpi);
        base.OnLoad(e);
        text.Select(0, 0);
        text.Focus();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!e.Cancel)
        {
            ApplyFont(e.DeviceDpiNew);
        }
    }

    // In pixels for the DPI, since an explicit font is not rescaled with the form.
    private void ApplyFont(int dpi)
    {
        Font? previous = codeFont;
        codeFont = new Font("Consolas", CodePoints * dpi / 72f, GraphicsUnit.Pixel);
        text.Font = codeFont;
        // The RTF's runs carry their own font: put the new one on every run, keeping the colours.
        text.Rtf = BuildRtf(diff);
        text.SelectAll();
        text.SelectionFont = codeFont;
        text.Select(0, 0);
        previous?.Dispose();
    }

    private static string BuildRtf(string source)
    {
        var rtf = new StringBuilder();
        rtf.Append(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fmodern Consolas;}}");
        rtf.Append(@"{\colortbl;");
        foreach (Color color in new[]
        {
            ExplorerColors.Pick(SystemColors.WindowText, Color.FromArgb(30, 30, 30), 0xE0E0E0),   // 1 text
            ExplorerColors.Pick(SystemColors.WindowText, Color.FromArgb(0, 110, 0), 0x7CCF7C),    // 2 added
            ExplorerColors.Pick(SystemColors.WindowText, Color.FromArgb(170, 0, 0), 0xFF8A80),    // 3 removed
            ExplorerColors.Pick(SystemColors.WindowText, Color.FromArgb(0, 90, 170), 0x6CB8FF),   // 4 hunk
            ExplorerColors.Pick(SystemColors.WindowText, Color.FromArgb(110, 110, 110), 0x9A9A9A), // 5 header
        })
            rtf.Append($@"\red{color.R}\green{color.G}\blue{color.B};");
        rtf.Append('}');
        rtf.Append(@"\f0 ");

        string[] lines = source.Replace("\r\n", "\n").Split('\n');
        int count = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        if (count == 0)
        {
            rtf.Append(@"\cf5 (변경 내용 없음)");
        }
        for (int i = 0; i < Math.Min(count, MaxLines); i++)
        {
            string line = lines[i];
            string style = line switch
            {
                _ when line.StartsWith("+++") || line.StartsWith("---") || line.StartsWith("diff ") ||
                    line.StartsWith("index ") || line.StartsWith("new file") || line.StartsWith("deleted file") ||
                    line.StartsWith("similarity ") || line.StartsWith("rename ") || line.StartsWith("old mode") ||
                    line.StartsWith("new mode") || line.StartsWith("Binary files") => @"\cf5",
                _ when line.StartsWith("@@") => @"\cf4",
                _ when line.StartsWith('+') => @"\cf2",
                _ when line.StartsWith('-') => @"\cf3",
                _ => @"\cf1"
            };
            rtf.Append(style).Append(' ');
            AppendEscaped(rtf, line);
            rtf.Append(@"\par").Append('\n');
        }
        if (count > MaxLines)
            rtf.Append($@"\cf5 … {count - MaxLines:N0}줄 더 있음\par");
        rtf.Append('}');
        return rtf.ToString();
    }

    private static void AppendEscaped(StringBuilder rtf, string line)
    {
        foreach (char c in line)
        {
            switch (c)
            {
                case '\\': rtf.Append(@"\\"); break;
                case '{': rtf.Append(@"\{"); break;
                case '}': rtf.Append(@"\}"); break;
                case '\t': rtf.Append(@"\tab "); break;
                case '\r': break;
                default:
                    if (c < 0x80)
                        rtf.Append(c);
                    else
                        rtf.Append(@"\u").Append((short)c).Append('?');
                    break;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            codeFont?.Dispose();
            codeFont = null;
        }
        base.Dispose(disposing);
    }
}
