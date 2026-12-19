using System.Runtime.InteropServices;

namespace TinyExplorer;

// The "기본" theme follows DeskInfo's "다크 테마" setting through the window messages DeskInfo registers: asked with
// GetCurrentTheme (wParam: the window to answer), it posts SetCurrentTheme to that window, and it broadcasts
// SetCurrentTheme whenever the setting changes. wParam of SetCurrentTheme is 1 for dark, 0 for light; lParam is
// DeskInfo's window.
internal static class DeskInfoTheme
{
    internal static readonly uint GetCurrentTheme = RegisterWindowMessage("sysnet.DeskInfo.GetCurrentTheme");
    internal static readonly uint SetCurrentTheme = RegisterWindowMessage("sysnet.DeskInfo.SetCurrentTheme");

    internal static bool IsSetCurrentTheme(in Message message) => SetCurrentTheme != 0 && (uint)message.Msg == SetCurrentTheme;

    // Lets DeskInfo's answer through when TinyExplorer runs with higher rights than DeskInfo.
    internal static void Accept(nint window)
    {
        if (SetCurrentTheme != 0)
            ChangeWindowMessageFilterEx(window, SetCurrentTheme, 1 /* MSGFLT_ALLOW */, 0);
    }

    // Posted, so a hung window never holds up the asking one; nothing answers when DeskInfo is not running.
    internal static void Request(nint answerTo)
    {
        if (GetCurrentTheme != 0 && answerTo != 0)
            PostMessage(0xFFFF /* HWND_BROADCAST */, GetCurrentTheme, answerTo, 0);
    }

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint filterStatus);
}
