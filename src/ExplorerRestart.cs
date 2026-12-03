using System.ComponentModel;
using System.Diagnostics;

namespace TinyExplorer;

// Force-ends every explorer.exe on the system and starts one again, but only once none is left.
internal static class ExplorerRestart
{
    private const string ProcessName = "explorer";
    private const int ExitWaitMilliseconds = 5000;

    internal enum Outcome { Restarted, AlreadyRunning, NotAllEnded }

    internal sealed record Result(Outcome Outcome, int Remaining, IReadOnlyList<string> Errors);

    internal static Result Run()
    {
        var errors = new List<string>();
        Process[] running = Process.GetProcessesByName(ProcessName);
        var endedIds = new HashSet<int>(running.Select(process => process.Id));
        try
        {
            foreach (Process process in running)
            {
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // InvalidOperationException: the process already exited.
                    if (ex is not InvalidOperationException)
                        errors.Add($"PID {process.Id} — {ex.Message}");
                }
            }

            foreach (Process process in running)
            {
                try
                {
                    process.WaitForExit(ExitWaitMilliseconds);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        finally
        {
            foreach (Process process in running)
                process.Dispose();
        }

        Process[] remaining = Process.GetProcessesByName(ProcessName);
        try
        {
            if (remaining.Length > 0)
            {
                // Windows restarts the shell on its own once it ends; starting another would only open a folder window.
                int notEnded = remaining.Count(process => endedIds.Contains(process.Id));
                return notEnded > 0
                    ? new Result(Outcome.NotAllEnded, notEnded, errors)
                    : new Result(Outcome.AlreadyRunning, 0, errors);
            }
        }
        finally
        {
            foreach (Process process in remaining)
                process.Dispose();
        }

        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using (Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true })) { }
        return new Result(Outcome.Restarted, 0, errors);
    }
}
