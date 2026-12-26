namespace TinyExplorer;

// Copying and moving files for paste and drag and drop. The shell's copy engine does the work, except when it
// would have to copy a symbolic link or junction (see LinkTransfer); then TinyExplorer copies the items itself.
internal static class FileTransfer
{
    // The paths of the items created directly in the destination; null when the user cancelled before anything
    // started.
    internal static async Task<string[]?> RunAsync(Form owner, string[] sources, string destination, bool move)
    {
        nint handle = owner.Handle;
        // A move on one drive only renames, which keeps links as they are.
        bool copiesData = !move || sources.Any(source => !SameDrive(source, destination));
        if (copiesData)
        {
            LinkTransfer.Scan scan = await ShellFileOperation.RunAsync(handle, () => LinkTransfer.Count(sources));
            if (scan.Links > 0)
                return await RunWithLinksAsync(owner, sources, destination, move, scan);
        }
        return move
            ? await ShellFileOperation.MoveAsync(sources, destination, handle)
            : await ShellFileOperation.CopyAsync(sources, destination, handle);
    }

    private static async Task<string[]?> RunWithLinksAsync(Form owner, string[] sources, string destination, bool move,
        LinkTransfer.Scan scan)
    {
        string target = Path.TrimEndingDirectorySeparator(destination);
        var copyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // As with the shell, a copy into the folder the item is in gets a "- Copy" name.
        string TargetName(string source) =>
            !move && string.Equals(Path.GetDirectoryName(source), target, StringComparison.OrdinalIgnoreCase)
                ? ShellFileOperation.NameForCopy(source, copyNames)
                : Path.GetFileName(source);

        string[] conflicts = sources.Select(source => Path.TrimEndingDirectorySeparator(source))
            .Where(source => !string.Equals(Path.GetDirectoryName(source), target, StringComparison.OrdinalIgnoreCase) &&
                LinkTransfer.Info(Path.Combine(destination, Path.GetFileName(source))) is not null)
            .Select(Path.GetFileName).ToArray()!;
        string verb = move ? "이동" : "복사";
        string question = $"심볼릭 링크나 정션이 {scan.Links:N0}개 들어 있어, Windows 셸 대신 TinyExplorer가 직접 {verb}합니다.\n" +
            "링크는 가리키는 내용을 복사하지 않고 같은 대상의 링크로 다시 만듭니다.";
        if (conflicts.Length > 0)
        {
            string names = string.Join("\n", conflicts.Take(8)) + (conflicts.Length > 8 ? $"\n… 외 {conflicts.Length - 8}개" : "");
            if (MessageBox.Show(owner, $"{question}\n\n대상 폴더에 같은 이름이 있습니다. 폴더는 합치고 같은 파일은 덮어쓸까요?\n\n{names}",
                    verb, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return null;
        }

        using var cancel = new CancellationTokenSource();
        var window = new LinkTransferForm(verb, scan, cancel, owner.Font);
        window.Show(owner);
        try
        {
            var progress = new Progress<LinkTransfer.Progress>(window.ShowProgress);
            LinkTransfer.Result result = await ShellFileOperation.RunAsync(owner.Handle,
                () => LinkTransfer.Run(sources, destination, move, TargetName, progress, cancel.Token));
            window.Close();
            if (result.Failures.Count > 0 && !owner.IsDisposed)
            {
                string details = string.Join("\n", result.Failures.Take(10)) +
                    (result.Failures.Count > 10 ? $"\n… 외 {result.Failures.Count - 10:N0}개" : "");
                MessageBox.Show(owner, $"{verb}하지 못한 항목이 있습니다.{(move ? " 이 항목들의 원본은 지우지 않았습니다." : "")}\n\n{details}",
                    verb, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return result.Created;
        }
        finally
        {
            window.Dispose();
        }
    }

    private static bool SameDrive(string source, string destination) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(destination)),
            StringComparison.OrdinalIgnoreCase);
}
