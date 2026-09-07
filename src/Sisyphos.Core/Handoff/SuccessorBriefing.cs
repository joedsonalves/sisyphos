using System.Text;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Safety;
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
        text.AppendLine("Close your turn with `sisyphos turn`, never with prose. Fill in --unsure.");
        text.AppendLine("Asking is allowed; waiting is not.");

        return text.ToString();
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
