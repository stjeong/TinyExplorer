namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool newWindow = args.FirstOrDefault() == "--new-window";
        Application.Run(new ExplorerForm(newWindow, newWindow ? args.ElementAtOrDefault(1) : null));
    }
}
