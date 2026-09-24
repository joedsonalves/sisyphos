using System.Text.Json;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Triage;

/// <summary>How deep the supervisor goes. Four rungs, and the cost between them is not linear.</summary>
public enum Rung
{
    /// <summary>Reads the dossier. Accepts or returns. Should be most turns.</summary>
    Reading = 0,

    /// <summary>Asks for the diff of one or two files the dossier pointed at.</summary>
    Sample = 1,

    /// <summary>Reads the whole diff, runs the app, tries it by hand.</summary>
    Inspection = 2,

    /// <summary>Hunts for bugs, writes a test, fixes it itself.</summary>
    Audit = 3,
}

/// <param name="Floor">The lowest rung the supervisor may use for this turn.</param>
/// <param name="Because">Why, in words the supervisor reads. Empty when nothing forced it up.</param>
/// <param name="Model">Which model should spend this judgement.</param>
/// <remarks>
/// TriageDecision rather than Triage, because the namespace is already called Triage and a type
/// sharing its namespace's name is the collision that makes every consumer write Triage.Triage.
/// Third time today — see Delegation and Interviewing.
/// </remarks>
public sealed record TriageDecision(Rung Floor, IReadOnlyList<string> Because, string Model)
{
    public bool Forced => Because.Count > 0;
}

/// <summary>Which model pays for which rung.</summary>
/// <remarks>
/// ⚠️ The lever the operator found by asking whether an invented cipher would cut the bill. It
/// would not — inter-chair text is well under a percent of the spend — but the rung already decides
/// <i>how much</i> judgement to buy, and it can just as well decide <i>in which currency</i>.
/// Reading a dossier and hunting a bug are not the same work and do not need the same model.
///
/// ⚠️ Split by <b>rung</b>, never per turn on a whim: the prompt cache is per model, so a chair
/// that changes model between turns throws away the cached prefix it just paid to build. A stable
/// mapping means the cheap rung keeps its own warm cache and the expensive one keeps its own.
/// </remarks>
public sealed record ModelPlan(string Reading, string Sample, string Inspection, string Audit, string Worker)
{
    /// <remarks>
    /// The worker builds, so it gets the capable model. T0 is reading a dossier that the machine
    /// already summarised, which is the cheapest judgement there is. T2 and T3 are the ones that
    /// find things, and paying less there is how a deep audit becomes theatre.
    /// </remarks>
    public static ModelPlan Default { get; } = new(
        Reading: "claude-sonnet-5",
        Sample: "claude-sonnet-5",
        Inspection: "claude-opus-5",
        Audit: "claude-opus-5",
        Worker: "claude-opus-5");

    /// <summary>The models offered in the operator's window, newest first, then the aliases.</summary>
    /// <remarks>
    /// Checked against the Claude Code on this machine (2.1.281) on 24/09/2026: every id here appears
    /// in it, and <c>--model</c> takes "an alias for the latest model (e.g. 'fable', 'opus', or
    /// 'sonnet') or a model's full name". An alias follows the newest release by itself; an id stays
    /// put. A model written in <c>pair.json</c> that is not on this list is still shown and kept.
    /// </remarks>
    public static IReadOnlyList<string> Offered { get; } =
    [
        "claude-opus-5-5",
        "claude-opus-5",
        "claude-fable-5-1",
        "claude-sonnet-5",
        "claude-haiku-4-5",
        "opus",
        "sonnet",
        "fable",
    ];

    /// <summary>The model every rung runs on, when the operator pinned the supervisor to one; else null.</summary>
    public string? Pinned =>
        Reading == Sample && Sample == Inspection && Inspection == Audit ? Reading : null;

    /// <summary>Every rung on one model: the supervisor pinned, the ladder deciding depth only.</summary>
    public ModelPlan PinnedTo(string model) =>
        this with { Reading = model, Sample = model, Inspection = model, Audit = model };

