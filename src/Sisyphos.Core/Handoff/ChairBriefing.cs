using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Handoff;

/// <summary>
/// Builds what a session in a chair reads first, whether or not it is a successor.
/// </summary>
/// <remarks>
/// ⚠️ <b>The first session of a chair used to get nothing at all.</b> This composition lived inside
/// the rotation, so a session that took a seat from a predecessor was told who it was, what the
/// charter said, which turn was in flight and how to close it — and session #1, which knows none of
/// that and cannot infer any of it, was opened as a bare Claude Code prompt in a folder.
///
/// Measured on EMBERWAKE, 09/09/2026, and it is what a real night died of. The worker read the one
/// mission it was handed, answered it the way a chat answers a question, and stopped — nothing had
/// ever told it that a turn is closed with `sisyphos turn`. The supervisor's very first prompt was a
/// wire trip about the worker having gone quiet, and it replied, correctly: <i>"I don't have any
/// task in progress in this session — this is the start of our conversation."</i> It had never been
/// told it was a supervisor.
///
/// Both chairs were healthy, both models were right, delivery was confirmed, and the loop could not
/// run, because the only thing nobody had written down was what the two of them were.
/// </remarks>
public static class ChairBriefing
{
    /// <summary>The briefing for whoever is sitting in this chair right now.</summary>
    /// <param name="note">
    /// What the predecessor wrote, or empty for a first session. Untrusted either way — it is fenced
    /// downstream, because a note is re-read by every session that follows in that chair, for ever.
    /// </param>
    public static string For(
        SisyphosHost host,
        PairEngine engine,
        RepoFacts repo,
        SisyphosPaths paths,
        ChairKind chair,
        string note = "")
    {
        var session = host.ChairFor(chair).Current
            ?? throw new InvalidOperationException($"Nobody is sitting in the {chair} chair, so there is nobody to brief.");

        var open = host.ChairFor(chair).OpenTurn;
        var reading = repo.Read();

        var history = engine.History()
            .TakeLast(SuccessorBriefing.CyclesFor(chair))
            .Select(SuccessorBriefing.OneLine)
            .ToList();

        return SuccessorBriefing.Compose(new HandoffPacket(
            chair,
            session.Ordinal,
            note,
            new CharterStore(paths).Read().Charter,
            open is null
                ? string.Empty
                : $"Turn {open.Id}, opened {open.OpenedAt:u} by {open.SessionId}. It is yours to close.",
            history,
            $"{reading.Branch} at {reading.HeadCommit}, {reading.Files.Count} file(s) dirty (+{reading.Added} -{reading.Removed})" +
            Environment.NewLine + "Publication: " + new PublicationStore(paths).Read().Describe(),
            open is null ? string.Empty : reading.Render()));
    }
}
