namespace Sisyphos.Core.Pair;

/// <summary>
/// A seat at the pair, and the succession of sessions that have filled it.
/// </summary>
/// <remarks>
/// ⚠️ Every member here is read and written under <see cref="SisyphosHost"/>'s lock, and this type
/// takes none of its own. That is deliberate: the invariants that matter — a turn never closing
/// twice, a chair never rotating while the other rotates — span both chairs at once, so a lock
/// per chair would be two locks that cannot see the invariant they are supposed to hold. Nothing
/// outside the host may mutate a chair.
/// </remarks>
public sealed class Chair(ChairKind kind)
{
    private readonly List<Session> _retired = [];

    public ChairKind Kind { get; } = kind;

    /// <summary>The session holding the seat right now, or null before the first launch.</summary>
    public Session? Current { get; internal set; }

    /// <summary>The turn this chair has open, or null when it is not this chair's move.</summary>
    public Turn? OpenTurn { get; internal set; }

    /// <summary>The window this chair is on screen as, or null before it is opened.</summary>
    /// <remarks>
    /// On the chair rather than on the session because the window outlives neither and both: a
    /// rotation replaces the session behind the same seat, and whether it also replaces the window
    /// is a question the launcher answers, not this type. Keeping it here means the courier always
    /// has one place to ask "where do I deliver to the worker".
    /// </remarks>
    public Launch.ChairWindow? Window { get; internal set; }

    /// <summary>
    /// The model this chair is running, as far as SISYPHOS knows.
    /// </summary>
    /// <remarks>
    /// ⚠️ "As far as SISYPHOS knows" is the honest phrasing and it is deliberate. The model is
    /// changed by typing <c>/model</c> into the chair's window, and the operator can type there
    /// too. So this is the last value the tool <b>asked for</b>, not a reading — and anything shown
    /// to the operator has to say which of the two it is, or the display becomes a confident lie
    /// the first time somebody switches by hand.
    /// </remarks>
    public string? Model { get; internal set; }

    /// <summary>
    /// The effort this chair was last asked to run at: a level, <c>auto</c> for Claude Code's own, or
    /// null when this process never asked — after a restart, say.
    /// </summary>
    /// <remarks>The same honesty as <see cref="Model"/>: what the tool asked for, not a reading.</remarks>
    public string? Effort { get; internal set; }

    /// <summary>Sessions that have already handed off, oldest first.</summary>
    public IReadOnlyList<Session> Retired => _retired;

    /// <summary>How many sessions have sat here, including the live one.</summary>
    public int SessionsSeated => _retired.Count + (Current is null ? 0 : 1);

    internal void Retire(Session session, DateTimeOffset when) =>
        _retired.Add(session with { State = SessionState.Retired, RetiredAt = when });
}
