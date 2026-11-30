using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TinyExplorer;

internal sealed class ExplorerHotKey : NativeWindow, IDisposable
{
    private const int HotKeyId = 1;
    private const int WmHotKey = 0x0312;
    private const uint Alt = 0x0001, Control = 0x0002, Shift = 0x0004, NoRepeat = 0x4000;
    private static readonly IntPtr MessageOnlyWindow = new(-3);
    private readonly Action activate;
    private readonly bool registered;

    internal ExplorerHotKey(Action activate)
    {
        this.activate = activate;
        CreateHandle(new CreateParams { Parent = MessageOnlyWindow });
        registered = RegisterHotKey(Handle, HotKeyId, Control | Shift | Alt | NoRepeat, (uint)Keys.E);
        if (!registered)
            Debug.WriteLine($"TinyExplorer hotkey registration failed: {Marshal.GetLastWin32Error()}");
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotKey && message.WParam == HotKeyId)
        {
            activate();
            return;
        }

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero)
            return;

        if (registered)
            UnregisterHotKey(Handle, HotKeyId);
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
