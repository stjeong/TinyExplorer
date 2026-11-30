using System.Runtime.InteropServices;

namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        const string instanceName = @"Local\TinyExplorer.stjeong";
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Activate");
        using var instance = new Mutex(true, instanceName, out bool firstInstance);
        if (!firstInstance)
        {
            // A launch from the foreground can pass its activation permission to the running app.
            AllowSetForegroundWindow(uint.MaxValue);
            activation.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        StartupInputMode? inputMode = StartupInputMode.Capture();
        using var windows = new ExplorerWindowContext();
        windows.RestoreWindows(inputMode);
        using var ui = new WindowsFormsSynchronizationContext();
        var activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => ui.Post(_ => windows.ActivateWindow(), null), null, Timeout.Infinite, false);
        try
        {
            using var hotKey = new ExplorerHotKey(windows.ActivateWindow);
            Application.Run(windows);
        }
        finally
        {
            using var stopped = new ManualResetEvent(false);
            if (activationWait.Unregister(stopped))
                stopped.WaitOne();
            instance.ReleaseMutex();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}

internal sealed class ExplorerWindowContext : ApplicationContext
{
    private readonly HashSet<ExplorerForm> windows = [];
    private ExplorerForm? activeWindow;
    private bool restoring;
    private bool exiting;

    internal void RestoreWindows(StartupInputMode? inputMode)
    {
        ExplorerSession? session = ExplorerSession.Read(ExplorerSession.StoragePath);
        restoring = true;
        if (session?.Windows is { Length: > 0 } savedWindows)
        {
            foreach (ExplorerSession savedWindow in savedWindows)
                ShowWindow(savedWindow, null, true, inputMode);
        }
        else
        {
            ShowWindow(session, null, true, inputMode);
        }
        restoring = false;
    }

    internal void OpenWindow(ExplorerForm source, string? startingPath)
    {
        ShowWindow(source.CaptureSession(), startingPath, false, null);
        SaveSession();
    }

    private void ShowWindow(ExplorerSession? session, string? startingPath, bool restore, StartupInputMode? inputMode)
    {
        var form = new ExplorerForm(this, session, restore, startingPath);
        if (inputMode is { } mode)
            form.Shown += (_, _) => form.ApplyStartupInputMode(mode);
        windows.Add(form);
        form.Activated += (_, _) => activeWindow = form;
        form.FormClosed += (_, _) =>
        {
            windows.Remove(form);
            if (activeWindow == form)
                activeWindow = null;
            if (windows.Count == 0)
                ExitThread();
            else
                SaveSession();
        };
        form.Show();
    }

    internal void ActivateWindow()
    {
        if (exiting || (activeWindow ?? windows.FirstOrDefault()) is not { } form)
            return;

        if (form.WindowState == FormWindowState.Minimized)
            form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    internal void SaveSession()
    {
        if (restoring || exiting || windows.Count == 0)
            return;

        ExplorerSession[] sessions = windows.Select(form => form.CaptureSession()).ToArray();
        (sessions[0] with { Windows = sessions }).Save(ExplorerSession.StoragePath);
    }

    internal void SaveLastWindow()
    {
        if (windows.Count == 1)
            SaveSession();
    }

    internal void ExitApplication()
    {
        SaveSession();
        exiting = true;
        try
        {
            Application.Exit();
        }
        finally
        {
            exiting = false;
        }
    }
}
