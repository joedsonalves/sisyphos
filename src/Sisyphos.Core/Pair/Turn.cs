namespace Sisyphos.Core.Pair;

/// <summary>Open, or closed. There is no third state, and no way back from the second.</summary>
public enum TurnState
{
    Open,
    Closed,
}

/// <summary>
/// One chair's move inside a cycle.
/// </summary>
/// <remarks>
/// ⚠️ Mutated only by <see cref="SisyphosHost"/>, under its lock. A turn closing twice is one of
/// the two invariants the whole host exists to hold, and it is held by the host checking
/// <see cref="State"/> inside the lock — not by anything on this type.
///
/// There is no verdict field here on purpose. Nothing in this skeleton can mark a turn accepted,
/// because acceptance is a machine reading plus a supervisor's judgement, and the only path to it
/// will be <c>PairEngine.CloseTurnAsync</c>. A property that could hold "accepted" would be a
/// property some caller eventually sets without a gate having run.
/// </remarks>
public sealed class Turn
{
    internal Turn(
        string id,
        ChairKind chair,
        int cycleNumber,
        string sessionId,
        DateTimeOffset openedAt,
        string? openedAtCommit = null)
    {
        Id = id;
        Chair = chair;
        CycleNumber = cycleNumber;
        SessionId = sessionId;
        OpenedAt = openedAt;
        OpenedAtCommit = openedAtCommit;
    }

    public string Id { get; }

    public ChairKind Chair { get; }

    /// <summary>The cycle this turn belongs to. A cycle is a worker turn and a supervisor turn.</summary>
    public int CycleNumber { get; }

    /// <summary>
    /// The session that held the chair when the turn opened.
    /// </summary>
    /// <remarks>
    /// Recorded separately from <see cref="ClosedBySessionId"/> because the two differ whenever a
    /// chair hits its ceiling mid-turn: the successor inherits the open move along with the seat,
    /// and closes a turn it did not open. Keeping both ends is what lets the journal say which
    /// session actually did the work.
    /// </remarks>
    public string SessionId { get; }

    /// <summary>The session holding the chair when the turn closed. Null while it is open.</summary>
    public string? ClosedBySessionId { get; internal set; }

    /// <summary>True when the chair changed hands in the middle of this turn.</summary>
    public bool CrossedAHandoff =>
        ClosedBySessionId is not null &&
        !string.Equals(ClosedBySessionId, SessionId, StringComparison.Ordinal);

    public DateTimeOffset OpenedAt { get; }

    /// <summary>
    /// Where HEAD was when this turn opened, so what the turn did can be measured against it.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Without this, a turn that commits its work looks like a turn that did nothing.</b>
    /// What the tool measured used to be whatever was dirty when the turn closed, and that answer
    /// is only right if work stays uncommitted until the end. The rule in this project is the
    /// opposite -- one commit per delivered item, written as the item lands -- so a session that
    /// committed cleanly left an empty tree behind and was reported as having changed no files at
    /// all, while its envelope named eight. Measured on t0001-worker, 07/09/2026: the whole turn
    /// came back <c>claimed-but-unchanged</c>, which is the shape of a session caught lying.
    ///
    /// Null when nobody could tell -- no repository, or git did not answer. A null base reads as
    /// "measure the working tree", which is the old behaviour and the honest fallback.
    /// </remarks>
    public string? OpenedAtCommit { get; }

    public TurnState State { get; internal set; } = TurnState.Open;

    public DateTimeOffset? ClosedAt { get; internal set; }

    public TurnEnvelope? Envelope { get; internal set; }

    public TimeSpan? Duration => ClosedAt is null ? null : ClosedAt - OpenedAt;
}
