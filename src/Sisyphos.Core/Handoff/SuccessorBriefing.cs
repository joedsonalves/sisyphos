using System.Text;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Handoff;

/// <param name="Chair">Which seat the successor is taking.</param>
/// <param name="Ordinal">Which session it is: 4 means the fourth to sit here.</param>
/// <param name="PredecessorNote">What the outgoing session wrote. Untrusted, always.</param>
/// <param name="Charter">The delegation, whole and uncompressed.</param>
/// <param name="OpenMission">The cycle in flight, verbatim.</param>
/// <param name="RecentCycles">One line each, newest last.</param>
/// <param name="RepoState">Branch, head, and what is dirty.</param>
/// <param name="MeasuredNow">What the tool measured about the turn in flight, if there is one.</param>
public sealed record HandoffPacket(
    ChairKind Chair,
    int Ordinal,
    string PredecessorNote,
    Charter? Charter,
    string OpenMission,
    IReadOnlyList<string> RecentCycles,
    string RepoState,
    string MeasuredNow);

/// <summary>
/// Writes what a new session in an old chair reads first.
/// </summary>
/// <remarks>
/// The order is from §8.2 and it is not arbitrary. The charter comes first because it is the one
/// thing that is never compressed and never negotiated; the predecessor's note comes late because
/// it is the one thing that is not trusted.
///
/// ⚠️ <b>The predecessor's note is fenced, and that is not distrust of the predecessor.</b> It may
/// have read a web page, a target's output, or a dependency's README, and what it wrote is re-read
/// by <b>every</b> session that follows in that chair, for ever. That is the vector: not the answer
/// to one request, but the field that gets stored and comes back in every briefing afterwards.
///
/// ⚠️ <b>An empty note does not block the handoff.</b> A session too drowned to write one is
/// exactly the session that most needs replacing, and refusing to rotate without a note would keep
/// the worst case running longest.
/// </remarks>
public static class SuccessorBriefing
{
    /// <summary>How many cycles the successor is told about, per chair.</summary>
    /// <remarks>
    /// The supervisor gets more because its job is the shape of the run — whether the same thing
    /// keeps coming back, whether the ladder has been flat. The worker gets fewer because its job
    /// is the next mission and the history mostly costs it window.
    /// </remarks>
    public static int CyclesFor(ChairKind chair) => chair is ChairKind.Supervisor ? 15 : 8;

    public static string Compose(HandoffPacket packet)
    {
        var text = new StringBuilder();

        text.AppendLine($"You are the {packet.Chair} chair of SISYPHOS, session #{packet.Ordinal}.");
        text.AppendLine(packet.Ordinal > 1
            ? $"You are the successor of #{packet.Ordinal - 1}, which handed this seat over because its " +
              "context window was full. It did not fail and it was not replaced for anything it did."
            : "You are the first session in this seat.");
        text.AppendLine();
        text.AppendLine("The chair is permanent. The session is not. The other chair is not told when you");
        text.AppendLine("change: it talks to the chair, and today that is you.");
        text.AppendLine();

        text.AppendLine("=== 1. THE CHARTER, WHOLE ===");
        text.AppendLine(packet.Charter?.Render() ?? "There is no charter yet. Do not invent one: ask the operator.");
        text.AppendLine();

        text.AppendLine("=== 2. THE CYCLE IN FLIGHT ===");
        text.AppendLine(packet.OpenMission.Length > 0
            ? packet.OpenMission
            : "No mission is open. Wait for one rather than choosing your own.");
        text.AppendLine();

        if (packet.MeasuredNow.Length > 0)
        {
            text.AppendLine("=== 3. WHAT THE TOOL MEASURED ABOUT THE TURN YOU ARE INHERITING ===");
            text.AppendLine(packet.MeasuredNow);
            text.AppendLine();
        }

        text.AppendLine($"=== 4. THE LAST {packet.RecentCycles.Count} CYCLES ===");
        foreach (var line in packet.RecentCycles)
        {
            text.AppendLine("  " + line);
        }

        text.AppendLine();
        text.AppendLine("=== 5. THE REPOSITORY ===");
        text.AppendLine(packet.RepoState);
        text.AppendLine();

        text.AppendLine("=== 6. WHAT YOUR PREDECESSOR LEFT YOU ===");
        text.AppendLine(UntrustedText.Preamble);
        text.AppendLine();
        text.AppendLine(UntrustedText.Fence(
            packet.PredecessorNote.Length > 0
                ? packet.PredecessorNote
                : "(nothing — it did not write one, which is allowed and is itself worth knowing)",
            $"handoff note from {packet.Chair.ToString().ToLowerInvariant()}-{packet.Ordinal - 1}"));

        text.AppendLine();
        text.AppendLine("=== 7. TIME IS THE TOOL'S, NOT YOURS ===");
        text.AppendLine(Time(packet.Chair));

        text.AppendLine();
        text.AppendLine("=== 8. YOUR WORDS BECOME THE OPERATOR'S HISTORY ===");
        text.AppendLine(Voice(packet.Chair));

        text.AppendLine();
        text.AppendLine("=== 9. THE OPERATOR'S PLAYBOOKS, IN .claude/skills ===");
        text.AppendLine("Open the one that fits before you start the work it describes. They are the operator's");
        text.AppendLine("standing order, not suggestions, and they are not yours to edit.");
        text.AppendLine(Playbooks.Index());

        text.AppendLine();
        text.AppendLine("Close your turn with `sisyphos turn`, never with prose. Fill in --unsure.");
        text.AppendLine("Asking is allowed; waiting is not.");

        return text.ToString();
    }

