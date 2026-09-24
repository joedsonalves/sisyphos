using System.Text;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Skills;

/// <param name="Installed">Playbooks written or brought up to date by this call.</param>
/// <param name="Says">What to tell the operator at start.</param>
public sealed record PlaybookInstall(IReadOnlyList<string> Installed, string Says);

/// <summary>
/// The operator's standing order, as procedures a chair opens when the work calls for one.
/// </summary>
/// <remarks>
/// On 23/09/2026 the operator asked for the pair to deliver anything end to end — an app from nothing
/// with a PRD, commits and pull requests; a market operated on the clock; a project that keeps
/// improving, researched and polished — and asked for that request to be improved with whatever it
/// had left out. The charter carries the order of work; these carry the craft: how to build from
/// nothing, keep time, hunt with a shape, research demand, make it look like a product, and operate
/// money without losing it.
///
/// ⚠️ <b>Skills, not charter text.</b> Claude Code shows a chair each skill's one-line description
/// and loads the body only when the work matches it. Six procedures pasted into every briefing would
/// cost every session its window for the five that do not apply; as skills they cost a line each
/// until one is needed.
///
/// ⚠️ <b>The operator's text, installed whole on every start.</b> A chair may not edit these — a
/// playbook is a directive under another file name, exactly like a proposed skill — so whatever sits
/// in the folder is replaced with the text that ships, and a change is a change to SISYPHOS.
///
/// ⚠️ <b>Excluded in this clone, never committed.</b> They are working context for the pair, like
/// CLAUDE.md, not part of the operator's app — and an app published on GitHub should not carry the
/// tool's playbooks in its history. They go in <c>.git/info/exclude</c>, which stays on this machine.
/// </remarks>
public static class Playbooks
{
    /// <summary>Every playbook SISYPHOS ships, by folder name.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "sisyphos-new-app",
        "sisyphos-clock",
        "sisyphos-markets",
        "sisyphos-hunt",
        "sisyphos-research",
        "sisyphos-looks",
    ];

    /// <summary>The text of one playbook, exactly as it ships.</summary>
    /// <exception cref="InvalidOperationException">It was not compiled in — see the csproj.</exception>
    public static string Text(string name)
    {
        var resource = $"Sisyphos.Core.Playbooks.{name}.md";
        using var stream = typeof(Playbooks).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException(
                $"The playbook '{name}' is not in the assembly ({resource}). It has to be an EmbeddedResource " +
                "with WithCulture=\"false\" and that LogicalName, or it compiles into nothing and says nothing.");

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The line Claude Code shows a chair before it opens the playbook.</summary>
    public static string Description(string name)
    {
        foreach (var line in Text(name).ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("description:", StringComparison.Ordinal))
            {
                return line["description:".Length..].Trim();
            }
        }

        return string.Empty;
    }

    /// <summary>Where they are installed, inside the pointed project.</summary>
    public static string Folder(SisyphosPaths paths) => Path.Combine(paths.RepositoryRoot, ".claude", "skills");

    /// <summary>Installs every playbook, replacing any copy that differs, and keeps them out of history.</summary>
    public static PlaybookInstall Install(SisyphosPaths paths)
    {
        var installed = new List<string>();

        foreach (var name in Names)
        {
            var folder = Path.Combine(Folder(paths), name);
            var file = Path.Combine(folder, "SKILL.md");
            var text = Text(name);

            if (!File.Exists(file) || File.ReadAllText(file) != text)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(file, text, new UTF8Encoding(false));
                installed.Add(name);
            }

            RepoIgnore.LocalOnly(
                paths.RepositoryRoot,
                $"/.claude/skills/{name}/",
                "SISYPHOS's playbook for the pair — working context, not part of the project");
        }

        return new PlaybookInstall(
            installed,
            installed.Count == 0
                ? $"The {Names.Count} playbooks in .claude/skills are the ones that ship."
                : $"Installed in .claude/skills, kept out of this project's history: {string.Join(", ", installed)}.");
    }

    /// <summary>Takes the playbooks back out of the project, when the operator deletes its session.</summary>
    /// <remarks>
    /// Only the folders SISYPHOS ships, by name — never the rest of <c>.claude/skills</c>, which may
    /// hold the operator's own. Nothing is lost: every <c>start</c> installs them again from the binary.
    /// The lines in <c>.git/info/exclude</c> stay, because an exclusion that matches nothing costs
    /// nothing and removing lines from a file the operator may have edited is not worth the risk.
    /// </remarks>
    /// <returns>The playbooks that were there and are gone.</returns>
    public static IReadOnlyList<string> Remove(SisyphosPaths paths)
    {
        var removed = new List<string>();

        foreach (var name in Names)
        {
            var folder = Path.Combine(Folder(paths), name);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
                removed.Add(name);
            }
        }

        return removed;
    }

    /// <summary>One line per playbook, for the briefing: the name and what it is for.</summary>
    public static string Index() =>
        string.Join(Environment.NewLine, Names.Select(name => $"  {name} — {First(Description(name))}"));

    private static string First(string description)
    {
        var dot = description.IndexOf(". ", StringComparison.Ordinal);
        return dot > 0 ? description[..(dot + 1)] : description;
    }
}
