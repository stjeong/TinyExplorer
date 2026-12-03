using System.Runtime.InteropServices;
using System.Text.Json;

namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // --add <folder>: open the folder in a new tab, in the running instance when there is one.
        string? addPath = null;
        if (args.Length >= 2 && string.Equals(args[0], "--add", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                addPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(args[1].Trim().Trim('"')));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                addPath = args[1];
            }
        }

        const string instanceName = @"Local\TinyExplorer.stjeong";
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Activate");
        using var instance = new Mutex(true, instanceName, out bool firstInstance);
        if (!firstInstance)
        {
            // A launch from the foreground can pass its activation permission to the running app.
            AllowSetForegroundWindow(uint.MaxValue);
            if (addPath is null || !InstanceChannel.TrySend(addPath))
                activation.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        StartupInputMode? inputMode = StartupInputMode.Capture();
        using var windows = new ExplorerWindowContext();
        windows.RestoreWindows(inputMode);
        if (addPath is not null)
            windows.OpenFolderTab(addPath);
        using var ui = new WindowsFormsSynchronizationContext();
        var activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => ui.Post(_ => windows.ActivateWindow(), null), null, Timeout.Infinite, false);
        using var channelLifetime = new CancellationTokenSource();
        _ = InstanceChannel.ListenAsync(path => ui.Post(_ => windows.OpenFolderTab(path), null), channelLifetime.Token);
        try
        {
            using var hotKey = new ExplorerHotKey(windows.ActivateWindow);
            windows.StartUpdateChecks();
            Application.Run(windows);
        }
        finally
        {
            channelLifetime.Cancel();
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
    private readonly System.Windows.Forms.Timer sessionSaveTimer = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer updateCheckTimer = new() { Interval = (int)TimeSpan.FromDays(1).TotalMilliseconds };
    private readonly CancellationTokenSource updateCheckLifetime = new();
    private ExplorerForm? activeWindow;
    private Version? availableUpdate;
    private bool restoring;
    private bool exiting;

    internal ExplorerWindowContext()
    {
        sessionSaveTimer.Tick += (_, _) => SaveSession();
        updateCheckTimer.Tick += (_, _) => StartUpdateChecks();
    }

    internal void StartUpdateChecks() => _ = CheckForUpdateAsync();

    private async Task CheckForUpdateAsync()
    {
        updateCheckTimer.Stop();
        CancellationToken cancellationToken = updateCheckLifetime.Token;
        try
        {
            Version installed = typeof(ExplorerForm).Assembly.GetName().Version!;
            ExplorerUpdate? update = await ExplorerUpdate.FindLatestAsync(installed, ExplorerUpdate.IsPackaged, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return;

            availableUpdate = update?.Version;
            foreach (ExplorerForm form in windows)
                form.SetAvailableUpdate(availableUpdate);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            JsonException or KeyNotFoundException or FormatException or InvalidOperationException or OperationCanceledException)
        {
            // Keep the last successful result and try again at the next interval.
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
                updateCheckTimer.Start();
        }
    }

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
        form.SetAvailableUpdate(availableUpdate);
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

    internal void OpenFolderTab(string path)
    {
        if (exiting || (activeWindow ?? windows.FirstOrDefault()) is not { } active)
            return;

        // Prefer a tab already open on the folder, in the active window first, then in the others.
        foreach (ExplorerForm form in windows.OrderByDescending(form => form == active))
        {
            if (form.FindFolderTab(path) is { } tab)
            {
                ActivateWindow(form);
                form.SelectFolderTab(tab);
                return;
            }
        }

        ActivateWindow(active);
        active.OpenFolderInNewTab(path);
    }

    internal void ActivateWindow()
    {
        if (!exiting && (activeWindow ?? windows.FirstOrDefault()) is { } form)
            ActivateWindow(form);
    }

    private void ActivateWindow(ExplorerForm form)
    {
        if (exiting)
            return;

        if (form.WindowState == FormWindowState.Minimized)
            form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    internal void SaveSession()
    {
        sessionSaveTimer.Stop();
        if (restoring || exiting || windows.Count == 0)
            return;

        ExplorerSession[] sessions = windows.Select(form => form.CaptureSession()).ToArray();
        (sessions[0] with { Windows = sessions }).Save(ExplorerSession.StoragePath);
    }

    internal void QueueSessionSave()
    {
        if (restoring || exiting)
            return;

        sessionSaveTimer.Stop();
        sessionSaveTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sessionSaveTimer.Dispose();
            updateCheckTimer.Dispose();
            updateCheckLifetime.Cancel();
            updateCheckLifetime.Dispose();
        }
        base.Dispose(disposing);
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
