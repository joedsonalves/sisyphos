using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Pair;

/// <summary>What the supervisor decided about a turn.</summary>
public enum TurnOutcome
{
    /// <summary>Closed and measured, waiting for the supervisor.</summary>
    Pending,

    /// <summary>Judged good. Reachable only through <see cref="PairEngine"/>.</summary>
    Accepted,

    /// <summary>Sent back, with a reason.</summary>
    Returned,
}

/// <param name="Outcome">Accepted or returned.</param>
/// <param name="Why">The supervisor's reason, in its own words, verbatim.</param>
/// <param name="NextMission">What the worker does next.</param>
/// <param name="AgainstTheGate">
/// True when the turn was accepted although the machine reading was a failure. Allowed, recorded,
/// and never silent.
/// </param>
public sealed record Verdict(
    TurnOutcome Outcome,
    string Why,
    string NextMission,
    bool AgainstTheGate,
    DateTimeOffset Given);

/// <summary>
/// Closes a turn, measures it, and is the only way a turn ever becomes accepted.
/// </summary>
/// <remarks>
/// ⚠️ <b>The order in <see cref="CloseTurn"/> is behaviour, not style.</b> The turn closes, then the
/// machine measures, then the supervisor is given the dossier. A supervisor woken before the
/// measurement would read the worker's claim with nothing beside it, and rule one would be gone in
/// the first cycle — not because anybody lied, but because two agents in good faith approving each
/// other produce a record that looks exactly like real review, with two stamps instead of one.
///
/// ⚠️ <b>And there is no other door.</b> Nothing else in this codebase can write
/// <see cref="TurnOutcome.Accepted"/>: the turn type has no verdict field, and the host cannot set
/// one. A caller who wants a turn accepted has to come through here, and here refuses to accept a
/// turn that was never measured.
/// </remarks>
public sealed class PairEngine(SisyphosHost host, MachineGate gate, RepoFacts repo, TimeProvider? clock = null)
{
    private readonly Lock _ledger = new();
    private readonly Dictionary<string, Dossier> _dossiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Verdict> _verdicts = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Raised when a dossier is ready, which is the moment the supervisor is worth waking.</summary>
    public event Action<Dossier>? DossierReady;

    /// <summary>
    /// Closes the turn, runs the gate from a clean process, and composes the dossier.
    /// </summary>
    /// <remarks>
    /// Synchronous by choice. The gate is a build and a test suite — minutes, not milliseconds — and
    /// wrapping it in a task that the caller then waits on would only hide that the cycle genuinely
    /// stops here. What must not block is the other chair, and it does not: the worker's turn is
    /// already closed and the supervisor has not been woken.
    /// </remarks>
    public Dossier CloseTurn(string turnId, TurnEnvelope envelope)
    {
        // 1. The turn closes first, once, through the host's lock. If this throws because somebody
        //    already closed it, nothing below has run and no second dossier exists.
        var turn = host.CloseTurn(turnId, envelope);

        // 2. Then the machine measures. Neither chair is running at this moment.
        var reading = gate.Run();
        var changes = repo.Read();

        // 3. Then the facts and the claims are put side by side, kept apart.
        var dossier = Dossier.Compose(turn, envelope, reading, changes);

        lock (_ledger)
        {
            _dossiers[turn.Id] = dossier;
        }

        DossierReady?.Invoke(dossier);
        return dossier;
    }

    /// <summary>The dossier for a closed turn, or null if it has not been closed through here.</summary>
    public Dossier? DossierFor(string turnId)
    {
        lock (_ledger)
        {
            return _dossiers.GetValueOrDefault(turnId);
        }
    }

    public Verdict? VerdictFor(string turnId)
    {
        lock (_ledger)
        {
            return _verdicts.GetValueOrDefault(turnId);
        }
    }

    /// <summary>
    /// Records the supervisor's judgement. The only path to <see cref="TurnOutcome.Accepted"/>.
    /// </summary>
    /// <remarks>
    /// ⚠️ Three refusals, and each of them is a hole somebody would otherwise fall through:
    ///
    /// <list type="number">
    ///   <item><b>No dossier, no acceptance.</b> A turn that did not come through
    ///   <see cref="CloseTurn"/> has no machine reading, and accepting it would put the word
    ///   "accepted" on something nobody measured.</item>
    ///   <item><b>No verdict twice.</b> The same turn judged twice is either a duplicate wake-up
    ///   billed to the operator, or a second opinion quietly overwriting the first.</item>
    ///   <item><b>Accepting against a failed gate needs a reason.</b> It is allowed — a turn whose
    ///   mission was to investigate can be accepted with a red build — but it is never silent, and
    ///   the record says the acceptance went against the measurement.</item>
    /// </list>
    /// </remarks>
    /// <param name="turnId">The turn being judged.</param>
    /// <param name="accept">Whether it is accepted.</param>
    /// <param name="why">The supervisor's reason, verbatim. Required.</param>
    /// <param name="nextMission">What the worker does next.</param>
    public Verdict RecordVerdict(string turnId, bool accept, string why, string nextMission)
    {
        if (string.IsNullOrWhiteSpace(why))
        {
            throw new ArgumentException(
                "A verdict without a reason is a stamp. Say why, in one sentence, in your own words.",
                nameof(why));
        }

        lock (_ledger)
        {
            if (!_dossiers.TryGetValue(turnId, out var dossier))
            {
                throw new InvalidOperationException(
                    $"Turn '{turnId}' has no dossier, so it has never been measured. " +
                    "PairEngine.CloseTurn is the only way a turn becomes judgeable, and the only " +
                    "way one becomes accepted.");
            }

            if (_verdicts.TryGetValue(turnId, out var already))
            {
                throw new InvalidOperationException(
                    $"Turn '{turnId}' was already {already.Outcome} at {already.Given:u}. A turn is judged once.");
            }

            var againstTheGate = accept && dossier.Gate.MeasuredAnything && !dossier.Gate.Passed;

            var verdict = new Verdict(
                accept ? TurnOutcome.Accepted : TurnOutcome.Returned,
                why.Trim(),
                nextMission.Trim(),
                againstTheGate,
                _clock.GetUtcNow());

            _verdicts[turnId] = verdict;
            return verdict;
        }
    }

    /// <summary>
    /// What the supervisor's verdict looks like when it is delivered to the worker.
    /// </summary>
    /// <remarks>
    /// The supervisor's words go through verbatim — the postman does not edit. The only thing
    /// SISYPHOS adds is its own note when an acceptance went against the machine reading, and that
    /// note is labelled as the tool's, outside the supervisor's text.
    /// </remarks>
    public static string RenderForTheWorker(Verdict verdict)
    {
        var head = verdict.Outcome is TurnOutcome.Accepted ? "ACCEPTED" : "RETURNED";
        var body = $"{head}. {verdict.Why}";

        if (verdict.NextMission.Length > 0)
        {
            body += Environment.NewLine + Environment.NewLine + "Next: " + verdict.NextMission;
        }

        if (verdict.AgainstTheGate)
        {
            body += Environment.NewLine + Environment.NewLine +
                    "[SISYPHOS measured] This acceptance went against the gate: the machine reading " +
                    "was a failure and the supervisor accepted anyway, for the reason above.";
        }

        return body;
    }
}
