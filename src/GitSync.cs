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

    // The working tree's changes as "XY path" lines, or why git could not list them.
    internal static async Task<(string[]? Changes, string? Error)> StatusAsync(string folder)
    {
        // quotePath off: non-ASCII names as they are, not as octal escapes.
        var (exitCode, output, error) = await RunGitAsync(folder, "-c", "core.quotePath=false", "status", "--porcelain");
        if (exitCode != 0)
            return (null, $"git status 실패: {FirstNonEmpty(ErrorLine(error), LastLine(error), $"종료 코드 {exitCode}")}");
        return (output.Split('\n').Select(line => Unquote(line.TrimEnd('\r'))).Where(line => line.Length > 0).ToArray(), null);
    }

    // git quotes a name with spaces ("XY \"a b.txt\""); show it as typed when nothing in it is escaped.
    private static string Unquote(string line) =>
        line.Length > 4 && line[3] == '"' && line[^1] == '"' && !line.Contains('\\')
            ? line[..3] + line[4..^1] : line;

    // Stages every change (git add -A) and commits it with the message.
    internal static async Task<(bool Succeeded, string Message)> CommitAsync(string folder, string message)
    {
        if (await RunStepAsync(folder, "add", "-A") is { } addFailure)
            return (false, addFailure);
        if (await RunStepAsync(folder, "commit", "-m", message) is { } commitFailure)
            return (false, commitFailure);

        var (exitCode, output, _) = await RunGitAsync(folder, "log", "-1", "--format=%h %s");
        return (true, exitCode == 0 && LastLine(output) is { Length: > 0 } summary
            ? $"git commit 완료: {summary}" : "git commit 완료");
    }

    // Null when the step succeeded, else why it failed.
    private static async Task<string?> RunStepAsync(string folder, string command, params string[] arguments)
    {
        var (exitCode, output, error) = await RunGitAsync(folder, [command, .. arguments]);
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

    private static async Task<(int ExitCode, string Output, string Error)> RunGitAsync(string folder, params string[] arguments)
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
            process.StandardInput.Close();
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
            Task<string> standardError = process.StandardError.ReadToEndAsync();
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
