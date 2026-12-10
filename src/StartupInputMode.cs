using System.Runtime.InteropServices;

namespace TinyExplorer;

internal readonly record struct StartupInputMode(bool IsOpen, uint Conversion)
{
    private const int Korean = 0x12;
    private const int English = 0x09;
    private const uint ImeControl = 0x0283;
    private const uint GetConversionMode = 0x0001;
    private const uint GetOpenStatus = 0x0005;
    private const uint AbortIfHung = 0x0002;

    internal static StartupInputMode? Capture()
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return null;

        uint thread = GetWindowThreadProcessId(foreground, 0);
        if (thread == 0)
            return null;

        int language = GetPrimaryLanguage(thread);
        if (language == English)
            return new StartupInputMode(false, 0);
        if (language != Korean)
            return null;

        // The foreground thread's IME window can report its mode before TinyExplorer has focus.
        nint ime = ImmGetDefaultIMEWnd(foreground);
        if (ime == 0 ||
            SendMessageTimeout(ime, ImeControl, GetOpenStatus, 0, AbortIfHung, 100, out nuint open) == 0)
            return null;
        if (open == 0)
            return new StartupInputMode(false, 0);
        if (SendMessageTimeout(ime, ImeControl, GetConversionMode, 0, AbortIfHung, 100, out nuint conversion) == 0)
            return null;

        return new StartupInputMode(true, (uint)conversion);
    }

    internal void Apply(nint fallbackWindow)
    {
        if (GetPrimaryLanguage(0) != Korean)
            return;

        nint window = GetFocus();
        nint context = window == 0 ? 0 : ImmGetContext(window);
        if (context == 0)
        {
            window = fallbackWindow;
            context = ImmGetContext(window);
        }
        if (context == 0)
            return;

        try
        {
            if (ImmGetOpenStatus(context) != IsOpen)
                ImmSetOpenStatus(context, IsOpen);
            // The other program's mode, but always half-width (see HalfWidthInput).
            uint wanted = Conversion & ~HalfWidthInput.FullShape;
            if (ImmGetConversionStatus(context, out uint conversion, out uint sentence) && conversion != wanted)
                ImmSetConversionStatus(context, wanted, sentence);
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    private static int GetPrimaryLanguage(uint thread) => (int)((nuint)GetKeyboardLayout(thread) & 0x03ff);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetFocus();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint command, nint parameter,
        uint flags, uint timeout, out nuint result);

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern nint ImmGetDefaultIMEWnd(nint window);

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint window, nint context);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmGetOpenStatus(nint context);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetOpenStatus(nint context, [MarshalAs(UnmanagedType.Bool)] bool isOpen);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmGetConversionStatus(nint context, out uint conversion, out uint sentence);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetConversionStatus(nint context, uint conversion, uint sentence);
}
