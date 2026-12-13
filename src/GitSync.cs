using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TinyExplorer;

// "git sync" as Visual Studio Code does it: pull the branch's upstream, then push to it.
internal static class GitSync
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(5);

    // A working tree's root holds .git: a folder, or a file pointing elsewhere (a submodule or added worktree).
    internal static bool IsRepositoryRoot(string folder)
    {
        string git = Path.Combine(folder, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    internal static async Task<(bool Succeeded, string Message)> RunAsync(string folder)
    {
        string? before = await HeadAsync(folder);
        if (await RunStepAsync(folder, "pull") is { } pullFailure)
            return (false, pullFailure);
        // The upstream's commits the branch lacked; a merge commit the pull made is counted as sent, not received.
        int pulled = before is null ? 0 : await CountAsync(folder, $"{before}..@{{u}}") ?? 0;

        // What the upstream lacks, counted before the push sends it.
        int toPush = await CountAsync(folder, "@{u}..HEAD") ?? 0;
        if (await RunStepAsync(folder, "push") is { } pushFailure)
            return (false, pulled > 0 ? $"커밋 {pulled:N0}개 받음, {pushFailure}" : pushFailure);

        var parts = new List<string>();
        if (pulled > 0)
            parts.Add($"커밋 {pulled:N0}개 받음");
        if (toPush > 0)
            parts.Add($"커밋 {toPush:N0}개 보냄");
        return (true, parts.Count > 0 ? $"git sync 완료: {string.Join(", ", parts)}" : "git sync 완료: 이미 최신 상태");
    }

    // The working tree's changes, one per file (untracked folders listed file by file), or why git could not list them.
    internal static async Task<(GitChange[]? Changes, string? Error)> StatusAsync(string folder)
    {
        // -z: names exactly as stored, NUL-separated, never quoted; a rename's original name follows it.
        var (exitCode, output, error) = await RunGitAsync(folder, "status", "--porcelain", "-z", "-uall");
        if (exitCode != 0)
            return (null, $"git status 실패: {FirstNonEmpty(ErrorLine(error), LastLine(error), $"종료 코드 {exitCode}")}");

        var changes = new List<GitChange>();
        string[] fields = output.Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            string field = fields[i];
            if (field.Length < 4)
                continue;
            string status = field[..2];
            string? original = null;
            if (status[0] is 'R' or 'C' && i + 1 < fields.Length)
                original = fields[++i];
            changes.Add(new GitChange(status, field[3..], original));
        }
        return (changes.ToArray(), null);
    }

    // The change to one file as a unified diff: against HEAD, or the whole file when git does not track it.
    internal static async Task<(string? Diff, string? Error)> DiffAsync(string folder, GitChange change)
    {
        string[] arguments = change.IsUntracked
            ? ["diff", "--no-index", "--", "/dev/null", change.Path]
            : await HeadAsync(folder) is null
                ? ["diff", "--cached", "--", change.Path] // No commit yet: what is staged.
                : ["diff", "HEAD", "-M", "--", .. change.Paths];
        var (exitCode, output, error) = await RunGitWithInputAsync(folder, null, ["-c", "core.quotePath=false", .. arguments]);
        // --no-index exits with 1 when the files differ.
        if (exitCode != 0 && !(change.IsUntracked && exitCode == 1))
            return (null, $"git diff 실패: {FirstNonEmpty(ErrorLine(error), LastLine(error), $"종료 코드 {exitCode}")}");
        return (output, null);
    }

    // Stages the files (git add -A) and commits only them with the message; other staged changes stay staged.
    internal static async Task<(bool Succeeded, string Message)> CommitAsync(string folder, string message,
        IReadOnlyCollection<GitChange> changes)
    {
        // The paths go on standard input, so any number of them fits. Only changes with something unstaged are
        // added: a staged deletion or a rename's old name is in neither the index nor the folder, and add refuses it.
        string[] toAdd = changes.Where(change => change.Status[1] != ' ').Select(change => change.Path).ToArray();
        if (toAdd.Length > 0 && await RunStepAsync(folder, string.Join('\0', toAdd), "add", "-A", "--pathspec-from-file=-",
            "--pathspec-file-nul") is { } addFailure)
            return (false, addFailure);
        string pathList = string.Join('\0', changes.SelectMany(change => change.Paths).Distinct());
        if (await RunStepAsync(folder, pathList, "commit", "-m", message, "--only", "--pathspec-from-file=-",
            "--pathspec-file-nul") is { } commitFailure)
            return (false, commitFailure);

        var (exitCode, output, _) = await RunGitAsync(folder, "log", "-1", "--format=%h %s");
        return (true, exitCode == 0 && LastLine(output) is { Length: > 0 } summary
            ? $"git commit 완료: {summary}" : "git commit 완료");
    }

    // Null when the step succeeded, else why it failed.
    private static Task<string?> RunStepAsync(string folder, string command) => RunStepAsync(folder, null, command);

    private static async Task<string?> RunStepAsync(string folder, string? input, string command, params string[] arguments)
    {
        var (exitCode, output, error) = await RunGitWithInputAsync(folder, input, [command, .. arguments]);
        if (exitCode == 0)
            return null;
        // "fatal:"/"error:" (a rejected push), else a merge's conflict summary on standard output, else the first
        // line of the explanation (no upstream branch).
        string reason = FirstNonEmpty(ErrorLine(error), LastLine(output), Lines(error).FirstOrDefault() ?? "",
            $"종료 코드 {exitCode}");
        return $"git {command} 실패: {reason}";
    }

    private static async Task<string?> HeadAsync(string folder)
    {
        var (exitCode, output, _) = await RunGitAsync(folder, "rev-parse", "HEAD");
        return exitCode == 0 && LastLine(output) is { Length: > 0 } head ? head : null;
    }

    private static async Task<int?> CountAsync(string folder, string range)
    {
        var (exitCode, output, _) = await RunGitAsync(folder, "rev-list", "--count", range);
        return exitCode == 0 && int.TryParse(LastLine(output), out int count) ? count : null;
    }

    private static string FirstNonEmpty(params string[] lines) => lines.FirstOrDefault(line => line.Length > 0) ?? "";

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("hint:", StringComparison.OrdinalIgnoreCase));

    private static string LastLine(string text) => Lines(text).LastOrDefault() ?? "";

    // Why git failed, from its first "fatal:" or "error:" line.
    private static string ErrorLine(string text) =>
        Lines(text).FirstOrDefault(line => line.StartsWith("fatal:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) ?? "";

    private static Task<(int ExitCode, string Output, string Error)> RunGitAsync(string folder, params string[] arguments) =>
        RunGitWithInputAsync(folder, null, arguments);

    // input, when given, is written to git's standard input as UTF-8.
    private static async Task<(int ExitCode, string Output, string Error)> RunGitWithInputAsync(string folder, string? input,
        string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        // No console to answer a prompt in: fail instead of waiting for a user name or password. A credential
        // helper's own window (Git Credential Manager) still shows.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new Win32Exception();
        }
        catch (Win32Exception ex)
        {
            return (-1, "", $"error: git을 실행할 수 없습니다. {ex.Message}");
        }

        using (process)
        {
            // Read before writing, so git never waits on a full output pipe while this waits to write.
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();
            if (input is not null)
            {
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(new UTF8Encoding(false).GetBytes(input));
                }
                catch (IOException)
                {
                    // git ended without reading it all; its exit code says why.
                }
            }
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(StepTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // It ended just now.
                }
                return (-1, "", $"error: {StepTimeout.TotalMinutes:N0}분 안에 끝나지 않아 중단했습니다.");
            }
            return (process.ExitCode, await standardOutput, await standardError);
        }
    }
}

// One file in git status --porcelain: XY status, its path, and for a rename or copy the path it came from.
internal sealed record GitChange(string Status, string Path, string? OriginalPath)
{
    internal bool IsUntracked => Status == "??";

    // Every path the change touches: a rename commits the removal of its old name too.
    internal string[] Paths => OriginalPath is null ? [Path] : [Path, OriginalPath];

    internal string Description => Status switch
    {
        "??" => "새 파일",
        "!!" => "무시됨",
        _ when Status.Contains('U') || Status is "AA" or "DD" => "충돌",
        _ => (Status[0] != ' ' ? Status[0] : Status[1]) switch
        {
            'M' => "수정",
            'T' => "형식 변경",
            'A' => "추가",
            'D' => "삭제",
            'R' => "이름 바꿈",
            'C' => "복사",
            _ => Status.Trim()
        }
    };

    internal string DisplayPath => OriginalPath is null ? Path : $"{OriginalPath} → {Path}";
}
