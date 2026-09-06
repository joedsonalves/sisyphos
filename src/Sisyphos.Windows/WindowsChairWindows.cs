using System.Diagnostics;

using Sisyphos.Core.Launch;

namespace Sisyphos.Windows;

/// <summary>
/// Opens, finds and closes chair windows through Windows Terminal.
/// </summary>
/// <remarks>
/// ⚠️ The three facts this class is built around were measured by <c>tools/RiskProbe</c> on
/// 05/09/2026, and each of them contradicts the obvious implementation:
///
/// <list type="number">
/// <item><b>The window is not the process started.</b> <c>wt.exe</c> hands the window to a
/// <c>WindowsTerminal.exe</c> that is usually already running and exits, successfully, in under a
/// second. Two chairs opened this way share one owning pid — with each other, and with every tab
/// the operator had open. So the process handle is thrown away and the window handle is kept.</item>
///
/// <item><b>Closing is <c>WM_CLOSE</c> to the window.</b> Killing the process would close the
/// operator's terminals. The transcript survives the close, which the probe also checked, so
/// nothing is lost by going through the window.</item>
///
/// <item><b>The environment cannot ride on the launch.</b> The shell inherits the terminal
/// process's environment, not this one's, which is why the whole launch goes through a generated
/// <c>.cmd</c> — see <see cref="ChairLaunchPlanner"/>.</item>
/// </list>
/// </remarks>
public sealed class WindowsChairWindows : IChairWindows
{
    /// <summary>How often to look for the window while waiting for it.</summary>
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(150);

    public ChairWindow? Open(ChairLaunchPlan plan, TimeSpan timeout)
    {
        // ⚠️ Arguments, not ArgumentList. ArgumentList escapes for the C runtime, cmd.exe has no
        // backslash escape, and the two disagree only when a path contains a space.
        using var started = Process.Start(new ProcessStartInfo
        {
            FileName = "wt.exe",
            Arguments = plan.TerminalArguments,
            WorkingDirectory = plan.WorkingDirectory,
            UseShellExecute = false,
        });

        // Deliberately not awaited, not stored, and not checked for an exit code. It exits 0 almost
        // immediately whether or not a window ever appears; the only honest confirmation is the
        // window itself.
        return WaitFor(plan.Title, timeout);
    }

    public IReadOnlyList<ChairWindow> Find(string needle) =>
        [.. Win32.VisibleWindows()
            .Select(Describe)
            .Where(w => w is not null && w.Title.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Select(w => w!)];

    public bool IsAlive(ChairWindow window) => Win32.IsWindow(window.Handle);

    public bool Close(ChairWindow window, TimeSpan grace)
    {
        Win32.PostMessageW(window.Handle, Win32.WM_CLOSE, 0, 0);

        var deadline = DateTime.UtcNow + grace;
        while (DateTime.UtcNow < deadline)
        {
            if (!Win32.IsWindow(window.Handle))
            {
                return true;
            }

            Thread.Sleep(Poll);
        }

        return !Win32.IsWindow(window.Handle);
    }

    private ChairWindow? WaitFor(string title, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Find(title).FirstOrDefault() is { } window)
            {
                return window;
            }

            Thread.Sleep(Poll);
        }

        return null;
    }

    private static ChairWindow? Describe(nint hwnd)
    {
        var title = Win32.TitleOf(hwnd);
        if (title.Length == 0)
        {
            return null;
        }

        Win32.GetWindowThreadProcessId(hwnd, out var pid);
        return new ChairWindow(hwnd, pid, title, Win32.ClassOf(hwnd));
    }
}
