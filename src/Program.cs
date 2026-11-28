namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        StartupInputMode? inputMode = StartupInputMode.Capture();
        bool newWindow = args.FirstOrDefault() == "--new-window";
        using var form = new ExplorerForm(newWindow, newWindow ? args.ElementAtOrDefault(1) : null);
        if (inputMode is { } mode)
            form.Shown += (_, _) => form.ApplyStartupInputMode(mode);
        Application.Run(form);
    }
}
