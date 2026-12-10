using System.Runtime.InteropServices;

namespace TinyExplorer;

// Typing a name in the list while the Korean IME is in Hangul mode. The IME turns the 'a' key into a 'ㅁ' being
// composed, which no English name starts with, so the list's own search finds nothing. A key that starts a new
// syllable is tried as its letter first: when a row starts with what was typed, that row is selected and the
// composition the key began is dropped, as if typed in English mode. When none does, the IME keeps it, so a
// Korean name ("가" typed as r, k) is still found by the list's own search once the syllable is complete.
//
// The IME (a text service) takes the key before the list sees it: WM_KEYDOWN arrives as VK_PROCESSKEY, and
// ImmGetVirtualKey does not tell the key either, but the scan code in lParam does. The composition the key
// begins follows the key down (WM_IME_STARTCOMPOSITION, WM_IME_COMPOSITION), so it is cancelled when it comes.
internal sealed class HangulTypeAhead : NativeWindow
{
    // Keys typed closer together than this extend the name; a longer pause starts a new one.
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    private const int KeyDownMessage = 0x0100; // WM_KEYDOWN
    private const int StartCompositionMessage = 0x010D; // WM_IME_STARTCOMPOSITION
    private const int EndCompositionMessage = 0x010E; // WM_IME_ENDCOMPOSITION
    private const int CompositionMessage = 0x010F; // WM_IME_COMPOSITION
    private const int ProcessKey = 0xE5; // VK_PROCESSKEY

    private readonly ListView list;
    private string typed = "";
    private long lastKey;
    private bool composing;
    private bool cancelComposition;

    internal HangulTypeAhead(ListView list)
    {
        this.list = list;
        list.HandleCreated += (_, _) => Attach();
        if (list.IsHandleCreated)
            Attach();
    }

    private void Attach()
    {
        if (Handle != list.Handle)
        {
            if (Handle != 0)
                ReleaseHandle();
            AssignHandle(list.Handle);
        }
        composing = cancelComposition = false;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case KeyDownMessage when (int)m.WParam == ProcessKey:
                OnProcessKey((int)((m.LParam >> 16) & 0xFF));
                break;
            case StartCompositionMessage:
                composing = true;
                if (cancelComposition)
                    return; // no composition window for a key taken as a letter
                break;
            case CompositionMessage when cancelComposition:
                cancelComposition = false;
                CancelComposition();
                return;
            case EndCompositionMessage:
                composing = cancelComposition = false;
                break;
        }
        base.WndProc(ref m);
    }

    private void OnProcessKey(int scanCode)
    {
        cancelComposition = false;
        if ((Control.ModifierKeys & (Keys.Control | Keys.Alt)) != 0 || list.Items.Count == 0 || list.LabelEdit && IsEditing())
            return;

        var key = (Keys)MapVirtualKey((uint)scanCode, 1 /* MAPVK_VSC_TO_VK */);
        char letter;
        if (key is >= Keys.A and <= Keys.Z)
            letter = (char)('a' + (key - Keys.A));
        else if (key is >= Keys.D0 and <= Keys.D9)
            letter = (char)('0' + (key - Keys.D0));
        else
            return;

        long now = Environment.TickCount64;
        bool continuing = typed.Length > 0 && now - lastKey <= Pause.TotalMilliseconds;
        // With a syllable already being composed the key adds to it (가 → 각): Korean is being typed.
        if (!continuing && composing)
        {
            typed = "";
            return;
        }

        string name = continuing ? typed + letter : letter.ToString();
        ListViewItem? match = Find(name);
        if (match is null && !continuing)
        {
            typed = "";
            return;
        }

        typed = name;
        lastKey = now;
        cancelComposition = true;
        if (match is not null)
        {
            list.SelectedIndices.Clear();
            match.Selected = true;
            match.Focused = true;
            match.EnsureVisible();
        }
    }

    private bool IsEditing() => SendMessage(list.Handle, 0x1018 /* LVM_GETEDITCONTROL */, 0, 0) != 0;

    // As the list's own search: one letter (or the same letter again) moves to the next row starting with it,
    // after the selected one; a longer name looks from the focused row on, so it stays while it still matches.
    private ListViewItem? Find(string name)
    {
        bool sameLetter = name.All(character => character == name[0]);
        string prefix = sameLetter ? name[..1] : name;
        int count = list.Items.Count;
        // A focused row that is not selected (a fresh list focuses its first row) is a place to look, not to leave.
        ListViewItem? focusedItem = list.FocusedItem;
        int focused = focusedItem?.Index ?? 0;
        int start = sameLetter && focusedItem is { Selected: true } ? focused + 1 : focused;
        for (int offset = 0; offset < count; offset++)
        {
            ListViewItem item = list.Items[(start + offset) % count];
            if (item.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return item;
        }
        return null;
    }

    private void CancelComposition()
    {
        nint context = ImmGetContext(Handle);
        if (context == 0)
            return;
        try
        {
            ImmNotifyIME(context, 0x15 /* NI_COMPOSITIONSTR */, 0x4 /* CPS_CANCEL */, 0);
        }
        finally
        {
            ImmReleaseContext(Handle, context);
        }
    }

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW", ExactSpelling = true)]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("imm32.dll", ExactSpelling = true)]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint window, nint context);

    [DllImport("imm32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmNotifyIME(nint context, int action, int index, int value);
}