    /// <summary>The rungs back on the ladder that ships, the worker left as it is.</summary>
    public ModelPlan OnTheLadder() =>
        this with { Reading = Default.Reading, Sample = Default.Sample, Inspection = Default.Inspection, Audit = Default.Audit };

    public string For(Rung rung) => rung switch
    {
        Rung.Reading => Reading,
        Rung.Sample => Sample,
        Rung.Inspection => Inspection,
        _ => Audit,
    };
}

/// <summary>
/// Decides the floor the supervisor has to start from, out of what was measured.
/// </summary>
/// <remarks>
/// ⚠️ <b>A floor, never a ceiling.</b> A supervisor that wants to audit a trivial turn may. If the
/// cost per cycle climbs because of that, it is data for §11 rather than something the tool should
/// prevent — and a ladder that could hold a supervisor <i>back</i> would be a tool overruling the
/// judgement it exists to buy.
///
/// ⚠️ And every trigger is computed from a measurement. Not one of them depends on the supervisor
/// noticing something: judgement costs a turn, watching costs nothing, and a condition that relies
/// on being spotted is the one that is missed on the night it matters.
/// </remarks>
public sealed class TriageLadder(SisyphosPaths paths, ModelPlan? models = null)
{
    /// <summary>Cycles without a deep look before one is forced.</summary>
    /// <remarks>
    /// ⚠️ Periodic audit is not suspicion, it is sampling. Without it the ladder settles at T0
    /// permanently within an afternoon — every turn looks fine, so every turn is read and accepted,
    /// and the first turn that was not fine is read and accepted too.
    /// </remarks>
    public int RotationEvery { get; init; } = 10;

    /// <summary>How many cycles in a row on one file before repetition is called.</summary>
    public int RepetitionAfter { get; init; } = 3;

    public ModelPlan Models { get; } = models ?? ModelPlan.Default;

    /// <summary>Where the plan in force is read from at each decision, when it can change under a running bridge.</summary>
    /// <remarks>
    /// Set by <c>serve</c> to read <c>pair.json</c>, so a model the operator picks in the window is the
    /// one the next dossier is judged on — without restarting the bridge that holds the night.
    /// </remarks>
    public Func<ModelPlan>? Plan { get; init; }

    /// <summary>Paths that force a deeper look when a turn touches them.</summary>
    /// <remarks>
    /// From <c>sensitive.json</c>, with a default list that covers the things whose quiet change
    /// would make every other check meaningless: the gate, the charter, what git ignores, and
    /// SISYPHOS itself.
    /// </remarks>
    public IReadOnlyList<string> Sensitive()
    {
        var file = paths.SensitiveFile;

        if (File.Exists(file))
        {
            try
            {
                if (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) is { Count: > 0 } configured)
                {
                    return configured;
                }
            }
            catch (JsonException)
            {
                // ⚠️ Unreadable falls back to the defaults rather than to nothing. This list only
                // ever makes the supervisor look harder, so failing closed costs a deeper audit and
                // failing open costs the audit that would have caught the gate being edited.
            }
        }

