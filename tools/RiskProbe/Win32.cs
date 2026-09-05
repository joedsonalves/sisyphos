using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Sisyphos.RiskProbe;

// Everything I need to talk to a window I did not create the UI for. Kept in one file so the probe
// stays a probe: if the findings hold, this is the seed of Sisyphos.Windows and it moves there.
internal static class Win32
{
    public const uint WM_CLOSE = 0x0010;

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, nint param);

    public delegate bool EnumWindowsProc(nint hwnd, nint param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(nint hwnd, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassNameW(nint hwnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    public static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL, wParamH;
    }

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_MENU = 0x12;

    public sealed record Found(nint Hwnd, uint Pid, string Title, string ClassName);

    /// <summary>Every visible top-level window whose title contains <paramref name="needle"/>.</summary>
    public static List<Found> FindWindows(string needle)
    {
        var hits = new List<Found>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var title = new StringBuilder(512);
            GetWindowTextW(hwnd, title, title.Capacity);
            var text = title.ToString();
            if (text.Length == 0 || !text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var cls = new StringBuilder(256);
            GetClassNameW(hwnd, cls, cls.Capacity);
            GetWindowThreadProcessId(hwnd, out var pid);
            hits.Add(new Found(hwnd, pid, text, cls.ToString()));
            return true;
        }, 0);

        return hits;
    }

    public static Found? WaitForWindow(string needle, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var hits = FindWindows(needle);
            if (hits.Count > 0)
            {
                return hits[0];
            }

            Thread.Sleep(150);
        }

        return null;
    }

    /// <summary>
    /// SetForegroundWindow refuses callers that are not already in the foreground, and returning
    /// false is the only thing it does about it. The two workarounds that actually shift focus are
    /// a synthetic ALT tap (which releases the foreground lock) and attaching to the target's input
    /// queue. I do both, then verify by reading the foreground window back — a call that "succeeded"
    /// and did not move focus is exactly the failure this probe exists to find.
    /// </summary>
    public static bool ForceForeground(nint hwnd)
    {
        if (GetForegroundWindow() == hwnd)
        {
            return true;
        }

        TapAlt();
        SetForegroundWindow(hwnd);

        if (GetForegroundWindow() != hwnd)
        {
            var mine = GetCurrentThreadId();
            var theirs = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            AttachThreadInput(mine, theirs, true);
            SetForegroundWindow(hwnd);
            AttachThreadInput(mine, theirs, false);
        }

        Thread.Sleep(120);
        return GetForegroundWindow() == hwnd;
    }

    private static void TapAlt()
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki = new KEYBDINPUT { wVk = VK_MENU };
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki = new KEYBDINPUT { wVk = VK_MENU, dwFlags = KEYEVENTF_KEYUP };
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Types text as Unicode scan codes, then Enter. Unicode avoids every layout question.</summary>
    public static uint TypeInto(string text, bool pressEnter)
    {
        var list = new List<INPUT>();
        foreach (var ch in text)
        {
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } },
            });
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP },
                },
            });
        }

        if (pressEnter)
        {
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN } },
            });
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN, dwFlags = KEYEVENTF_KEYUP } },
            });
        }

        var array = list.ToArray();
        return SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
    }

    public static string DescribeProcess(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return $"{p.ProcessName} (pid {pid})";
        }
        catch
        {
            return $"<gone> (pid {pid})";
        }
    }
}
