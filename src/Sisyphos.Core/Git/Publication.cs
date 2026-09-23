using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Git;

/// <summary>Where an accepted cycle goes after it is committed.</summary>
public enum PublishMode
{
    /// <summary>Nowhere. The operator said this project stays on this machine.</summary>
    Local,

    /// <summary>Pushed to the branch in use, as SISYPHOS always did.</summary>
    Push,

    /// <summary>Pushed to its own branch, opened as a pull request, and merged by the tool.</summary>
    PullRequest,
}

/// <param name="Mode">What happens to an accepted cycle.</param>
/// <param name="Public">Whether a repository created for this project is public. Private unless the operator said so.</param>
/// <param name="Because">Why, in words the briefing repeats to both chairs.</param>
/// <param name="SetBy">What the operator did to set it.</param>
/// <param name="SetAt">When.</param>
public sealed record Publication(PublishMode Mode, bool Public, string Because, string SetBy, DateTimeOffset SetAt)
{
    /// <summary>What a project that never chose gets: exactly what SISYPHOS always did.</summary>
    public static Publication Unchosen { get; } = new(
        PublishMode.Push,
        false,
        "nothing was ever chosen here, so accepted cycles are pushed the way they always were",
        "nobody",
        DateTimeOffset.MinValue);

    /// <summary>Whether anything leaves this machine at all.</summary>
    [JsonIgnore]
    public bool LeavesTheMachine => Mode is not PublishMode.Local;

    /// <summary>The line both chairs read in their briefing.</summary>
    public string Describe() => Mode switch
    {
        PublishMode.Local =>
            "LOCAL — the operator said this project stays on this machine. Accepted cycles are committed " +
            "here and nothing else: never add a remote, never push, never create a repository for it.",
        PublishMode.Push =>
            "push — every accepted cycle is committed and pushed to the branch in use.",
        _ =>
            "pull request — every accepted cycle is committed, pushed to its own branch, opened as a pull " +
            "request with the commit's title and body, and merged by the tool. " +
            (Public ? "The repository is public." : "The repository is private."),
    };

    // Normalised text: lower case, accents removed, so "não" and "nao" read the same.
    //
    // ⚠️ Two sentences the operator really writes, and neither means "keep it local": "never push
    // --force" is the operator's own rule about history, and "não esqueça de subir no GitHub" asks for the opposite.
    // Both are excluded here rather than left to luck.
    private const string Negation = @"\b(nao|nunca)\b(?!\s+(esquec\w*|deix\w* de))";

    private static readonly Regex[] LocalPhrases =
    [
        new(Negation + @".{0,30}\b(sub\w*|suba|publi\w*|push\w*|mand\w*|envi\w*|coloc\w*)\b.{0,30}\b(github|git hub|remoto|nuvem)\b", RegexOptions.CultureInvariant),
        new(Negation + @".{0,12}\b(publique|publicar|publica)\b", RegexOptions.CultureInvariant),
        new(@"\b(sem|nada de|fora do)\s+(o\s+)?github\b", RegexOptions.CultureInvariant),
        new(@"\bsem\s+(subir|publicar|enviar)\b", RegexOptions.CultureInvariant),
        new(@"\b(so|somente|apenas|fica|fique|mantenha|manter|deixa|deixe)\s+(so\s+)?(local|na maquina|nesta maquina|no meu pc|no computador)\b", RegexOptions.CultureInvariant),
        new(@"\b(local only|locally only|keep it local|stay local|stays local|offline only)\b", RegexOptions.CultureInvariant),
        // ⚠️ No bare "no" in the English ones: in Portuguese "no GitHub" means "on GitHub", and
        // "publique no GitHub" would have read as the operator asking for the exact opposite.
        new(@"\b(do not|don'?t|never)\s+(push|publish|upload)(?!\s*-{0,2}\s*f(orce)?\b)\w*\b", RegexOptions.CultureInvariant),
        new(@"\b(not|never|without)\b.{0,20}\bgithub\b", RegexOptions.CultureInvariant),
    ];

    /// <summary>
    /// Whether the operator's own sentence says the project must not leave this machine.
    /// </summary>
    /// <remarks>
    /// ⚠️ Read in one direction only. A sentence that seems to say "keep it local" makes the project
    /// local; nothing in a sentence ever makes one public. A false positive leaves commits unpushed —
    /// visible at start, and undone with one command. A false negative would publish, and publishing
    /// cannot be undone.
    /// </remarks>
    public static bool SaysLocal(string? objective)
    {
        if (string.IsNullOrWhiteSpace(objective))
        {
            return false;
        }

        var plain = Plain(objective);
        return LocalPhrases.Any(pattern => pattern.IsMatch(plain));
    }

    /// <summary>The phrase that made it local, for the line that says so at start.</summary>
    public static string? LocalPhrase(string? objective)
    {
        if (string.IsNullOrWhiteSpace(objective))
        {
            return null;
        }

        var plain = Plain(objective);
        return LocalPhrases.Select(pattern => pattern.Match(plain)).FirstOrDefault(m => m.Success)?.Value;
    }

    private static string Plain(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var kept = decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return Regex.Replace(new string([.. kept]), @"\s+", " ");
    }
}

/// <summary>
/// Where the project's publication is written down: <c>.sisyphos/publish.json</c>.
/// </summary>
/// <remarks>
/// ⚠️ <b>Only the operator writes it.</b> <see cref="Write"/> takes an <see cref="OperatorAct"/>, which
/// nothing in Core can make — so no route a chair can call, and no loop that runs by itself, ever
/// decides where the operator's work goes. Making a project public cannot be undone; keeping it local
/// is the operator's to decide, never the pair's (clause I2).
///
/// ⚠️ <b>Unreadable reads as local.</b> The opposite direction from the quota park, on purpose: a
/// corrupt file that read as "push" could publish a project somebody had said must stay here.
/// </remarks>
public sealed class PublicationStore(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string File => Path.Combine(paths.StateRoot, "publish.json");

    public bool Chosen => System.IO.File.Exists(File);

    public Publication Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return Publication.Unchosen;
        }

        try
        {
            if (JsonSerializer.Deserialize<Publication>(System.IO.File.ReadAllText(File), Json) is { Because: not null } publication)
            {
                return publication;
            }
        }
        catch (JsonException)
        {
            // Falls through to the safe reading below.
        }

        return new Publication(
            PublishMode.Local,
            false,
            "publish.json could not be read, so nothing leaves this machine until it is fixed",
            "SISYPHOS, failing closed",
            _clock.GetUtcNow());
    }

    /// <summary>Writes the operator's choice. The act is the proof that it was theirs.</summary>
    public Publication Write(PublishMode mode, bool isPublic, string because, OperatorAct act)
    {
        var publication = new Publication(
            mode,
            isPublic && mode is not PublishMode.Local,
            string.IsNullOrWhiteSpace(because) ? "the operator chose it" : because.Trim(),
            act.What,
            act.When);

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(publication, Json), new UTF8Encoding(false));
        return publication;
    }
}