        return
        [
            ".gitignore",
            ".sisyphos/",
            "gate.json",
            "charter.md",
            "sensitive.json",
            "SISYPHOS.md",
            "credential",
            "secret",
            ".env",
        ];
    }

    /// <summary>Works out the floor for one turn.</summary>
    /// <param name="dossier">What was measured and what was claimed.</param>
    /// <param name="history">Earlier dossiers, newest last. Used for rotation and repetition.</param>
    public TriageDecision Decide(Dossier dossier, IReadOnlyList<Dossier> history)
    {
        var reasons = new List<string>();
        var floor = Rung.Reading;

        void Raise(Rung to, string because)
        {
            reasons.Add(because);
            if (to > floor)
            {
                floor = to;
            }
        }

        // 1. Contradiction goes straight to the top, without discussion. Somebody did not run what
        //    they said they ran, and that is the most expensive failure this design has.
        if (dossier.Contradicted)
        {
            Raise(Rung.Audit, "The envelope claims what the gate measured to be false. This is the one " +
                              "thing treated as serious rather than unlucky: go and find out what else is untrue.");
        }

        // 2. A turn nobody closed properly.
        if (dossier.Envelope.IsAbandoned)
        {
            Raise(Rung.Audit, "The turn was closed by the detector, not by the session. Nothing here was claimed by anybody.");
        }

        // 3. Nothing was measured.
        if (!dossier.Gate.MeasuredAnything)
        {
            Raise(Rung.Inspection, "No gate step is configured, so nothing was verified by machine. " +
                                   "Accepting on the dossier alone accepts an unverified claim.");
        }
        else if (!dossier.Gate.Passed)
        {
            Raise(Rung.Sample, "The gate failed. Read what it said before deciding what to do about it.");
        }

        // 4. A sensitive path was touched.
        var sensitive = dossier.Repo.Files
            .Select(f => f.Path)
            .Where(p => Sensitive().Any(s => p.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (sensitive.Length > 0)
        {
            Raise(Rung.Inspection, "The turn touched something whose quiet change would make every other " +
                                   "check meaningless: " + string.Join(", ", sensitive.Take(5)) + ".");
        }

        // 5. Confidence with no test, and large deletions.
        if (dossier.Flags.Any(f => f.Name == "confidence-without-a-test"))
        {
            Raise(Rung.Sample, "It claims this works and no test was touched. One file of diff will show whether that holds.");
        }

        if (dossier.Flags.Any(f => f.Name == "net-deletion"))
        {
            Raise(Rung.Inspection, "Far more was removed than written. Whether that is right depends on the mission, and you are who knows.");
        }

        if (dossier.Flags.Any(f => f.Name is "claimed-but-unchanged" or "changed-but-unmentioned"))
        {
            Raise(Rung.Sample, "The envelope and the repository disagree about what was touched.");
        }

        // 6. Rotation. Sampling, not suspicion.
        var since = CyclesSinceADeepLook(history);
        if (since >= RotationEvery)
        {
            Raise(Rung.Inspection, $"{since} cycles have passed with nothing above a sample. Periodic audit is " +
                                   "sampling, not distrust: without it the ladder settles at the bottom in an afternoon.");
        }

        // 7. Repetition. The third visit to one file with the same reasoning is a signal that the
        //    reasoning is wrong, and reading the dossier again will not show it.
        if (RepeatedFile(dossier, history) is { } repeated)
        {
            Raise(Rung.Inspection, $"'{repeated}' has been changed in {RepetitionAfter} cycles in a row. " +
                                   "Whatever is being tried there is not working.");
        }

        return new TriageDecision(floor, reasons, (Plan?.Invoke() ?? Models).For(floor));
    }

    /// <summary>How many cycles have closed since anything was looked at above a sample.</summary>
    /// <remarks>
    /// Counted from the recorded rungs rather than guessed. A supervisor that went deep on its own
    /// resets the clock — the point is that a deep look happened recently, not that the tool forced
    /// one.
    /// </remarks>
    public static int CyclesSinceADeepLook(IReadOnlyList<Dossier> history)
    {
        var since = 0;

        for (var i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].RungUsed >= Rung.Inspection)
            {
                return since;
            }

            since++;
        }

        return since;
    }

    private string? RepeatedFile(Dossier dossier, IReadOnlyList<Dossier> history)
    {
        if (history.Count + 1 < RepetitionAfter)
        {
            return null;
        }

        var recent = history.TakeLast(RepetitionAfter - 1).ToList();

        foreach (var file in dossier.Repo.Files.Select(f => f.Path))
        {
            if (recent.All(d => d.Repo.Files.Any(f =>
                    string.Equals(f.Path, file, StringComparison.OrdinalIgnoreCase))))
            {
                return file;
            }
        }

        return null;
    }
}
