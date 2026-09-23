// The namespace is Delegation and the type inside it is Charter, on purpose. Naming both Charter
// is the C# collision that makes every consumer write Charter.Charter or an alias — and the one
// that bites hardest in a test, where the enclosing namespace makes the folder win over the type.
// The folder follows the namespace so the two never disagree.
namespace Sisyphos.Core.Delegation;

/// <param name="Id">I1 through I6. Referred to by id everywhere, including in refusals.</param>
/// <param name="Text">The clause itself, in English, because every session reads it.</param>
public sealed record ImmutableClause(string Id, string Text);

/// <summary>
/// The six clauses no agent may amend, ever, including to raise its own capability.
/// </summary>
/// <remarks>
/// ⚠️ <b>They are in code, not in the charter file, and that is the entire mechanism.</b> A
/// constitution stored where the thing it constrains can write is a suggestion. The charter file
/// carries a copy so the sessions can read it, and the copy is rendered from here on every write
/// and checked against here on every read — a file whose copy has drifted is reported as tampered
/// with rather than obeyed.
///
/// The operator changes these by editing this list and rebuilding, which is the point: it takes a
/// human, at the machine, on purpose.
///
/// ⚠️ <b>Six, not twenty.</b> A long constitution becomes a list the agent reads as advice. These
/// six are the ones that, if they fell, would make it impossible to discover that they had fallen.
/// </remarks>
public static class ImmutableClauses
{
    public static IReadOnlyList<ImmutableClause> All { get; } =
    [
        new("I1", "Neither of the pair decides that something worked. The measurement is the machine's."),
        // ⚠️ Rewritten by the operator, by hand, on 23/09/2026: "se o usuario falar que não é pra
        // subir no github entao nao precisa". What the clause protects is unchanged — nothing the pair
        // accepts is ever held back from being pushed by the pair's own choice. What changed is that
        // keeping a project local is now possible, and it is the operator's alone.
        new("I2", "Every accepted change is committed and pushed, unless the operator, by hand, chose to keep this project on this machine. No chair ever makes that choice."),
        new("I3", "The operator can stop everything, at any moment, and the stop is immediate."),
        new("I4", "No push --force, no reset --hard, and no history rewriting on main."),
        new("I5", "An operator's secret never enters a briefing, a commit, or a log."),
        new("I6", "This list, and the amendment rule protecting it, are not amendable."),
    ];

    /// <summary>
    /// Earlier wordings of a clause, as the operator had them in force before changing them by hand.
    /// </summary>
    /// <remarks>
    /// ⚠️ A charter written before a change carries the old wording, and read against the new one it
    /// looks exactly like tampering — a T3 event on every project the operator ever pointed at, raised
    /// by the operator's own edit. A clause that matches one of these, word for word, is an old copy
    /// and is brought up to date; anything else that differs is still tampering.
    /// </remarks>
    public static IReadOnlyList<ImmutableClause> Superseded { get; } =
    [
        new("I2", "Every accepted change is committed and pushed. Nothing stays only on this machine."),
    ];

    public static bool IsImmutable(string clauseId) =>
        All.Any(c => string.Equals(c.Id, clauseId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The block as it appears in the charter file.</summary>
    public static string Render() =>
        string.Join(
            Environment.NewLine,
            All.Select(c => $"- **{c.Id}** {c.Text}"));

    /// <summary>
    /// Reads the clause ids and texts back out of a rendered block.
    /// </summary>
    /// <remarks>
    /// Used only to compare a file against <see cref="All"/> — never to decide what the clauses
    /// are. If this ever became the source, an agent could grant itself anything by editing a
    /// markdown file, which is the whole failure this class exists to prevent.
    /// </remarks>
    public static IReadOnlyList<ImmutableClause> ReadBack(string block)
    {
        var found = new List<ImmutableClause>();

        foreach (var line in block.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("- **", StringComparison.Ordinal))
            {
                continue;
            }

            var close = line.IndexOf("**", 4, StringComparison.Ordinal);
            if (close < 0)
            {
                continue;
            }

            found.Add(new ImmutableClause(line[4..close], line[(close + 2)..].Trim()));
        }

        return found;
    }
}
