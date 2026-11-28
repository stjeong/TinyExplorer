namespace TinyExplorer;

internal static class ExplorerColors
{
    internal static Color Surface => SystemColors.Window;
    internal static Color Text => SystemColors.WindowText;
    internal static Color Chrome => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(245, 247, 250);
    internal static Color Sidebar => SystemInformation.HighContrast ? Surface : Color.FromArgb(249, 250, 252);
    internal static Color Border => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(219, 225, 233);
    internal static Color Selection => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(225, 237, 255);
    internal static Color SelectionText => SystemInformation.HighContrast ? SystemColors.HighlightText : Text;
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(36, 96, 193);
}