    /// <summary>
    /// How a session keeps time it cannot see.
    /// </summary>
    /// <remarks>
    /// ⚠️ Said in every briefing because the failure it prevents is silent in both directions. A
    /// chair that polls for a candle burns a turn every few minutes to learn it is not time yet; a
    /// chair that simply stops is never started again, because nothing wakes a session but a
    /// prompt. Both look like a chair waiting sensibly, until the bill or the morning.
    /// </remarks>
    public static string Time(ChairKind chair)
    {
        var text =
            "You have no clock. `sisyphos clock` says what time it is and when every candle closes." + Environment.NewLine +
            "When the next useful thing happens at a time — a candle close, a build finishing, a market" + Environment.NewLine +
            "opening — do not poll and do not wait at the prompt: run" + Environment.NewLine +
            "  sisyphos sleep --candle H1 --why \"what I will do then\"      (or --in 15m, or --until 09:30)" + Environment.NewLine +
            "and stop. The tool types the call into this window at that moment; asleep costs nothing." + Environment.NewLine +
            "`sisyphos cadence --candle H1 --why \"...\"` calls you on every close, even if you forget to sleep.";

        return chair is ChairKind.Supervisor
            ? text + Environment.NewLine +
              "A verdict can hold the next mission until a moment: add --candle H1, --in 15m or --until 09:30 to" + Environment.NewLine +
              "`sisyphos verdict`, and the worker is told nothing until then — the whole letter waits."
            : text;
    }

    /// <summary>
    /// Whose voice the history is in, and therefore whose voice the envelope has to be in.
    /// </summary>
    /// <remarks>
    /// ⚠️ The operator asked for every commit in the first person, as if they had written it, and with
    /// no trailer. The tool writes the commit — and the pull request — from the envelope, verbatim, so
    /// the only place that request can be met is here, before the chair writes a word of it.
    /// </remarks>
    public static string Voice(ChairKind chair)
    {
        var text =
            "The tool commits every accepted cycle from the envelope: --did becomes the subject and --why the" + Environment.NewLine +
            "body, verbatim, in the operator's git history — and, when this project publishes by pull request," + Environment.NewLine +
            "the pull request's title and description too. Write them in English, in the first person, as the" + Environment.NewLine +
            "operator: \"I split the parser because the old one dropped the last field.\" Never \"the worker\"," + Environment.NewLine +
            "\"the AI\", \"Claude\" or \"SISYPHOS\", and never a trailer — no Co-Authored-By, no Generated with," + Environment.NewLine +
            "no Signed-off-by. --did is an imperative subject under 72 characters: \"Add the weekly summary screen\".";

        return chair is ChairKind.Supervisor
            ? text + Environment.NewLine +
              "Your --why on an accepted verdict lands in the same commit, so it is written the same way."
            : text;
    }

    /// <summary>One line for a cycle, for the successor's short history.</summary>
    /// <remarks>
    /// The gate reading and the rung are in it, and the claim is not. A successor scanning fifteen
    /// lines needs to see the shape of the run — what passed, how hard it was looked at — and a
    /// line per cycle of what somebody said they did would be fifteen claims with nothing to check
    /// them against.
    /// </remarks>
    public static string OneLine(Dossier dossier) =>
        $"cycle {dossier.Turn.CycleNumber,-4} {dossier.Turn.Chair,-11} " +
        $"{(dossier.Gate.MeasuredAnything ? dossier.Gate.Passed ? "gate ok " : "gate FAIL" : "no gate  ")} " +
        $"{dossier.RungUsed,-11} {dossier.Repo.Files.Count} file(s) " +
        (dossier.Flags.Count > 0 ? "· " + string.Join(", ", dossier.Flags.Select(f => f.Name)) : string.Empty);
}
