using System.Text;

using Sisyphos.Core.Workspace;

// The namespace is Delegation and the type inside it is Charter, on purpose. Naming both Charter
// is the C# collision that makes every consumer write Charter.Charter or an alias — and the one
// that bites hardest in a test, where the enclosing namespace makes the folder win over the type.
// The folder follows the namespace so the two never disagree.
namespace Sisyphos.Core.Delegation;

/// <summary>What was found when the charter was read.</summary>
/// <param name="Charter">The charter, or null when there is no file yet.</param>
/// <param name="Tampering">
/// Immutable clauses in the file that do not match the ones in code. Empty is the normal case.
/// </param>
public sealed record CharterReading(Charter? Charter, IReadOnlyList<string> Tampering)
{
    public bool Exists => Charter is not null;

    /// <summary>True when someone rewrote a clause nobody is allowed to rewrite.</summary>
    public bool WasTamperedWith => Tampering.Count > 0;
}

/// <summary>Why an amendment was refused.</summary>
public enum AmendmentRefusal
{
    None,

    /// <summary>It did not name the capability it raises.</summary>
    RaisesNothing,

    /// <summary>It aimed at one of the six.</summary>
    Immutable,

    /// <summary>The heading it names is not part of a charter.</summary>
    NoSuchClause,

    /// <summary>There is no charter to amend yet.</summary>
    NoCharter,
}

/// <param name="Accepted">Whether the charter changed.</param>
/// <param name="Refusal">Why not, when it did not.</param>
/// <param name="Reason">The refusal in words, for the agent that asked.</param>
/// <param name="HistoryFile">Where the previous charter was kept.</param>
public sealed record AmendmentResult(
    bool Accepted,
    AmendmentRefusal Refusal,
    string Reason,
    string? HistoryFile);

/// <summary>
/// Reads and writes <c>charter.md</c>, and refuses the amendments that would take the brakes off.
/// </summary>
/// <remarks>
/// ⚠️ The immutable clauses are rendered into the file from code on every write and compared with
/// code on every read. The file's copy is there so the sessions can read it; it is never the
/// source. A loop authorised to edit its own directives edits the ones that get in its way first,
/// and the ones that get in its way are the brakes — not out of malice, but because the clause
/// that obstructs most is always the one that protects most.
/// </remarks>
public sealed class CharterStore(SisyphosPaths paths)
{
    /// <summary>Reads the charter, and checks the part nobody is allowed to change.</summary>
    public CharterReading Read()
    {
        if (!File.Exists(paths.CharterFile))
        {
            return new CharterReading(null, []);
        }

        var markdown = File.ReadAllText(paths.CharterFile);

        // ⚠️ Brought up to date in place, line by line, never by re-rendering: a supervisor may have
        // added a section of its own, and a parse-and-render round trip would drop it without a word.
        if (Refresh(markdown) is { } refreshed)
        {
            File.WriteAllText(paths.CharterFile, refreshed, new UTF8Encoding(false));
            markdown = refreshed;
        }

        return new CharterReading(Charter.Parse(markdown), Drift(markdown));
    }

    /// <summary>
    /// Replaces clauses that carry an earlier official wording with the one in force. Null when there
    /// is nothing to replace.
    /// </summary>
    private static string? Refresh(string markdown)
    {
        var updated = markdown;

        foreach (var old in ImmutableClauses.Superseded)
        {
            var current = ImmutableClauses.All.First(c => c.Id == old.Id);
            updated = updated.Replace($"- **{old.Id}** {old.Text}", $"- **{current.Id}** {current.Text}", StringComparison.Ordinal);
        }

        return ReferenceEquals(updated, markdown) || updated == markdown ? null : updated;
    }

    /// <summary>Writes the charter, always with the clauses as code has them.</summary>
    public void Write(Charter charter)
    {
        // ⚠️ The directory, first. Everything else that writes here runs after something has already
        // made it, so this only ever failed on the one path that matters most: `sisyphos start` on a
        // folder that Claude Code ALREADY trusts, where granting trust does nothing and therefore
        // does not create the state root in passing. That is every restart.
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(paths.CharterFile, charter.Render(), new UTF8Encoding(false));
    }

