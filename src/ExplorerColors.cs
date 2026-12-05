namespace TinyExplorer;

// Neutral light colours close to Windows 11 File Explorer; high contrast falls back to system colours.
internal static class ExplorerColors
{
    internal static Color Surface => SystemColors.Window;
    internal static Color Text => SystemColors.WindowText;
    // Names of EFS-encrypted files and folders.
    internal static Color EncryptedText => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(202, 96, 0);
    internal static Color SecondaryText => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(96, 96, 96);
    internal static Color DisabledText => SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(160, 160, 160);
    internal static Color TitleBar => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(232, 232, 232);
    internal static Color Divider => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(200, 200, 200);
    internal static Color Chrome => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(243, 243, 243);
    internal static Color Sidebar => SystemInformation.HighContrast ? Surface : Color.FromArgb(251, 251, 251);
    internal static Color Border => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(229, 229, 229);
    internal static Color Hover => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(230, 230, 230);
    internal static Color Pressed => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(218, 218, 218);
    internal static Color Selection => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(225, 237, 255);
    internal static Color SelectionText => SystemInformation.HighContrast ? SystemColors.HighlightText : Text;
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 95, 184);
}
