using System.Runtime.InteropServices;

namespace TinyExplorer;

// The theme chosen in the 보기 menu; Default follows DeskInfo's setting (DeskInfoTheme).
internal enum ThemeChoice
{
    Default,
    Light,
    Dark
}

// Neutral colours close to Windows 11 File Explorer's light and dark looks; high contrast falls back to system
// colours in both.
internal static class ExplorerColors
{
    // The theme in use, for every window of the app.
    internal static bool DarkTheme { get; private set; }
    internal static bool IsDark => DarkTheme && !SystemInformation.HighContrast;

    internal static Color Surface => Pick(SystemColors.Window, SystemColors.Window, 0x1C1C1C);
    internal static Color Text => Pick(SystemColors.WindowText, SystemColors.WindowText, 0xF0F0F0);
    // Names of EFS-encrypted files and folders.
    internal static Color EncryptedText => Pick(SystemColors.WindowText, Rgb(0xCA6000), 0xFFA04D);
    internal static Color SecondaryText => Pick(SystemColors.WindowText, Rgb(0x606060), 0xA8A8A8);
    internal static Color DisabledText => Pick(SystemColors.GrayText, Rgb(0xA0A0A0), 0x6E6E6E);
    internal static Color TitleBar => Pick(SystemColors.Control, Rgb(0xE8E8E8), 0x202020);
    internal static Color Divider => Pick(SystemColors.WindowText, Rgb(0xC8C8C8), 0x4A4A4A);
    internal static Color Chrome => Pick(SystemColors.Control, Rgb(0xF3F3F3), 0x2D2D2D);
    internal static Color Sidebar => Pick(SystemColors.Window, Rgb(0xFBFBFB), 0x191919);
    internal static Color Border => Pick(SystemColors.WindowText, Rgb(0xE5E5E5), 0x3A3A3A);
    internal static Color Hover => Pick(SystemColors.Highlight, Rgb(0xE6E6E6), 0x3A3A3A);
    internal static Color Pressed => Pick(SystemColors.Highlight, Rgb(0xDADADA), 0x484848);
    internal static Color Selection => Pick(SystemColors.Highlight, Rgb(0xE1EDFF), 0x2B4560);
    internal static Color SelectionText => SystemInformation.HighContrast ? SystemColors.HighlightText : Text;
    internal static Color Accent => Pick(SystemColors.Highlight, Rgb(0x005FB8), 0x60CDFF);
    internal static Color Star => Pick(SystemColors.WindowText, Rgb(0xA3660C), 0xF2B84B);
    internal static Color MenuBackground => Rgb(0x2B2B2B);

    internal static Color Pick(Color highContrast, Color light, int dark) =>
        SystemInformation.HighContrast ? highContrast : DarkTheme ? Rgb(dark) : light;

    internal static Color Rgb(int value) => Color.FromArgb(value >> 16, value >> 8 & 0xFF, value & 0xFF);

    // Call before the windows are created, or have each window apply its theme again afterwards.
    internal static void SetDarkTheme(bool dark)
    {
        DarkTheme = dark;
#pragma warning disable WFO5001 // Dark mode in WinForms is still marked experimental; it covers the dialogs.
        Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001
        if (dark)
            ToolStripManager.Renderer = new DarkMenuRenderer();
        else
            ToolStripManager.RenderMode = ToolStripManagerRenderMode.Professional;
    }

    // The scroll bars, selection and expand buttons of a list or tree.
    internal static void ApplyExplorerTheme(Control control)
    {
        SetWindowTheme(control.Handle, SystemInformation.HighContrast ? null : IsDark ? "DarkMode_Explorer" : "Explorer", null);
        if (control is ListView)
        {
            nint header = SendMessage(control.Handle, 0x101F /* LVM_GETHEADER */, 0, 0);
            if (header != 0)
                SetWindowTheme(header, IsDark ? "DarkMode_ItemsView" : null, null);
        }
    }

    // WinForms gives a text box the dark edit theme when it is created in dark mode, and that theme paints its
    // own background, so it has to follow a later change.
    internal static void ApplyEditTheme(TextBox input)
    {
        if (input.IsHandleCreated)
            SetWindowTheme(input.Handle, IsDark ? "DarkMode_CFD" : null, null);
    }

    // The thin frame Windows draws around a window.
    internal static void ApplyWindowFrame(Form form)
    {
        const int UseImmersiveDarkMode = 20; // DWMWA_USE_IMMERSIVE_DARK_MODE
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(form.Handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(nint window, string? subAppName, string? subIdList);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
