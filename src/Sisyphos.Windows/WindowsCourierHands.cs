using System.Runtime.InteropServices;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;

namespace Sisyphos.Windows;

/// <summary>
/// Types into a window this process does not own, through the clipboard.
/// </summary>
/// <remarks>
/// ⚠️ <b>Through the clipboard, and that is the load-bearing decision here.</b> The obvious way is
/// SendInput, one Unicode scan code per character, which the probe measured working. It cannot
/// carry a message: a newline typed into Claude Code <b>submits the prompt</b>, so a two-paragraph
/// mission would arrive as two prompts, the second one starting mid-sentence with the first half
/// already being worked on. The alternatives were to strip the newlines — which is editing, and
/// SISYPHOS is a postman — or to paste.
///
/// ⚠️ Pasting costs the operator's clipboard, so it is saved and put back. That restore is
/// best-effort: the clipboard is a single global thing, and if the operator copies something
/// during the half second the paste takes, the restore loses their copy instead. Small, real, and
/// written down rather than pretended away.
///
/// ⚠️ And none of this works from a process that is not elevated when the target is. UIPI drops
/// the input silently — no error, no exception, nothing typed. The launch warns about it before
/// the windows exist, which is the only moment the warning is any use.
/// </remarks>
public sealed partial class WindowsCourierHands : ICourierHands
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_V = 0x56;

    public TimeSpan SinceHumanInput()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info))
        {
            // Unreadable reads as "the operator is right here", which holds the letter back rather
            // than letting it in. The brake failing closed costs a delay; failing open costs the
            // operator's keystrokes.
            return TimeSpan.Zero;
        }

        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    /// <summary>
    /// Brings a window to the front, and then checks that it actually came.
    /// </summary>
    /// <remarks>
    /// <c>SetForegroundWindow</c> refuses callers that are not already in the foreground, and
    /// returning false is the whole of what it does about it. The two things that do move the
    /// foreground are a synthetic ALT tap, which releases the foreground lock, and attaching to the
    /// target's input queue. Both are done, and then the foreground window is read back — a call
    /// that "succeeded" without moving focus would send the next mission to whatever the operator
    /// was looking at.
    /// </remarks>
    public bool Focus(ChairWindow window)
    {
        if (GetForegroundWindow() == window.Handle)
        {
            return true;
        }

        TapAlt();
        SetForegroundWindow(window.Handle);

        if (GetForegroundWindow() != window.Handle)
        {
            var mine = GetCurrentThreadId();
            var theirs = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            AttachThreadInput(mine, theirs, true);
            SetForegroundWindow(window.Handle);
            AttachThreadInput(mine, theirs, false);
        }

        Thread.Sleep(120);
        return GetForegroundWindow() == window.Handle;
    }

    public bool Send(ChairWindow window, string text)
    {
        var saved = ReadClipboard();

        if (!WriteClipboard(text))
        {
            return false;
        }

        try
        {
            Press(VK_CONTROL, VK_V);

            // ⚠️ The pause is proportional to the paste, and 120ms flat was not enough.
            // Measured 07/09/2026: a successor briefing of several kilobytes went into the box of a
            // freshly opened chair and the Enter after it was swallowed, because the app was still
            // ingesting the paste — and still starting up, since a rotation's window is seconds old.
            // The text sat in the prompt, unsent, while the courier reported it delivered.
            Thread.Sleep(Settle(text));
            Press(VK_RETURN);
            Thread.Sleep(60);
            return true;
        }
        finally
        {
            if (saved is not null)
            {
                WriteClipboard(saved);
            }
        }
    }

    /// <summary>Presses Enter on whatever is already in the box.</summary>
    public bool Submit(ChairWindow window)
    {
        if (!Focus(window))
        {
            return false;
        }

        Press(VK_RETURN);
        Thread.Sleep(60);
        return true;
    }

    /// <summary>How long to let a paste settle before submitting it.</summary>
    private static int Settle(string text) => Math.Clamp(text.Length / 4, 300, 4000);

    private static void Press(params ushort[] keys)
    {
        var inputs = new INPUT[keys.Length * 2];
        for (var i = 0; i < keys.Length; i++)
        {
            inputs[i] = Key(keys[i], false);
        }

        // Released in reverse, so Ctrl outlives V. Releasing in order lifts the modifier first and
        // the keystroke arrives as a bare V — which types a letter into the prompt instead of
        // pasting into it.
        for (var i = 0; i < keys.Length; i++)
        {
            inputs[keys.Length + i] = Key(keys[keys.Length - 1 - i], true);
        }

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort code, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = code, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };

    private static void TapAlt()
    {
        SendInput(2, [Key(VK_MENU, false), Key(VK_MENU, true)], Marshal.SizeOf<INPUT>());
    }

    private static string? ReadClipboard()
    {
        if (!OpenClipboard(0))
        {
            return null;
        }

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == 0)
            {
                return null;
            }

            var pointer = GlobalLock(handle);
            if (pointer == 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static bool WriteClipboard(string text)
    {
        if (!OpenClipboard(0))
        {
            return false;
        }

        try
        {
            EmptyClipboard();

            var bytes = (nuint)((text.Length + 1) * 2);
            var memory = GlobalAlloc(GMEM_MOVEABLE, bytes);
            if (memory == 0)
            {
                return false;
            }

            var pointer = GlobalLock(memory);
            if (pointer == 0)
            {
                GlobalFree(memory);
                return false;
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, pointer, text.Length);
                Marshal.WriteInt16(pointer, text.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(memory);
            }

            // Ownership passes to the clipboard on success; freeing it here would hand the paste a
            // dangling block.
            if (SetClipboardData(CF_UNICODETEXT, memory) == 0)
            {
                GlobalFree(memory);
                return false;
            }

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LASTINPUTINFO info);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, INPUT[] inputs, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);
}
