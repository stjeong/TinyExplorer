using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// Lists this process in DeskInfo while it runs, when DeskInfo is in the Start menu:
// "DeskInfo.exe --add-program TinyExplorer <pid>" at start and "--del-program <pid>" at exit.
internal static class DeskInfoRegistration
{
    private const string AppName = "DeskInfo";
    private static Thread? registration;
    private static StartMenuApp? deskInfo;

    // Searching the Start menu takes a moment, so it runs beside the startup.
    internal static void Register()
    {
        registration = new Thread(() =>
        {
            // Waiting for the command keeps it ahead of the removal when TinyExplorer closes at once.
            if (StartMenuApp.FindNow(AppName) is { } app && Run(app, TimeSpan.FromSeconds(3), "--add-program", "TinyExplorer", Environment.ProcessId.ToString()))
                deskInfo = app;
        })
        { IsBackground = true, Name = "DeskInfo registration" };
        // The shell's folders want a single-threaded apartment.
        registration.SetApartmentState(ApartmentState.STA);
        registration.Start();
    }

    internal static void Unregister()
    {
        // An exit right after the start waits a little for the registration, so it is not left behind.
        if (registration is null || !registration.Join(TimeSpan.FromSeconds(5)) || deskInfo is not { } app)
            return;
        Run(app, TimeSpan.Zero, "--del-program", Environment.ProcessId.ToString());
        deskInfo = null;
    }

    private static bool Run(StartMenuApp app, TimeSpan wait, params string[] arguments)
    {
        try
        {
            app.Start(wait, arguments);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or COMException or IOException or UnauthorizedAccessException)
        {
            // DeskInfo is optional; TinyExplorer runs the same without it.
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }
}
