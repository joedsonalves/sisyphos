using System.Runtime.InteropServices;
using System.Text;

namespace Sisyphos.Windows;

/// <summary>
/// The calls needed to talk to a window this process did not draw.
/// </summary>
/// <remarks>
/// Grown from <c>tools/RiskProbe</c>, which is where every shape in here was measured on
/// 05/09/2026 rather than guessed. The probe stays in the repository and stays runnable: when one
/// of these stops behaving, the question is always "does the probe still pass", and it can be
/// answered in a minute instead of by reasoning about it.
/// </remarks>
public static partial class Win32
{
    public const uint WM_CLOSE = 0x0010;

    public delegate bool EnumWindowsProc(nint hwnd, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumWindows(EnumWindowsProc callback, nint param);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetWindowTextW(nint hwnd, [Out] char[] text, int count);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetClassNameW(nint hwnd, [Out] char[] text, int count);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    public delegate bool EnumChildWindowsProc(nint hwnd, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumChildWindows(nint parent, EnumChildWindowsProc callback, nint param);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint hwnd, out RECT rect);

    /// <summary>Reads a window's title, or an empty string when it has none.</summary>
    public static string TitleOf(nint hwnd)
    {
        var buffer = new char[512];
        var written = GetWindowTextW(hwnd, buffer, buffer.Length);
        return written <= 0 ? string.Empty : new string(buffer, 0, written);
    }

    public static string ClassOf(nint hwnd)
    {
        var buffer = new char[256];
        var written = GetClassNameW(hwnd, buffer, buffer.Length);
        return written <= 0 ? string.Empty : new string(buffer, 0, written);
    }

    /// <summary>Every visible top-level window, as a list, so the callback cannot outlive the call.</summary>
    /// <remarks>
    /// ⚠️ The delegate is held in a local for the duration of <c>EnumWindows</c>. Passing a lambda
    /// straight into a P/Invoke leaves nothing rooting it, and a collection during enumeration
    /// takes the process down with a callback into freed memory — rarely, and only under load,
    /// which is the worst way for it to happen.
    /// </remarks>
    public static List<nint> VisibleWindows()
    {
        var found = new List<nint>();
        EnumWindowsProc callback = (hwnd, _) =>
        {
            if (IsWindowVisible(hwnd))
            {
                found.Add(hwnd);
            }

            return true;
        };

        EnumWindows(callback, 0);
        GC.KeepAlive(callback);
        return found;
    }
}
