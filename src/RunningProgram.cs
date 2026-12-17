using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// Brings a program that is already running to the front instead of starting it again.
internal static class RunningProgram
{
    // The name is the program file's, without ".exe". False when it is not running on this desktop or has no
    // window yet. With several windows the one used last comes forward.
    internal static bool BringToFront(string name)
    {
        var ids = new HashSet<uint>();
        using (var current = Process.GetCurrentProcess())
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.SessionId == current.SessionId)
                        ids.Add((uint)process.Id);
                }
            }
        }
        if (ids.Count == 0)
            return false;

        nint window = 0;
        // Windows are listed from the front to the back, minimized ones last.
        EnumWindows((candidate, _) =>
        {
            GetWindowThreadProcessId(candidate, out uint id);
            if (!ids.Contains(id) || !IsWindowVisible(candidate) || GetWindow(candidate, 4 /* GW_OWNER */) != 0 ||
                GetWindowTextLength(candidate) == 0)
                return true;
            window = candidate;
            return false;
        }, 0);
        if (window == 0)
            return false;

        if (IsIconic(window))
            ShowWindowAsync(window, 9 /* SW_RESTORE */);
        // A dialog open over the window takes the focus.
        SetForegroundWindow(GetLastActivePopup(window));
        return true;
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint relation);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", ExactSpelling = true)]
    private static extern int GetWindowTextLength(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetLastActivePopup(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
