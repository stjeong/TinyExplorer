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
        // A file in place of the folder opens its folder with the file selected.
        string? addPath = null;
        int? addTabIndex = null;
        if (args.Length >= 2 && ParseAddOption(args[0], out addTabIndex))
        {
            addPath = ParseAddPath(args[1]);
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
        // Before any window shows, so the first control focused is already switched to half-width.
        using var halfWidthInput = new HalfWidthInput();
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
            try
            {
                FolderOpenRegistration.UpdateCommand();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                // The option keeps its old command; the settings window reports problems when it is changed.
            }
            Application.Run(windows);
        }
        finally
        {
            channelLifetime.Cancel();
            DeskInfoRegistration.Unregister();
            using var stopped = new ManualResetEvent(false);
            if (activationWait.Unregister(stopped))
                stopped.WaitOne();
            instance.ReleaseMutex();
        }
    }

    private static string ParseAddPath(string argument)
    {
        // "C:\" arrives as C:" because the command line reads \" as a literal quote; drop that stray quote.
        string path = Environment.ExpandEnvironmentVariables(argument.Trim().Trim('"').Trim());
        // A bare drive such as C: means the drive's current folder to GetFullPath; here it means the drive root.
        if (path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            path += Path.DirectorySeparatorChar;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return path;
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

              TinyExplorer.exe --add <폴더_또는_파일_경로>
                  폴더를 탭으로 엽니다. 실행 중인 TinyExplorer가 있으면 그 프로그램에서 열고,
                  없으면 새로 실행합니다. 이미 그 폴더를 연 탭이 있으면 그 탭으로 전환합니다.
                  파일을 지정하면 그 파일이 있는 폴더를 열고 파일을 선택합니다.
                  상대 경로와 %변수%를 쓸 수 있습니다.

              TinyExplorer.exe --add:N <폴더_또는_파일_경로>
                  폴더를 N번 탭(첫 탭이 0번)에 보여 줍니다. N번 탭이 없으면 마지막 탭에 보여 줍니다.
                  파일을 지정하면 그 파일이 있는 폴더를 보여 주고 파일을 선택합니다.

              TinyExplorer.exe --help
                  이 도움말을 출력합니다. -h, /? 도 같습니다.

            예:
              TinyExplorer.exe --add "C:\temp"
              TinyExplorer.exe --add .
              TinyExplorer.exe --add:0 "C:\temp"
              TinyExplorer.exe --add "C:\temp\readme.txt"
            """;

        // A GUI-subsystem program has no console of its own: write to the one it was started from,
        // or to redirected output, and fall back to a message box when there is neither.
        if (IsOutputRedirected())
        {
            Console.Out.WriteLine(help);
            Console.Out.Flush();
            return;
        }

        if (AttachConsole(AttachParentProcess))
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(help);
            Console.Out.Flush();
            // The shell does not wait for a GUI program and has already drawn its prompt above the help;
            // an Enter key in its input makes it draw a fresh prompt below, as if the command had just ended.
            PressEnterInConsole();
            FreeConsole();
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

    private static void PressEnterInConsole()
    {
        using var input = CreateFile("CONIN$", GenericRead | GenericWrite, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
        if (input.IsInvalid)
            return;

        KeyInputRecord[] keys =
        [
            new() { EventType = KeyEvent, KeyDown = 1, RepeatCount = 1, VirtualKeyCode = 0x0D, VirtualScanCode = 0x1C, Character = '\r' },
            new() { EventType = KeyEvent, KeyDown = 0, RepeatCount = 1, VirtualKeyCode = 0x0D, VirtualScanCode = 0x1C, Character = '\r' }
        ];
        WriteConsoleInput(input, keys, (uint)keys.Length, out _);
    }

    // INPUT_RECORD holding a KEY_EVENT_RECORD.
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct KeyInputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort RepeatCount;
        [FieldOffset(10)] public ushort VirtualKeyCode;
        [FieldOffset(12)] public ushort VirtualScanCode;
        [FieldOffset(14)] public char Character;
        [FieldOffset(16)] public uint ControlKeyState;
    }

    private const ushort KeyEvent = 0x0001;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share,
        nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "WriteConsoleInputW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsoleInput(Microsoft.Win32.SafeHandles.SafeFileHandle input, KeyInputRecord[] records,
        uint count, out uint written);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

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
    private bool disposed;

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
        // Before the theme menu, the choice was light or dark; a first start follows DeskInfo.
        ThemeChoice = session is null ? ThemeChoice.Default
            : session.Theme ?? (session.DarkTheme ? ThemeChoice.Dark : ThemeChoice.Light);
        // For Default, the theme of the last run shows until DeskInfo answers.
        ExplorerColors.SetDarkTheme(ThemeChoice == ThemeChoice.Dark ||
            (ThemeChoice == ThemeChoice.Default && session?.DarkTheme == true));
        restoring = true;
        if (session?.Windows is { Length: > 0 } savedWindows)
        {
            // Main windows are saved before the windows detached from them.
            var restored = new List<ExplorerForm>();
            foreach (ExplorerSession savedWindow in savedWindows)
            {
                ExplorerForm? main = savedWindow.MainWindow is { } index && index >= 0 && index < restored.Count
                    ? restored[index] : null;
                restored.Add(ShowWindow(savedWindow, null, true, inputMode, main?.MainWindow ?? main));
            }
        }
        else
        {
            ShowWindow(session, null, true, inputMode);
        }
        restoring = false;
        // Asked even when another theme is chosen, so switching to Default later has the answer already.
        if (windows.FirstOrDefault(form => form.MainWindow is null) is { } firstMain)
            DeskInfoTheme.Request(firstMain.Handle);
    }

    internal void OpenWindow(ExplorerForm source, string? startingPath)
    {
        ShowWindow(source.CaptureSession(), startingPath, false, null);
        SaveSession();
    }

    // Shows a tab taken out of the source window in a window of its own, which can dock back to the main window.
    internal ExplorerForm DetachTab(ExplorerForm source, ExplorerTab tab, Point location)
    {
        ExplorerForm form = ShowWindow(source.CaptureSession(), null, false, null, source.MainWindow ?? source, tab, location);
        SaveSession();
        return form;
    }

    private ExplorerForm ShowWindow(ExplorerSession? session, string? startingPath, bool restore, StartupInputMode? inputMode,
        ExplorerForm? mainWindow = null, ExplorerTab? detachedTab = null, Point? location = null)
    {
        var form = new ExplorerForm(this, session, restore, startingPath, mainWindow, detachedTab, location);
        form.SetAvailableUpdate(availableUpdate);
        if (inputMode is { } mode)
            form.Shown += (_, _) => form.ApplyStartupInputMode(mode);
        windows.Add(form);
        form.Activated += (_, _) => activeWindow = form;
        form.FormClosed += (_, _) =>
        {
            // A detached window already left the set when it closes along with its main window.
            if (!windows.Remove(form))
                return;
            if (activeWindow == form)
                activeWindow = null;
            CloseDetachedWindows(form);
            if (windows.Count == 0)
                ExitThread();
            else
                SaveSession();
        };
        form.Show();
        return form;
    }

    // Detached windows belong to their main window and close with it.
    private void CloseDetachedWindows(ExplorerForm main)
    {
        if (exiting)
            return; // Application.Exit closes every window itself.

        ExplorerForm[] detached = windows.Where(form => form.MainWindow == main).ToArray();
        // Leave the set first, so none of them saves a session without its main window.
        windows.ExceptWith(detached);
        foreach (ExplorerForm form in detached)
        {
            if (activeWindow == form)
                activeWindow = null;
            form.Close();
        }
    }

    internal ThemeChoice ThemeChoice { get; private set; }
    private bool? deskInfoDark; // DeskInfo's last answer

    internal void SetThemeChoice(ThemeChoice choice)
    {
        ThemeChoice = choice;
        if (choice == ThemeChoice.Default)
        {
            // DeskInfo may have started since it was last asked, or changed its setting while not running.
            if (windows.FirstOrDefault(form => form.MainWindow is null) is { } main)
                DeskInfoTheme.Request(main.Handle);
        }
        ShowTheme(choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => deskInfoDark ?? ExplorerColors.DarkTheme
        });
        SaveSession();
    }

    // DeskInfo's answer, or its broadcast after its setting changed; every top-level window gets the broadcast.
    // window: DeskInfo's own window.
    internal void OnDeskInfoTheme(bool dark, nint window)
    {
        DeskInfoRegistration.OnDeskInfoWindow(window);
        deskInfoDark = dark;
        if (ThemeChoice == ThemeChoice.Default && ExplorerColors.DarkTheme != dark)
        {
            ShowTheme(dark);
            SaveSession();
        }
    }

    private void ShowTheme(bool dark)
    {
        if (ExplorerColors.DarkTheme != dark)
            ExplorerColors.SetDarkTheme(dark);
        // Also when the colours stay: the menu marks the new choice.
        foreach (ExplorerForm form in windows)
            form.ApplyTheme();
    }

    internal void UpdateFavoriteCounts()
    {
        foreach (ExplorerForm form in windows)
            form.UpdateFavoriteCount();
    }

    internal void OpenFolderTab(string path, int? tabIndex = null)
    {
        if (exiting || (activeWindow ?? windows.FirstOrDefault()) is not { } active)
            return;

        // A file opens its folder, with the file selected.
        string? selectPath = null;
        if (File.Exists(path) && Path.GetDirectoryName(path) is { } folder)
        {
            selectPath = path;
            path = folder;
        }

        if (tabIndex is { } index)
        {
            ActivateWindow(active);
            active.ShowFolderInTab(index, path, selectPath);
            return;
        }

        // Prefer a tab already open on the folder, in the active window first, then in the others.
        foreach (ExplorerForm form in windows.OrderByDescending(form => form == active))
        {
            if (form.FindFolderTab(path) is { } tab)
            {
                ActivateWindow(form);
                form.SelectFolderTab(tab, selectPath);
                return;
            }
        }

        ActivateWindow(active);
        active.OpenFolderInNewTab(path, selectPath);
    }

    internal void ActivateWindow()
    {
        if (!exiting && (activeWindow ?? windows.FirstOrDefault()) is { } form)
            ActivateWindow(form);
    }

    internal void ActivateWindow(ExplorerForm form)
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

        // Main windows first, so restoring finds them before the windows detached from them.
        ExplorerForm[] ordered = windows.OrderBy(form => form.MainWindow is not null).ToArray();
        ExplorerSession[] sessions = ordered.Select(form => form.CaptureSession() with
        {
            MainWindow = form.MainWindow is { } main ? Array.IndexOf(ordered, main) : null
        }).ToArray();
        (sessions[0] with { Windows = sessions }).Save(ExplorerSession.StoragePath);
    }

    internal void QueueSessionSave()
    {
        if (restoring || exiting)
            return;

        sessionSaveTimer.Stop();
        sessionSaveTimer.Start();
    }

    // Application.Exit disposes the context when the message loop ends, and Main's using disposes it again.
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            sessionSaveTimer.Dispose();
            updateCheckTimer.Dispose();
            updateCheckLifetime.Cancel();
            updateCheckLifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    internal void SaveLastWindow(ExplorerForm closing)
    {
        // Saved while the window is still whole; the windows detached from it close with it.
        if (windows.All(form => form == closing || form.MainWindow == closing))
            SaveSession();
    }

    // Ends the process now, also while a file operation's thread is still running: the session is saved and
    // TinyExplorer leaves DeskInfo's list first, as on a normal exit.
    internal void ForceExit()
    {
        SaveSession();
        DeskInfoRegistration.Unregister();
        Environment.Exit(0);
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
