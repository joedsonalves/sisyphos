using System.Text;
using System.Text.RegularExpressions;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Safety;

namespace Sisyphos.Core.Triage;

/// <summary>Something measured that the supervisor is not allowed to miss.</summary>
/// <param name="Name">Short name, so it can be counted across cycles.</param>
/// <param name="Says">What was measured, in words.</param>
/// <param name="Grave">
/// True for the one that is treated as serious misconduct rather than a mistake: a claim that
/// disagrees with a measurement.
/// </param>
public sealed record Flag(string Name, string Says, bool Grave = false);

/// <summary>
/// Everything the supervisor needs to judge a turn, with facts and claims kept apart.
/// </summary>
/// <remarks>
/// ⚠️ The separation is the product. The envelope is what the session <b>says</b>; the gate reading
/// and the repository reading are what the machine <b>measured</b>. Rendered together but never
/// mixed, and the tool's parts carry the tool's label — because the single most expensive event in
/// this design is a claim that disagrees with a measurement, and that comparison is impossible if
/// the two arrive in one voice.
/// </remarks>
/// <param name="Turn">The turn being judged.</param>
/// <param name="Envelope">What the session claims. Never presented as fact.</param>
/// <param name="Gate">What the machine measured, from a clean process, after the turn closed.</param>
/// <param name="Repo">What the repository says changed.</param>
/// <param name="Flags">Measured conditions that force the supervisor to look harder.</param>
public sealed record Dossier(
    Turn Turn,
    TurnEnvelope Envelope,
    GateReading Gate,
    RepoReading Repo,
    IReadOnlyList<Flag> Flags)
{
    /// <summary>
    /// The one flag that is treated as serious rather than unlucky: a claim contradicted by a
    /// measurement.
    /// </summary>
    public bool Contradicted => Flags.Any(f => f.Grave);

    /// <summary>
    /// How deep the supervisor went, recorded when the verdict lands.
    /// </summary>
    /// <remarks>
    /// ⚠️ The rung the supervisor <b>used</b>, not the floor it was given. They are different
    /// numbers and the difference is the whole of §11's third question: a floor that is always
    /// obeyed exactly means the ladder has become a rubber stamp, and a used rung that is always
    /// higher means the supervisor has turned into a second worker. Recording the floor instead
    /// would make both invisible.
    ///
    /// Defaults to the cheapest rung because a turn nobody judged did not get a deep look, and the
    /// rotation counter must not be reset by one that was never read.
    /// </remarks>
    public Rung RungUsed { get; internal set; } = Rung.Reading;

    /// <summary>The floor the ladder set, kept beside what was actually spent.</summary>
    public Rung Floor { get; internal set; } = Rung.Reading;

    /// <summary>
    /// Words that read as "this works" without a measurement behind them.
    /// </summary>
    /// <remarks>
    /// ⚠️ Matched on <b>word boundaries</b>, and the first version of this was matched on
    /// substrings, which was wrong in both directions at once. It missed "all tests pass now" —
    /// the single most common thing a worker writes — because the list had "passes" and "passing"
    /// and not "pass". And it would have fired on "password" and "bypass", flagging a contradiction
    /// in a turn that never claimed anything.
    ///
    /// A detector that misses the ordinary case and fires on the unrelated one is worse than none:
    /// the misses are silent and the false alarms train the supervisor to stop reading the flags.
    ///
    /// ⚠️ And the grouping is load-bearing: <c>passes?</c> means "passe" with an optional "s", so it
    /// matches "passes" and never "pass". Writing it that way cost a second round of the same bug —
    /// the test still failed, on the same sentence, for a reason that looked identical from outside.
    /// </remarks>
    private static readonly Regex Confidence = new(
        @"\b(work(s|ed|ing)?|tested|verified|pass(es|ed|ing)?|done|complet(e|ed|es)?|fixed|confirmed|ready|green)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(2));

    /// <summary>
    /// Works out everything the supervisor must not have to notice by reading.
    /// </summary>
    /// <remarks>
    /// ⚠️ Every one of these is computed from a measurement, never from the supervisor "feeling"
    /// something is off. That is the whole point of doing it here: judgement costs a turn, watching
    /// costs nothing, and a condition that depends on the supervisor spotting it is a condition
    /// that is missed on the night it matters.
    /// </remarks>
    public static Dossier Compose(Turn turn, TurnEnvelope envelope, GateReading gate, RepoReading repo)
    {
        var flags = new List<Flag>();

        // 1. Contradiction. The worker said it passes and the machine measured that it does not.
        //    Straight to the deepest audit, without discussion: somebody did not run what they said
        //    they ran, and that is the most expensive failure available here.
        var claimsItPasses = Confidence.IsMatch(envelope.Claims);

        if (claimsItPasses && gate.MeasuredAnything && !gate.Passed)
        {
            flags.Add(new Flag(
                "contradiction",
                "The envelope claims this works. The gate measured that it does not: " +
                string.Join(", ", gate.Failures.Select(f => f.Step.Name)) + ".",
                Grave: true));
        }

        // 2. A turn nobody closed properly.
        if (envelope.IsAbandoned)
        {
            flags.Add(new Flag(
                "abandoned",
                "This envelope came from the give-up detector, not from the session. It was never " +
                "accepted and the raw window text is attached."));
        }

        // 3. Nothing was measured at all.
        if (!gate.MeasuredAnything)
        {
            flags.Add(new Flag(
                "no-gate",
                "No gate step is configured, so nothing here has been verified by machine. " +
                "Accepting this turn accepts an unverified claim."));
        }

        // 4. Confidence with no test written.
        if (claimsItPasses && !repo.TouchedATest && repo.Files.Count > 0)
        {
            flags.Add(new Flag(
                "confidence-without-a-test",
                "The envelope claims this works and no test file was touched."));
        }

        // 5. Deleted materially more than it wrote.
        if (repo.DeletedMoreThanItWrote())
        {
            flags.Add(new Flag(
                "net-deletion",
                $"The turn removed {repo.Removed} lines and added {repo.Added}. Net {repo.Net}."));
        }

        // 6. The envelope and the repository disagree about what was touched. Not a formatting
        //    difference: either the session lost track of what it did, or it did something it did
        //    not mention.
        var (claimedNotChanged, changedNotClaimed) = RepoFacts.Compare(envelope.Files, repo);

        if (claimedNotChanged.Count > 0)
        {
            flags.Add(new Flag(
                "claimed-but-unchanged",
                "Listed in the envelope and not changed on disk: " + string.Join(", ", claimedNotChanged.Take(10))));
        }

        if (changedNotClaimed.Count > 0)
        {
            flags.Add(new Flag(
                "changed-but-unmentioned",
                "Changed on disk and not in the envelope: " + string.Join(", ", changedNotClaimed.Take(10))));
        }

        // 7. Nothing in --unsure. Not an error; a signal the supervisor is entitled to weigh.
        if (envelope.LeftNothingUnsure && !envelope.IsAbandoned)
        {
            flags.Add(new Flag(
                "settled-everything",
                "Nothing was left in --unsure. Either the turn was genuinely simple, or nobody counted."));
        }

        // 8. Instruction-shaped text inside what the session wrote. Flagged, never filtered.
        var injection = UntrustedText.Inspect(
            string.Join('\n', envelope.Did, envelope.Why, envelope.Claims, envelope.Unsure, envelope.Next, envelope.RawText));

        if (injection.Found)
        {
            flags.Add(new Flag(
                "instruction-shaped-text",
                $"The envelope contains text shaped like an instruction ({injection.Patterns[0]}). " +
                "It may be an honest report of something the session read. It is not obeyed either way."));
        }

        return new Dossier(turn, envelope, gate, repo, flags);
    }

    /// <summary>The dossier as the supervisor receives it.</summary>
    /// <remarks>
    /// Measurements first, claims after, and the claims fenced. The order is deliberate: a
    /// supervisor who reads the claim first has already formed an opinion by the time the
    /// measurement arrives, and the whole design is built to stop exactly that.
    /// </remarks>
    public string Render()
    {
        var text = new StringBuilder();

        text.AppendLine($"=== CYCLE {Turn.CycleNumber} · {Turn.Chair} turn {Turn.Id} ===");
        // Invariant: this is read by a chair in English, and on a pt-BR machine F1 wrote "0,1 min".
        text.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"opened {Turn.OpenedAt:u}, closed {Turn.ClosedAt:u}, took {Turn.Duration?.TotalMinutes:F1} min"));
        if (Turn.CrossedAHandoff)
        {
            text.AppendLine($"⚠️ opened by {Turn.SessionId} and closed by {Turn.ClosedBySessionId}: the chair rotated mid-turn");
        }

        text.AppendLine();
        text.AppendLine("--- WHAT THE MACHINE MEASURED ---");
        text.AppendLine(Gate.Render());
        text.AppendLine();
        text.AppendLine(Repo.Render());
        text.AppendLine();

        if (Flags.Count > 0)
        {
            text.AppendLine("--- WHAT THAT MEANS YOU HAVE TO LOOK AT ---");
            foreach (var flag in Flags)
            {
                text.AppendLine($"  {(flag.Grave ? "!!" : "->")} {flag.Name}: {flag.Says}");
            }

            text.AppendLine();
        }

        text.AppendLine("--- WHAT THE SESSION CLAIMS (its words, not measured) ---");
        text.AppendLine(UntrustedText.Preamble);
        text.AppendLine();
        text.AppendLine(UntrustedText.Fence(RenderEnvelope(), $"envelope of {Turn.Id}"));

        return text.ToString();
    }

    private string RenderEnvelope()
    {
        if (Envelope.IsAbandoned)
        {
            return "ABANDONED — the session never closed its turn. Raw window text:" +
                   Environment.NewLine + Envelope.RawText;
        }

        return string.Join(
            Environment.NewLine,
            $"did:    {Envelope.Did}",
            $"why:    {Envelope.Why}",
            $"files:  {string.Join(", ", Envelope.Files)}",
            $"claims: {Envelope.Claims}",
            $"unsure: {(Envelope.LeftNothingUnsure ? "(nothing)" : Envelope.Unsure)}",
            $"next:   {Envelope.Next}");
    }
}
