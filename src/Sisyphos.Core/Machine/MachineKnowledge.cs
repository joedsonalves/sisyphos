using System.Text;
using System.Text.Json;

namespace Sisyphos.Core.Machine;

/// <param name="Name">How the operator refers to it.</param>
/// <param name="Root">Where the repository is.</param>
/// <param name="Vault">Its brain, if it has one.</param>
/// <param name="OneLine">What it is, in a sentence, so a session knows whether to open it.</param>
public sealed record KnownProject(string Name, string Root, string? Vault, string OneLine);

/// <summary>
/// What this machine knows, across every project the operator points SISYPHOS at.
/// </summary>
/// <remarks>
/// It lives outside every repository, in <c>%LOCALAPPDATA%\Sisyphos\machine</c>, because it belongs
/// to none of them. Where Android Studio is installed here is not a fact about the game, or about
/// the pentest, or about SISYPHOS. It is a fact about this computer, and it is worth exactly as
/// much to the next project as to this one.
///
/// ⚠️ This is the part that makes the pair better over time instead of the same. Everything else
/// resets: a session ends, a chair rotates, a project finishes. This does not.
/// </remarks>
public sealed class MachineKnowledge
{
    private readonly string _root;

    public MachineKnowledge(string? root = null)
    {
        _root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Sisyphos",
            "machine");

