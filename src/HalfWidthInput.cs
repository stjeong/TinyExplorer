using System.Runtime.InteropServices;

namespace TinyExplorer;

// Whatever takes the input focus in TinyExplorer (a text box, the lists, a dialog, a rename box) gets the IME in
// half-width mode: full-width (전각) letters and digits match no file name and break paths.
internal sealed class HalfWidthInput : IDisposable
{
    private const uint ObjectFocusEvent = 0x8005; // EVENT_OBJECT_FOCUS
    private const uint OutOfContext = 0x0000; // WINEVENT_OUTOFCONTEXT: called on this thread's message loop
    internal const uint FullShape = 0x0008; // IME_CMODE_FULLSHAPE

    // Kept in a field: the hook calls it for as long as it is installed.
    private readonly WinEventProc callback;
    private nint hook;

    internal HalfWidthInput()
    {
        callback = OnFocus;
        hook = SetWinEventHook(ObjectFocusEvent, ObjectFocusEvent, 0, callback,
            (uint)Environment.ProcessId, GetCurrentThreadId(), OutOfContext);
    }

    private static void OnFocus(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window != 0)
            MakeHalfWidth(window);
    }

    internal static void MakeHalfWidth(nint window)
    {
        nint context = ImmGetContext(window);
        if (context == 0)
            return;
        try
        {
            if (ImmGetConversionStatus(context, out uint conversion, out uint sentence) && (conversion & FullShape) != 0)
                ImmSetConversionStatus(context, conversion & ~FullShape, sentence);
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    public void Dispose()
    {
        if (hook != 0)
        {
            UnhookWinEvent(hook);
            hook = 0;
        }
    }

    private delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint window, nint context);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmGetConversionStatus(nint context, out uint conversion, out uint sentence);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetConversionStatus(nint context, uint conversion, uint sentence);
}
