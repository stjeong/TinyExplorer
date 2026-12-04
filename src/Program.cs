using System.Runtime.InteropServices;
using System.Text.Json;

namespace TinyExplorer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0].ToLowerInvariant() is "--help" or "-h" or "/?" or "-?")
        {
            ShowHelp();
            return;
        }

        // --add <folder>: open the folder in a tab, in the running instance when there is one.
        // --add:N <folder>: show the folder in tab N (from 0), or in the last tab when there is no tab N.
        string? addPath = null;
        int? addTabIndex = null;
        if (args.Length >= 2 && ParseAddOption(args[0], out addTabIndex))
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
            if (addPath is null || !InstanceChannel.TrySend(addPath, addTabIndex))
                activation.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        StartupInputMode? inputMode = StartupInputMode.Capture();
        using var windows = new ExplorerWindowContext();
        windows.RestoreWindows(inputMode);
        if (addPath is not null)
            windows.OpenFolderTab(addPath, addTabIndex);
        using var ui = new WindowsFormsSynchronizationContext();
        var activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => ui.Post(_ => windows.ActivateWindow(), null), null, Timeout.Infinite, false);
        using var channelLifetime = new CancellationTokenSource();
        _ = InstanceChannel.ListenAsync((path, tabIndex) => ui.Post(_ => windows.OpenFolderTab(path, tabIndex), null),
            channelLifetime.Token);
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

    private static bool ParseAddOption(string option, out int? tabIndex)
    {
        tabIndex = null;
        if (string.Equals(option, "--add", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!option.StartsWith("--add:", StringComparison.OrdinalIgnoreCase))
            return false;

        // A number that is not a valid tab index still opens the folder, in the last tab.
        tabIndex = int.TryParse(option.AsSpan(6), out int index) && index >= 0 ? index : int.MaxValue;
        return true;
    }

    private static void ShowHelp()
    {
        Version version = typeof(Program).Assembly.GetName().Version!;
        string help = $"""
            TinyExplorer v{version.ToString(3)}

            사용법:
              TinyExplorer.exe
                  저장된 창과 탭을 복원해 실행합니다.
                  이미 실행 중이면 그 창을 앞으로 가져옵니다.

              TinyExplorer.exe --add <폴더_경로>
                  폴더를 탭으로 엽니다. 실행 중인 TinyExplorer가 있으면 그 프로그램에서 열고,
                  없으면 새로 실행합니다. 이미 그 폴더를 연 탭이 있으면 그 탭으로 전환합니다.
                  상대 경로와 %변수%를 쓸 수 있습니다.

              TinyExplorer.exe --add:N <폴더_경로>
                  폴더를 N번 탭(첫 탭이 0번)에 보여 줍니다. N번 탭이 없으면 마지막 탭에 보여 줍니다.

              TinyExplorer.exe --help
                  이 도움말을 출력합니다. -h, /? 도 같습니다.

            예:
              TinyExplorer.exe --add "D:\Tools\FileStore"
              TinyExplorer.exe --add .
              TinyExplorer.exe --add:0 "D:\Tools\FileStore"
            """;

        // A GUI-subsystem program has no console of its own: write to the one it was started from,
        // or to redirected output, and fall back to a message box when there is neither.
        if (IsOutputRedirected() || AttachConsole(AttachParentProcess))
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(help);
            Console.Out.Flush();
            return;
        }

        ApplicationConfiguration.Initialize();
        MessageBox.Show(help, "TinyExplorer 도움말", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static bool IsOutputRedirected()
    {
        nint output = GetStdHandle(StandardOutput);
        return output != 0 && output != -1;
    }

    private const uint AttachParentProcess = unchecked((uint)-1);
    private const int StandardOutput = -11;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);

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

    internal void OpenFolderTab(string path, int? tabIndex = null)
    {
        if (exiting || (activeWindow ?? windows.FirstOrDefault()) is not { } active)
            return;

        if (tabIndex is { } index)
        {
            ActivateWindow(active);
            active.ShowFolderInTab(index, path);
            return;
        }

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
