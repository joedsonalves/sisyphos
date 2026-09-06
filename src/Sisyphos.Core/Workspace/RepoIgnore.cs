using System.Text;

namespace Sisyphos.Core.Workspace;

/// <summary>Where a path was kept out of git, and why that file rather than the other one.</summary>
public enum IgnoredIn
{
    /// <summary>Nothing was done: it was already ignored.</summary>
    AlreadyIgnored,

    /// <summary>The repository's tracked <c>.gitignore</c>. Committed, shared, permanent.</summary>
    GitIgnore,

    /// <summary>This clone's <c>.git/info/exclude</c>. Local, never committed.</summary>
    LocalExclude,

    /// <summary>Not a git repository.</summary>
    NoRepository,
}

/// <param name="Where">Which file took the line.</param>
/// <param name="Line">The pattern written.</param>
/// <param name="Said">What to tell the operator.</param>
public sealed record IgnoreResult(IgnoredIn Where, string Line, string Said);

/// <summary>
/// Keeps a path out of the pointed project's git, choosing the right file for the reason.
/// </summary>
/// <remarks>
/// ⚠️ Two files, two meanings, and picking the wrong one is the mistake this type exists to stop.
///
/// <b><c>.gitignore</c> is tracked and shared.</b> A line there is a statement to everyone who
/// clones the repository, committed in the owner's name. SISYPHOS writes there only when something
/// it produced <b>must not be published</b> — a key, a dump, a capture — because in that case the
/// rule genuinely belongs to the project and has to survive being cloned.
///
/// <b><c>.git/info/exclude</c> is local and never committed.</b> That is where working context goes:
/// the interview file, scratch output, anything that is only about this machine's copy.
///
/// The operator's authorisation, 06/09/2026: <i>"SISYPHOS tem autorização para adicionar ao
/// gitignore — imagina se por ventura no processo ele cria um arquivo que não deve ser de
/// conhecimento público e precisa pushar; nesse caso ele deveria adicionar ao gitignore."</i>
///
/// ⚠️ <b>It only ever adds, never removes or rewrites.</b> A line already in <c>.gitignore</c> was
/// put there by somebody, and removing it publishes whatever it was hiding — the one edit here that
/// could not be undone by a revert, because the file would already have been pushed.
///
/// ⚠️ And every line SISYPHOS writes is preceded by a comment saying that SISYPHOS wrote it and
/// why, so the operator reading a diff months later is not looking at an anonymous rule.
/// </remarks>
public static class RepoIgnore
{
    /// <summary>
    /// Adds a pattern to the repository's tracked <c>.gitignore</c>.
    /// </summary>
    /// <remarks>
    /// For things that must never be published. The rule is committed, so it protects every clone
    /// and every future push — which is exactly what "this must not become public" requires.
    /// </remarks>
    /// <param name="repositoryRoot">The pointed project.</param>
    /// <param name="pattern">The gitignore pattern, e.g. <c>/captures/</c>.</param>
    /// <param name="reason">Why, in one line. It is written into the file.</param>
    public static IgnoreResult MustNotBePublished(string repositoryRoot, string pattern, string reason)
    {
        if (!Directory.Exists(Path.Combine(repositoryRoot, ".git")))
        {
            return new IgnoreResult(IgnoredIn.NoRepository, pattern, "Not a git repository; nothing to ignore in.");
        }

        var file = Path.Combine(repositoryRoot, ".gitignore");
        if (Already(file, pattern))
        {
            return new IgnoreResult(IgnoredIn.AlreadyIgnored, pattern, $"{pattern} was already in .gitignore.");
        }

        Append(
            file,
            [
                $"# SISYPHOS added this: {reason}",
                "# It is here rather than in .git/info/exclude because this must not be published,",
                "# and that has to hold for every clone and every push, not just this machine.",
                pattern,
            ]);

        return new IgnoreResult(
            IgnoredIn.GitIgnore,
            pattern,
            $"{pattern} added to .gitignore — {reason}. That line is committed with the next cycle.");
    }

    /// <summary>
    /// Adds a pattern to this clone's <c>.git/info/exclude</c>.
    /// </summary>
    /// <remarks>
    /// For working context: files that are only about this machine's copy and are nobody else's
    /// business. Never committed, so the owner of the repository is not made to carry a rule they
    /// did not ask for.
    /// </remarks>
    public static IgnoreResult LocalOnly(string repositoryRoot, string pattern, string reason)
    {
        var gitDirectory = Path.Combine(repositoryRoot, ".git");
        if (!Directory.Exists(gitDirectory))
        {
            return new IgnoreResult(IgnoredIn.NoRepository, pattern, "Not a git repository; nothing to ignore in.");
        }

        var file = Path.Combine(gitDirectory, "info", "exclude");
        if (Already(file, pattern))
        {
            return new IgnoreResult(IgnoredIn.AlreadyIgnored, pattern, $"{pattern} was already excluded locally.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Append(
            file,
            [
                $"# SISYPHOS added this: {reason}",
                "# Local to this clone, never committed — this is working context, not the project's rule.",
                pattern,
            ]);

        return new IgnoreResult(
            IgnoredIn.LocalExclude,
            pattern,
            $"{pattern} excluded in this clone only — {reason}.");
    }

    private static bool Already(string file, string pattern) =>
        File.Exists(file) && File.ReadAllLines(file).Any(l => l.Trim() == pattern.Trim());

    private static void Append(string file, IReadOnlyList<string> lines)
    {
        var text = new StringBuilder();

        // A blank line first, unless the file is empty or already ends with one: a rule glued to the
        // previous section reads as belonging to it.
        if (File.Exists(file) && File.ReadAllText(file) is { Length: > 0 } existing &&
            !existing.EndsWith('\n'))
        {
            text.AppendLine();
        }

        text.AppendLine();
        foreach (var line in lines)
        {
            text.AppendLine(line);
        }

        File.AppendAllText(file, text.ToString(), new UTF8Encoding(false));
    }
}
