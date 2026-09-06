namespace Sisyphos.Core.Pair;

/// <summary>
/// A chair changing session: the old one writing its note, the new one not yet seated.
/// </summary>
/// <remarks>
/// It is a value the caller holds rather than a flag it sets, because the two ends of a rotation
/// can be minutes apart — the retiring session still has to be asked for a handoff note, and that
/// answer arrives on its own schedule. Handing back a token makes "who is allowed to finish this"
/// answerable, and makes a second <c>Begin</c> obviously wrong instead of merely unlucky.
/// </remarks>
/// <param name="Id">Names the one rotation that may be completed or cancelled.</param>
/// <param name="Chair">The seat changing hands.</param>
/// <param name="RetiringSessionId">The session that hit its ceiling.</param>
/// <param name="Reason">Why it is rotating. Goes into the successor's briefing verbatim.</param>
public sealed record Rotation(
    string Id,
    ChairKind Chair,
    string RetiringSessionId,
    string Reason,
    DateTimeOffset StartedAt);
