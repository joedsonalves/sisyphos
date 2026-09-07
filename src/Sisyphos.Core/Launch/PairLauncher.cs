using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Launch;

/// <summary>Why a chair could not be opened, when it could not.</summary>
public enum LaunchOutcome
{
    Opened,

    /// <summary>The terminal started and no window carrying the title ever appeared.</summary>
    NoWindowAppeared,

    /// <summary>A window with that title was already there. Two chairs with one name is worse than none.</summary>
    TitleAlreadyTaken,

    /// <summary>
    /// Claude Code has not been told it trusts this folder, so the session would open on a picker
    /// instead of a prompt. Nothing was started.
    /// </summary>
    FolderNotTrusted,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Session">The session that was seated, whether or not its window appeared.</param>
/// <param name="Plan">The launcher and command line, kept for the log and for the operator to read.</param>
/// <param name="Window">The window, when there is one.</param>
public sealed record LaunchResult(
    LaunchOutcome Outcome,
    Session Session,
    ChairLaunchPlan Plan,
    ChairWindow? Window)
{
    public bool Opened => Outcome is LaunchOutcome.Opened;

    /// <summary>What Claude Code thought of the folder, when that is why nothing opened.</summary>
    public TrustCheck? Trust { get; init; }

    /// <summary>What to tell the operator, in one line, whatever happened.</summary>
    public string Says => Outcome switch
    {
        LaunchOutcome.Opened => $"{Session.WindowTitle} is on screen.",
        LaunchOutcome.TitleAlreadyTaken =>
            $"A window called \"{Session.WindowTitle}\" is already open. Two chairs with one name would " +
            "leave the courier delivering to whichever it enumerated first.",
        LaunchOutcome.FolderNotTrusted => Trust?.Says ?? "Claude Code does not trust this folder.",
        _ => $"The terminal started and no window called \"{Session.WindowTitle}\" ever appeared. The " +
             $"launcher it was given is at {Plan.LauncherPath}.",
    };
}

/// <summary>
/// Opens and closes the pair's windows, and keeps the host's idea of a chair joined to the desktop's.
/// </summary>
/// <remarks>
/// The order here is the whole point: the session is seated in the host <b>before</b> the window is
/// asked for, because the launcher file is named after the session and the title is derived from
/// it. Doing it the other way round would mean inventing a name for a window and then hoping the
/// host agreed.
///
/// ⚠️ A launch that fails leaves the session seated with no window. That is deliberate — the seat
/// is the record that SISYPHOS tried, and the operator's screen is the only place the reason can
/// be seen. Silently un-seating it would produce a chair that looks untouched after a failure that
/// really happened.
/// </remarks>
public sealed class PairLauncher(
    SisyphosHost host,
    IChairWindows windows,
    ChairLaunchPlanner planner,
    FolderTrust trust)
{
    /// <summary>What Claude Code thinks of the folder both chairs open in.</summary>
    public TrustCheck Trust() => trust.Check(host.Paths.RepositoryRoot);

    /// <summary>How long to wait for a window to appear. Measured at well under a second; this is slack.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan CloseGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Opens the chair's current session, seating the first one if the chair is empty.</summary>
    /// <param name="command">
    /// What to run in the window. Defaults to the real thing; a caller passes something else only
    /// to try the launch itself without spending a session.
    /// </param>
    public LaunchResult Open(
        ChairKind kind,
        IReadOnlyDictionary<string, string> variables,
        string? command = null)
    {
        var chair = host.ChairFor(kind);
        var session = chair.Current ?? host.Seat(kind);

        // ⚠️ Before the launcher file is written and before anything is started. A chair opened in
        // a folder Claude Code has not been told to trust does not open on a prompt — it opens on a
        // picker whose highlighted answer is "No, exit", and the briefing pasted into it presses
        // that. The window appears, so every reading says the launch worked, and the session is
        // gone. Refusing here is the difference between a night that does not start and a night
        // that reports itself started and did nothing.
        var trusted = trust.Check(host.Paths.RepositoryRoot);
        if (!trusted.Trusted)
        {
            return new LaunchResult(
                LaunchOutcome.FolderNotTrusted,
                session,
                planner.Plan(session, new Dictionary<string, string>()),
                null)
            {
                Trust = trusted,
            };
        }

        var plan = planner.Plan(
            session,
            variables,
            command: string.IsNullOrWhiteSpace(command) ? ChairLaunchPlanner.DefaultCommand : command);

        // ⚠️ Checked before starting anything, not after. A second window with the same title makes
        // the courier's job ambiguous, and its way of resolving the ambiguity is to pick the first
        // one it enumerates — which is to say, to deliver the supervisor's verdict to a window
        // nobody is reading.
        if (Exactly(plan.Title).Count > 0)
        {
            return new LaunchResult(LaunchOutcome.TitleAlreadyTaken, session, plan, null);
        }

        plan.Write();

        var window = windows.Open(plan, OpenTimeout);
        if (window is null)
        {
            return new LaunchResult(LaunchOutcome.NoWindowAppeared, session, plan, null);
        }

        host.AttachWindow(kind, window);
        return new LaunchResult(LaunchOutcome.Opened, session, plan, window);
    }

    /// <summary>
    /// Finds the chair's window on screen and takes it back, when this process did not open it.
    /// </summary>
    /// <remarks>
    /// ⚠️ Adopting live state on load is a lesson already paid for in RolloutLoud, where it showed
    /// up four separate times: something enters the tool by a route other than the operator
    /// clicking, nothing selects it, and the next call reports it as missing — which reads as the
    /// work having been lost rather than merely unselected. Here the route is the ordinary one. The
    /// CLI is a different process from the window that is open, and a SISYPHOS restarted after a
    /// crash finds both chairs still on screen, working.
    ///
    /// The window is matched by title, because the title is the identity — the pid is shared with
    /// the operator's own terminals and identifies nothing.
    /// </remarks>
    public ChairWindow? Adopt(ChairKind kind)
    {
        if (host.ChairFor(kind).Current is not { } session)
        {
            return null;
        }

        var window = Exactly(ChairLaunchPlanner.SafeTitle(session.WindowTitle)).FirstOrDefault();
        if (window is not null)
        {
            host.AttachWindow(kind, window);
        }

        return window;
    }

    /// <summary>Closes the chair's window and erases its launcher.</summary>
    /// <remarks>
    /// The launcher goes because it carries the bridge token in clear text on disk. It is erased
    /// after the close rather than before, so that a window which refuses to go still has a file
    /// explaining what it is.
    /// </remarks>
    public bool Close(ChairKind kind)
    {
        var chair = host.ChairFor(kind);
        if (chair.Window is null)
        {
            Adopt(kind);
        }

        if (chair.Window is not { } window)
        {
            return false;
        }

        var closed = windows.Close(window, CloseGrace);
        if (!closed)
        {
            return false;
        }

        host.DetachWindow(kind);

        if (chair.Current is { } session)
        {
            planner.Plan(session, new Dictionary<string, string>()).Erase();
        }

        return true;
    }

    /// <summary>
    /// Windows whose title is the chair's title and nothing more.
    /// </summary>
    /// <remarks>
    /// ⚠️ Measured 06/09/2026, on the first real launch: <c>Find</c> is a substring search, and the
    /// operator had a File Explorer window called "SISYPHOS - Explorador de Ficheiros" open. It
    /// matched. A substring is the right tool for showing the operator what is on screen and the
    /// wrong one for deciding which window is the worker — anything that happens to carry the
    /// chair's name in its title, an editor with the launcher open, a browser tab, becomes a
    /// candidate. Identity is the whole title, exactly.
    /// </remarks>
    private IReadOnlyList<ChairWindow> Exactly(string title) =>
        [.. windows.Find(title).Where(w => string.Equals(w.Title, title, StringComparison.Ordinal))];

    /// <summary>Whether the chair's window is still on screen.</summary>
    /// <remarks>
    /// Cheap enough to ask every second, which is what makes it part of the continuous watch rather
    /// than something the supervisor has to spend a turn finding out.
    /// </remarks>
    public bool IsAlive(ChairKind kind) =>
        host.ChairFor(kind).Window is { } window && windows.IsAlive(window);
}
