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

    /// <summary>Sessions that have already handed off, oldest first.</summary>
    public IReadOnlyList<Session> Retired => _retired;

    /// <summary>How many sessions have sat here, including the live one.</summary>
    public int SessionsSeated => _retired.Count + (Current is null ? 0 : 1);

    internal void Retire(Session session, DateTimeOffset when) =>
        _retired.Add(session with { State = SessionState.Retired, RetiredAt = when });
}
