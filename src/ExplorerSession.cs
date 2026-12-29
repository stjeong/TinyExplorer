using System.Text.Json;

namespace TinyExplorer;

internal sealed record ExplorerSession(
    TreeState?[] Tabs, int SelectedIndex, int FontSize = ExplorerForm.DefaultFontSize, bool HideHiddenItems = true,
    Dictionary<string, FolderSort>? FolderSorts = null, DateOnly? LastFolderSortCleanup = null,
    WindowPosition? WindowPosition = null, string[]? Favorites = null, ExplorerSession[]? Windows = null,
    int[]? ColumnOrder = null, int? MainWindow = null, bool DarkTheme = false, // MainWindow: for a detached window, its main window's place in Windows
    ThemeChoice? Theme = null, // DarkTheme: the theme in use; Theme: the one chosen, missing in sessions saved before it
    EntryColumn[]? HiddenColumns = null) // the file list's columns hidden from its header's menu; missing: the defaults
{
    internal static string StoragePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TinyExplorer", "tree-state.json");

    internal static ExplorerSession? Read(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (root.TryGetProperty(nameof(Tabs), out _))
                return root.Deserialize<ExplorerSession>();

            // Earlier versions stored a single tree directly in this file.
            return root.TryGetProperty(nameof(TreeState.SelectedPath), out _) && root.Deserialize<TreeState>() is { } tree
                ? new ExplorerSession([tree], 0)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static bool IsMissingFolder(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(path);
            return root is not null && Path.IsPathFullyQualified(path)
                && (File.GetAttributes(root) & FileAttributes.Directory) != 0
                && MissingOnAvailableVolume(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A disconnected volume or inaccessible path may become available later.
            return false;
        }
    }

    private static bool MissingOnAvailableVolume(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) == 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }

    internal void Save(string path)
    {
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this));
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}

internal sealed record TreeState(string? SelectedPath, string[] ExpandedPaths, string? DirectRoot = null);

internal sealed record WindowPosition(int X, int Y);
