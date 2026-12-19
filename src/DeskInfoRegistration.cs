using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TinyExplorer;

// Lists this process in DeskInfo while it runs. DeskInfo's window is the one that answered the theme question
// (WM_USER_SET_CURRENT_THEME carries its HWND in lParam); the commands go to it as WM_COPYDATA:
// CMD_ADD_PROGRAM with { "name", "pid" } and CMD_DEL_PROGRAM with { "pid" }, as UTF-8 JSON.
// Used on the UI thread.
internal static class DeskInfoRegistration
{
    private const int CmdAddProgram = 1; // DeskInfo's CMD_ADD_PROGRAM
    private const int CmdDelProgram = 2; // DeskInfo's CMD_DEL_PROGRAM
    private const string ProgramName = "TinyExplorer";

    // The DeskInfo window last heard from, and the one this process is listed in.
    private static nint deskInfoWindow;
    private static nint registeredWith;

    // Every theme message names DeskInfo's window. A new window, as after DeskInfo restarted, gets the
    // process listed again.
    internal static void OnDeskInfoWindow(nint window)
    {
        if (window == 0)
            return;
        deskInfoWindow = window;
        if (registeredWith != window && Send(window, CmdAddProgram, new { name = ProgramName, pid = Environment.ProcessId }))
            registeredWith = window;
    }

    internal static void Unregister()
    {
        if (registeredWith == 0 || registeredWith != deskInfoWindow)
            return;
        Send(registeredWith, CmdDelProgram, new { pid = Environment.ProcessId });
        registeredWith = 0;
    }

    // True when DeskInfo took the command. A DeskInfo that does not answer within two seconds is given up on,
    // so it cannot hold up TinyExplorer.
    private static bool Send(nint window, int command, object data)
    {
        if (!IsWindow(window))
            return false;
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data);
        nint buffer = Marshal.AllocHGlobal(json.Length);
        try
        {
            Marshal.Copy(json, 0, buffer, json.Length);
            var copy = new CopyData { Data = command, Size = json.Length, Pointer = buffer };
            nint sent = SendMessageTimeout(window, 0x004A /* WM_COPYDATA */, 0, ref copy,
                0x0002 /* SMTO_ABORTIFHUNG */, 2000, out nint result);
            return sent != 0 && result != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData // COPYDATASTRUCT
    {
        public nint Data;
        public int Size;
        public nint Pointer;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, ref CopyData lParam,
        uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
}