        RunbookDirectory = Path.Combine(_root, "runbooks");
        ProjectsFile = Path.Combine(_root, "projects.json");
    }

    public string RunbookDirectory { get; }

    public string ProjectsFile { get; }

    // ---- runbooks -------------------------------------------------------------------------

    public IReadOnlyList<Runbook> Runbooks() =>
        !Directory.Exists(RunbookDirectory)
            ? []
            : [.. Directory.GetFiles(RunbookDirectory, "*.md")
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => Runbook.Parse(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)))];

    /// <summary>Reads one runbook. Named Open rather than Runbook so it does not shadow the type.</summary>
    public Runbook? Open(string slug)
    {
        var file = FileFor(slug);
        return File.Exists(file) ? Runbook.Parse(Slug(slug), File.ReadAllText(file)) : null;
    }

    /// <summary>Writes a runbook down. Teaching, whether by the operator or by a session.</summary>
    public Runbook Teach(Runbook runbook)
    {
        Directory.CreateDirectory(RunbookDirectory);
        var stored = runbook with { Slug = Slug(runbook.Slug) };
        File.WriteAllText(FileFor(stored.Slug), stored.Render(), new UTF8Encoding(false));
        return stored;
    }

    /// <summary>
    /// Records that this runbook was followed today and worked.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="Teach"/> on purpose: confirming is cheap and should stay cheap, or
    /// it does not happen. A session that just used a runbook successfully calls this and moves on.
    /// </remarks>
    public Runbook? Confirm(string slug, DateOnly today)
    {
        if (Open(slug) is not { } found)
        {
            return null;
        }

        return Teach(found with { LastWorked = today });
    }

    /// <summary>
    /// The index that goes into a briefing: titles, and which ones are unconfirmed.
    /// </summary>
    /// <remarks>
    /// ⚠️ The index, never the runbooks. Ten full runbooks in every briefing drowns the mission
    /// they were supposed to help with — the same discipline the brain map follows, for the same
    /// reason.
    /// </remarks>
    public string Digest(DateOnly today)
    {
        var runbooks = Runbooks();
        if (runbooks.Count == 0)
        {
            return "=== THIS MACHINE === nothing written down yet. Teach it with `sisyphos teach`.";
        }

        var text = new StringBuilder();
        text.AppendLine("=== WHAT THIS MACHINE KNOWS ===");
        text.AppendLine("Open the one you need with `sisyphos runbook <name>`. If you follow one and it is");
        text.AppendLine("wrong, fix it in the same turn — a stale runbook costs more than none.");
        text.AppendLine();

        foreach (var runbook in runbooks)
        {
            text.AppendLine(runbook.IndexLine(today));
        }

        return text.ToString();
    }

    // ---- the other projects ---------------------------------------------------------------

    public IReadOnlyList<KnownProject> Projects()
    {
        if (!File.Exists(ProjectsFile))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<KnownProject>>(File.ReadAllText(ProjectsFile)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Remembers a project, so a later session can read its brain.</summary>
    public KnownProject Register(KnownProject project)
    {
        var kept = Projects().Where(p => !Same(p, project)).ToList();
        kept.Add(project);
        kept.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

        Directory.CreateDirectory(_root);
        File.WriteAllText(ProjectsFile, JsonSerializer.Serialize(kept, Options), new UTF8Encoding(false));
        return project;
    }

    /// <summary>
    /// The map of another project's brain, labelled with whose it is.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Reading only. There is no method here that writes into another project's brain</b>, and
    /// that is structural rather than a rule somebody has to remember. A session pointed at project
    /// A writing into project B's memory plants a fact where nobody will look for it, written by
    /// someone who was not working there.
    ///
    /// ⚠️ And the label is not decoration. The danger with this feature is not hostile text, it is
    /// <b>context bleed</b>: a port number that is true of the pentest project, arriving unlabelled,
    /// becomes a fact about the current project three turns later. The label is what lets the
    /// supervisor notice.
    /// </remarks>
    public string Recall(string name)
    {
        var project = Projects().FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (project is null)
        {
            return $"No project called '{name}' is known to this machine.";
        }

        if (project.Vault is not { } vault || !Directory.Exists(vault))
        {
            return $"{project.Name}: {project.OneLine}. No brain recorded for it.";
        }

        var text = new StringBuilder();
        text.AppendLine($"=== ANOTHER PROJECT'S BRAIN: {project.Name} ===");
        text.AppendLine($"{project.OneLine}");
        text.AppendLine("Everything below is about THAT project, not the one you are working on. Read it as");
        text.AppendLine("reference. Nothing here is written back to.");
        text.AppendLine();

        foreach (var folder in Directory.EnumerateDirectories(vault).OrderBy(d => d, StringComparer.Ordinal))
        {
            var notes = Directory.GetFiles(folder, "*.md");
            if (notes.Length == 0 || Path.GetFileName(folder).StartsWith('.'))
            {
                continue;
            }

            text.AppendLine($"--- {project.Name}/{Path.GetFileName(folder)} ({notes.Length}) ---");
            foreach (var note in notes.OrderBy(n => n, StringComparer.Ordinal))
            {
                text.AppendLine($"  - {Path.GetFileNameWithoutExtension(note)}");
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    /// <summary>Reads one note out of another project's brain, labelled with where it came from.</summary>
    public string? ReadNote(string project, string note)
    {
        var known = Projects().FirstOrDefault(p =>
            string.Equals(p.Name, project, StringComparison.OrdinalIgnoreCase));

        if (known?.Vault is not { } vault)
        {
            return null;
        }

        var file = Directory.Exists(vault)
            ? Directory.GetFiles(vault, "*.md", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f)
                    .Contains(note, StringComparison.OrdinalIgnoreCase))
            : null;

        return file is null
            ? null
            : $"=== FROM {known.Name}'S BRAIN, not this project's ===" +
              Environment.NewLine + Environment.NewLine +
              File.ReadAllText(file);
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static bool Same(KnownProject a, KnownProject b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(a.Root.TrimEnd('\\', '/'), b.Root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private string FileFor(string slug) => Path.Combine(RunbookDirectory, Slug(slug) + ".md");

    /// <summary>A slug that is safe as a file name, and stable enough to be typed from memory.</summary>
    private static string Slug(string raw)
    {
        var kept = new string([.. raw.ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

        return string.Join('-', kept.Split('-', StringSplitOptions.RemoveEmptyEntries));
    }
}
