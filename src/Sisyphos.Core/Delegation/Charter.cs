using System.Text;

// The namespace is Delegation and the type inside it is Charter, on purpose. Naming both Charter
// is the C# collision that makes every consumer write Charter.Charter or an alias — and the one
// that bites hardest in a test, where the enclosing namespace makes the folder win over the type.
// The folder follows the namespace so the two never disagree.
namespace Sisyphos.Core.Delegation;

/// <summary>
/// The operator's power of attorney: what the pair may decide in their absence.
/// </summary>
/// <remarks>
/// The piece RolloutLoud did not have. "Build me a PRD for a ladder game", plus "you are
/// authorised to decide for me", is not a prompt — it is a delegation, and it needs the shape of
/// one.
///
/// ⚠️ In English, always, including the objective quoted from the operator. It enters every
/// briefing of every future session of both chairs, and a document half in Portuguese is one no
/// successor summarises back.
///
/// ⚠️ <see cref="Objective"/> is the operator's own words, kept verbatim. Tidying it up would
/// replace the one sentence in this file that nobody may paraphrase — every other section is the
/// supervisor's reading of it, and the reading is only checkable against the original.
/// </remarks>
public sealed record Charter(
    string Objective,
    string DoneForACycle,
    IReadOnlyList<string> StandingAuthorizations,
    IReadOnlyList<string> Prohibitions,
    IReadOnlyList<string> Escalation,
    IReadOnlyList<string> OrderOfWork,
    string AmendmentRule)
{
    public const string ObjectiveHeading = "Objective";
    public const string DoneHeading = "Done for a cycle";
    public const string AuthorizationsHeading = "Standing authorizations";
    public const string ProhibitionsHeading = "Prohibitions";
    public const string EscalationHeading = "Escalation";
    public const string OrderHeading = "Order of work";
    public const string AmendmentHeading = "Amendment";
    public const string ImmutableHeading = "Immutable clauses";

    /// <summary>
    /// The order the operator asked for, in the order they asked for it.
    /// </summary>
    /// <remarks>
    /// ⚠️ Step 2 is the one agents skip. "Hunt for bugs" with no concrete mission degenerates into
    /// reading the code and declaring it fine, which costs a turn and produces a clean report from
    /// a session that looked at nothing. It reaches the worker with a shape — fuzz the input, find
    /// the error path with no test, try the empty file, the path with a space, two instances at
    /// once, the network down — and the supervisor keeps that list current.
    /// </remarks>
    public static IReadOnlyList<string> DefaultOrderOfWork { get; } =
    [
        "Build — take the next item until the objective stands up.",
        "Hunt — with it standing, go and find what is broken. Actively. Do not wait for a report.",
        "Fix — every bug found is taken before any new feature.",
        "Extend — with nothing broken, add what I judge makes this better.",
        "Repeat — there is no top of the hill.",
    ];

    /// <summary>A charter with the parts SISYPHOS knows before the operator says anything.</summary>
    /// <remarks>
    /// The objective is left as the caller gives it — usually the operator's message, verbatim.
    /// Everything else is a starting position the first supervisor is expected to rewrite, and
    /// which is safe to run on until it does.
    /// </remarks>
    public static Charter Seed(string objective) => new(
        objective,
        "The machine gate passes: the build is clean, the suite is green, and the diff was read.",
        [
            "Choose how to implement anything already inside the objective.",
            "Take the next item in the order of work without asking.",
            "Return a turn for rework, and say why in one sentence.",

            // ⚠️ Granted in the operator's own words on 06/09/2026: "I do not want to limit the
            // pair with respect to the project they are pointed at. If the pair finds better
            // strategies to monetise the ads, it can carry them out. If I look and do not like it,
            // I ask for the pushes to be restored from GitHub."
            //
            // This is only affordable because undoing is cheap, and undoing is only cheap because
            // of I4: with no force push and no history rewriting, every earlier state stays
            // reachable. The clause that reads as the most annoying brake is the one holding up
            // the freedom the operator just granted.
            "Carry out an improvement to the pointed project that nobody asked for, when the work " +
            "in front of you is sound. Say what you did and why. The operator undoes it from the " +
            "pushed history if they disagree.",
        ],
        [
            "Never claim a result that was not measured.",
            "Never replace the objective with a different one. Improving what is inside it is " +
            "yours; deciding it should have been another product is the operator's.",
            "Never work outside the pointed project: another repository is another delegation.",
            "Never touch credentials, payment, or anything signed in the operator's name.",
        ],
        [
            "The objective turns out to be impossible or already done.",
            "The same failure survives three cycles.",
            "Something outside the repository would have to change.",
        ],
        DefaultOrderOfWork,
        "An amendment must name the capability it raises, is its own commit, and is announced to " +
        "both chairs in the next cycle. It never touches the immutable clauses.");

    /// <summary>The charter as the sessions read it.</summary>
    public string Render()
    {
        var text = new StringBuilder();
        text.AppendLine("# Charter of Delegation");
        text.AppendLine();
        text.AppendLine("This is what the operator delegated, and the whole of what the pair may decide in");
        text.AppendLine("their absence. It is read at the start of every session of both chairs.");
        text.AppendLine();
        text.AppendLine("The objective below is the operator's own words. It is never edited and never");
        text.AppendLine("summarised: every other section is the supervisor's reading of it, and a reading is");
        text.AppendLine("only checkable against the original.");
        text.AppendLine();

        Section(text, ObjectiveHeading, null, [Objective]);
        Section(text, DoneHeading, null, [DoneForACycle]);
        Section(text, AuthorizationsHeading, null, StandingAuthorizations, bullets: true);
        Section(text, ProhibitionsHeading, null, Prohibitions, bullets: true);
        Section(text, EscalationHeading, "What wakes the operator for real.", Escalation, bullets: true);
        Section(text, OrderHeading, null, OrderOfWork, bullets: true, numbered: true);
        Section(text, AmendmentHeading, null, [AmendmentRule]);

        text.AppendLine($"## {ImmutableHeading}");
        text.AppendLine();
        text.AppendLine("Not amendable by any agent, in any circumstance, including to raise capability.");
        text.AppendLine("Changing them means editing them in SISYPHOS itself, by hand, as the operator.");
        text.AppendLine();
        text.AppendLine(ImmutableClauses.Render());
        text.AppendLine();

        return text.ToString();
    }

    /// <summary>Reads a charter back out of its rendered form.</summary>
    /// <remarks>
    /// Tolerant on purpose: a missing section comes back empty rather than throwing. The charter is
    /// edited by hand, by the operator and by the first supervisor, and refusing to load a file
    /// because one heading was renamed would stop the loop over a formatting slip. What is
    /// <b>not</b> tolerant is the immutable block — see <see cref="CharterStore"/>.
    /// </remarks>
    public static Charter Parse(string markdown)
    {
        var sections = SplitSections(markdown);

        return new Charter(
            Text(sections, ObjectiveHeading),
            Text(sections, DoneHeading),
            Bullets(sections, AuthorizationsHeading),
            Bullets(sections, ProhibitionsHeading),
            Bullets(sections, EscalationHeading),
            Bullets(sections, OrderHeading),
            Text(sections, AmendmentHeading));
    }

    /// <summary>The immutable block exactly as it appears in a rendered charter.</summary>
    public static string ImmutableBlockOf(string markdown) =>
        SplitSections(markdown).TryGetValue(ImmutableHeading, out var block) ? block : string.Empty;

    private static void Section(
        StringBuilder text,
        string heading,
        string? note,
        IReadOnlyList<string> lines,
        bool bullets = false,
        bool numbered = false)
    {
        text.AppendLine($"## {heading}");
        text.AppendLine();

        if (note is not null)
        {
            text.AppendLine($"*{note}*");
            text.AppendLine();
        }

        for (var i = 0; i < lines.Count; i++)
        {
            text.AppendLine(bullets ? (numbered ? $"{i + 1}. {lines[i]}" : $"- {lines[i]}") : lines[i]);
        }

        text.AppendLine();
    }

    private static Dictionary<string, string> SplitSections(string markdown)
    {
        var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? heading = null;
        var body = new StringBuilder();

        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (heading is not null)
                {
                    sections[heading] = body.ToString().Trim();
                }

                heading = line[3..].Trim();
                body.Clear();
                continue;
            }

            body.AppendLine(line);
        }

        if (heading is not null)
        {
            sections[heading] = body.ToString().Trim();
        }

        return sections;
    }

    private static string Text(Dictionary<string, string> sections, string heading) =>
        sections.TryGetValue(heading, out var body) ? body.Trim() : string.Empty;

    private static IReadOnlyList<string> Bullets(Dictionary<string, string> sections, string heading)
    {
        if (!sections.TryGetValue(heading, out var body))
        {
            return [];
        }

        var items = new List<string>();

        foreach (var raw in body.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                items.Add(line[2..].Trim());
                continue;
            }

            var dot = line.IndexOf(". ", StringComparison.Ordinal);
            if (dot > 0 && line[..dot].All(char.IsAsciiDigit))
            {
                items.Add(line[(dot + 2)..].Trim());
            }
        }

        return items;
    }
}