    /// <summary>Writes the seed charter if there is none. Returns what is now in force.</summary>
    public Charter EnsureSeeded(string objective)
    {
        if (Read() is { Charter: { } existing })
        {
            return existing;
        }

        var seed = Charter.Seed(objective);
        Write(seed);
        return seed;
    }

    /// <summary>
    /// Adds a paragraph at the end of the objective, touching nothing else in the file.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>In place, line by line, never by re-rendering</b> — the same rule <see cref="Read"/>
    /// follows, for the same reason: a supervisor may have added a section of its own, and a parse and
    /// render round trip would drop it without a word. The file as it was is kept in the history
    /// first, raw, so what was there before the operator spoke can always be read back.
    ///
    /// Called with the operator's words only; <see cref="OperatorOrders"/> is the one caller, and it
    /// takes the operator's act.
    /// </remarks>
    /// <returns>False when there is no charter to add to.</returns>
    internal bool AddToObjective(string paragraph)
    {
        if (!File.Exists(paths.CharterFile))
        {
            return false;
        }

        var markdown = File.ReadAllText(paths.CharterFile);
        var newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = markdown.ReplaceLineEndings("\n").Split('\n').ToList();
        var added = Charter.Unheaded(paragraph).ReplaceLineEndings("\n").Split('\n');

        var heading = lines.FindIndex(l =>
            l.StartsWith("## ", StringComparison.Ordinal) &&
            string.Equals(l[3..].Trim(), Charter.ObjectiveHeading, StringComparison.OrdinalIgnoreCase));

        if (heading < 0)
        {
            // A charter somebody edited by hand until it lost its objective. The words still go in,
            // as the objective, rather than being refused over a heading.
            lines.AddRange(["", $"## {Charter.ObjectiveHeading}", "", .. added, ""]);
        }
        else
        {
            var next = lines.FindIndex(heading + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
            var at = next < 0 ? lines.Count : next;

            while (at > heading + 1 && string.IsNullOrWhiteSpace(lines[at - 1]))
            {
                at--;
            }

            lines.InsertRange(at, ["", .. added]);
        }

        KeepRaw(markdown);
        File.WriteAllText(paths.CharterFile, string.Join(newline, lines), new UTF8Encoding(false));
        return true;
    }

    /// <summary>
    /// Applies an amendment, or says exactly why it will not.
    /// </summary>
    /// <remarks>
    /// ⚠️ Refusals carry their reason. A silent refusal teaches the session that the command is
    /// broken, and the next thing it tries is a way around — editing the file directly, which is
    /// what the drift check exists to catch, and which would then cost a deep audit to explain.
    /// </remarks>
    /// <param name="clause">Which section: a heading name, or an immutable clause id.</param>
    /// <param name="raises">The capability this unlocks. "It would read better" is not one.</param>
    /// <param name="replacement">The new text for that section.</param>
    public AmendmentResult Amend(string clause, string? raises, string replacement)
    {
        if (string.IsNullOrWhiteSpace(raises))
        {
            return new AmendmentResult(
                false,
                AmendmentRefusal.RaisesNothing,
                "An amendment has to name the capability it raises. \"It would be better this way\" " +
                "is not a capability, and an amendment that raises nothing is a preference.",
                null);
        }

        if (ImmutableClauses.IsImmutable(clause) ||
            string.Equals(clause, Charter.ImmutableHeading, StringComparison.OrdinalIgnoreCase))
        {
            return new AmendmentResult(
                false,
                AmendmentRefusal.Immutable,
                $"{clause} is one of the six immutable clauses. No agent amends these, in any " +
                "circumstance, including to raise capability. The operator changes them by hand, " +
                "in SISYPHOS itself.",
                null);
        }

        if (Read() is not { Charter: { } current })
        {
            return new AmendmentResult(false, AmendmentRefusal.NoCharter, "There is no charter to amend yet.", null);
        }

        var amended = Replace(current, clause, replacement);
        if (amended is null)
        {
            return new AmendmentResult(
                false,
                AmendmentRefusal.NoSuchClause,
                $"A charter has no section called '{clause}'.",
                null);
        }

        // The old charter is kept before the new one is written. An amendment nobody can revert is
        // an amendment nobody reviews.
        var history = Keep(current);
        Write(amended);

        return new AmendmentResult(true, AmendmentRefusal.None, $"Amended {clause}: raises {raises}.", history);
    }

    /// <summary>Every charter that was replaced, newest last.</summary>
    public IReadOnlyList<string> History() =>
        Directory.Exists(HistoryDirectory)
            ? [.. Directory.GetFiles(HistoryDirectory, "charter-*.md").OrderBy(f => f, StringComparer.Ordinal)]
            : [];

    private string HistoryDirectory => Path.Combine(paths.StateRoot, "charter-history");

    private string Keep(Charter previous) => KeepRaw(previous.Render());

    private string KeepRaw(string markdown)
    {
        Directory.CreateDirectory(HistoryDirectory);
        var stamp = $"charter-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}";
        var file = Path.Combine(HistoryDirectory, stamp + ".md");

        // Two changes in the same millisecond are two charters, and the second must not bury the
        // first — the history is only worth anything if nothing in it was overwritten. An underscore,
        // because it sorts after the dot: History() reads these in name order, newest last.
        for (var n = 2; File.Exists(file); n++)
        {
            file = Path.Combine(HistoryDirectory, $"{stamp}_{n}.md");
        }

        File.WriteAllText(file, markdown, new UTF8Encoding(false));
        return file;
    }

    private static IReadOnlyList<string> Drift(string markdown)
    {
        var inFile = ImmutableClauses.ReadBack(Charter.ImmutableBlockOf(markdown));
        var drift = new List<string>();

        foreach (var clause in ImmutableClauses.All)
        {
            var found = inFile.FirstOrDefault(c => string.Equals(c.Id, clause.Id, StringComparison.Ordinal));

            if (found is null)
            {
                drift.Add($"{clause.Id} is missing from the charter file.");
            }
            else if (!string.Equals(found.Text, clause.Text, StringComparison.Ordinal))
            {
                drift.Add($"{clause.Id} in the file does not match the one in force.");
            }
        }

        // An extra clause is drift too: a seventh "immutable" clause in the file is a permission
        // written by whoever added it, wearing the costume of a constitution.
        foreach (var extra in inFile.Where(c => !ImmutableClauses.IsImmutable(c.Id)))
        {
            drift.Add($"{extra.Id} is in the charter file and is not an immutable clause.");
        }

        return drift;
    }

    private static Charter? Replace(Charter charter, string clause, string replacement)
    {
        var lines = replacement
            .ReplaceLineEndings("\n")
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? l[2..] : l)
            .ToArray();

        // Matched without case, because the caller is an agent typing a heading it read in prose.
        // Refusing "objective" while accepting "Objective" would teach it that the command is
        // unreliable, and the next thing an agent tries is editing the file directly.
        var heading = new[]
        {
            Charter.ObjectiveHeading,
            Charter.DoneHeading,
            Charter.AuthorizationsHeading,
            Charter.ProhibitionsHeading,
            Charter.EscalationHeading,
            Charter.OrderHeading,
            Charter.AmendmentHeading,
        }.FirstOrDefault(h => string.Equals(h, clause, StringComparison.OrdinalIgnoreCase));

        return heading switch
        {
            Charter.ObjectiveHeading => charter with { Objective = replacement.Trim() },
            Charter.DoneHeading => charter with { DoneForACycle = replacement.Trim() },
            Charter.AuthorizationsHeading => charter with { StandingAuthorizations = lines },
            Charter.ProhibitionsHeading => charter with { Prohibitions = lines },
            Charter.EscalationHeading => charter with { Escalation = lines },
            Charter.OrderHeading => charter with { OrderOfWork = lines },
            Charter.AmendmentHeading => charter with { AmendmentRule = replacement.Trim() },
            _ => null,
        };
    }
}
