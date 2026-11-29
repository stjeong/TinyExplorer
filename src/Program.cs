namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        StartupInputMode? inputMode = StartupInputMode.Capture();
        bool newWindow = args.FirstOrDefault() == "--new-window";
        using var windows = new ExplorerWindowContext();
        windows.OpenWindow(newWindow, newWindow ? args.ElementAtOrDefault(1) : null, inputMode);
        Application.Run(windows);
    }
}

internal sealed class ExplorerWindowContext : ApplicationContext
{
    private readonly HashSet<ExplorerForm> windows = [];

    internal void OpenWindow(bool newWindow, string? startingPath, StartupInputMode? inputMode = null)
    {
        var form = new ExplorerForm(this, newWindow, startingPath);
        if (inputMode is { } mode)
            form.Shown += (_, _) => form.ApplyStartupInputMode(mode);
        windows.Add(form);
        form.FormClosed += (_, _) =>
        {
            windows.Remove(form);
            if (windows.Count == 0)
                ExitThread();
        };
        form.Show();
    }
}
