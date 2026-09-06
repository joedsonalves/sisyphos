namespace Sisyphos.Core.Launch;

/// <summary>
/// A chair's window, which is the only thing that identifies a chair on this machine.
/// </summary>
/// <remarks>
/// ⚠️ The window, not the process, and this was measured rather than assumed. <c>wt.exe -w new</c>
/// hands the window to a <c>WindowsTerminal.exe</c> that was usually already running — the
/// operator's own — and then exits with code 0 in under a second. Two chairs opened this way share
/// <b>one</b> owning pid, along with every terminal tab the operator had open.
///
/// So: the handle SISYPHOS keeps is the <see cref="Handle"/>, closing is a <c>WM_CLOSE</c> to it,
/// and <see cref="Pid"/> is here for the log and for reading elevation — never to kill by. Killing
/// by pid would close the operator's windows along with the pair's.
///
/// The <c>nint</c> is an opaque number as far as Core is concerned: no P/Invoke, no UI reference,
/// nothing here knows what a window is. Only <c>Sisyphos.Windows</c> does.
/// </remarks>
public sealed record ChairWindow(nint Handle, uint Pid, string Title, string ClassName)
{
    public override string ToString() => $"{Title} [hwnd 0x{Handle:X}, pid {Pid}, {ClassName}]";
}

/// <summary>The seam between Core and the only operating system this runs on.</summary>
/// <remarks>
/// An interface not for portability — SISYPHOS is Windows-only and says so — but because Core has
/// to run in a suite with no display. Everything below this line needs a desktop; everything above
/// it is tested without one.
/// </remarks>
public interface IChairWindows
{
    /// <summary>
    /// Starts the terminal and waits for the window carrying the plan's title to appear.
    /// </summary>
    /// <returns>The window, or null if none showed up before the timeout.</returns>
    ChairWindow? Open(ChairLaunchPlan plan, TimeSpan timeout);

    /// <summary>Every visible top-level window whose title contains <paramref name="needle"/>.</summary>
    IReadOnlyList<ChairWindow> Find(string needle);

    bool IsAlive(ChairWindow window);

    /// <summary>Closes the window, never the process. The process belongs to the operator too.</summary>
    bool Close(ChairWindow window, TimeSpan grace);
}

/// <summary>Whether this process, or another, is running elevated.</summary>
/// <remarks>
/// ⚠️ SISYPHOS does not work around UAC, and that is a decision rather than a limitation. It is the
/// broker: the operator elevates it once, and every child inherits the token with no second prompt.
///
/// It matters here because of UIPI. A process that is not elevated cannot send input to an elevated
/// window — so a non-elevated SISYPHOS opens the pair perfectly, and then discovers it cannot say
/// anything to either of them. The check exists so that discovery happens before the windows open,
/// not after.
/// </remarks>
public interface IElevationService
{
    bool IsElevated { get; }

    /// <summary>Elevation of another process, or null when it cannot be read.</summary>
    bool? IsElevatedProcess(uint pid);
}
