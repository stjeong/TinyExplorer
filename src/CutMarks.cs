namespace TinyExplorer;

// Paths cut with Ctrl+X, shown dimmed in every list like Windows Explorer's cut items until the clipboard
// stops holding them (a copy, another program's clipboard use, or the paste that moved them).
internal static class CutMarks
{
    private static HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);

    internal static event Action? Changed;

    internal static bool IsEmpty => paths.Count == 0;

    internal static bool Contains(string path) => paths.Contains(path);

    internal static void Set(IEnumerable<string> cut)
    {
        paths = new HashSet<string>(cut, StringComparer.OrdinalIgnoreCase);
        Changed?.Invoke();
    }

    internal static void Clear()
    {
        if (paths.Count == 0)
            return;
        paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Changed?.Invoke();
    }

    // Called when the clipboard changes: keeps the marks only while it still holds exactly these paths as a cut.
    internal static void SyncWithClipboard(bool clipboardIsCut, IEnumerable<string> clipboardPaths)
    {
        if (paths.Count == 0)
            return;
        if (!clipboardIsCut || !paths.SetEquals(clipboardPaths))
            Clear();
    }
}
