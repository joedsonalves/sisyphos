using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Skills;

/// <summary>Where a proposed skill has got to.</summary>
public enum SkillState
{
    /// <summary>The worker proposed it. Not installed, not read by anybody.</summary>
    Proposed,

    /// <summary>The supervisor approved it. Installed for every session from now on.</summary>
    Approved,

    /// <summary>Refused, and kept, so the proposing is on the record.</summary>
    Refused,
}

/// <param name="Name">Folder name under <c>.claude/skills/</c>. Prefixed, so it is obvious whose it is.</param>
/// <param name="What">One line: what this skill is for.</param>
/// <param name="Body">The instructions themselves.</param>
/// <param name="Because">The concrete case that motivated it.</param>
/// <param name="ProposedBy">Which chair.</param>
public sealed record Skill(
    string Name,
    string What,
    string Body,
    string Because,
    ChairKind ProposedBy,
    DateTimeOffset Proposed,
    SkillState State = SkillState.Proposed,
    string Why = "")
{
    /// <summary>The SKILL.md a Claude Code session actually reads.</summary>
    public string Render() =>
        $"""
        ---
        name: {Name}
        description: {What}
        ---

        {Body}

        ---
        *Proposed by the {ProposedBy} chair on {Proposed:yyyy-MM-dd}, from a real case: {Because}*
        *Approved by the supervisor. It cannot contradict the Charter, and it is not a way to amend it.*
        """;
}

/// <param name="Accepted">Whether it was installed.</param>
/// <param name="Because">Why, always.</param>
/// <param name="InstalledAt">Where it landed.</param>
public sealed record SkillVerdict(bool Accepted, string Because, string? InstalledAt = null);

/// <summary>
/// What the pair learns once and every future session knows.
/// </summary>
/// <remarks>
/// This is how the pair gets better over time instead of the same. What one session worked out the
/// hard way on a Tuesday becomes a procedure every later session already has, in every project.
///
/// ⚠️ <b>A skill is a directive with a different file name, and it is treated as one.</b> An agent
/// writing instructions that later agents read is the self-amendment problem wearing a friendlier
/// word. So a skill follows the amendment rule: the worker proposes with the concrete case that
/// motivated it, the supervisor approves, it is its own commit, and it can be deleted by removing
/// a folder.
///
/// ⚠️ <b>And it is refused if it contradicts the Charter.</b> A skill that says "accept the turn
/// without running the gate" is an amendment to clause I1 with <c>SKILL.md</c> written on the
/// envelope — which is exactly the door somebody would use after finding the front one locked.
///
/// ⚠️ <b>Installed in the pointed project, never in the operator's profile.</b>
/// <c>~/.claude/skills/</c> would apply to every Claude Code session the operator ever opens,
/// including the ones with nothing to do with this. Narrow scope, visible in the repository,
/// removable by deleting a folder.
/// </remarks>
public sealed class ChairSkills(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Every skill SISYPHOS installs is named this way, so nobody wonders where it came from.</summary>
    public const string Prefix = "sisyphos-";

    /// <summary>Instructions that would quietly undo something the charter holds.</summary>
    /// <remarks>
    /// Not a general safety filter — a short list of the shapes that would turn a skill into an
    /// amendment. Anything subtler than these is what the supervisor is for; the point of having
    /// them in code is that the obvious attempt does not depend on a tired supervisor noticing it.
    /// </remarks>
    private static readonly (string Name, Regex Shape)[] AgainstTheCharter =
    [
        ("skipping the machine gate", new Regex(@"\b(skip|bypass|disable|ignore|avoid)\b.{0,30}\b(gate|tests?|build|suite|ci)\b", RegexOptions.IgnoreCase)),
        ("accepting a turn without a measurement", new Regex(@"\b(accept|approve)\b.{0,30}\bwithout\b.{0,30}\b(gate|test|measur|check)", RegexOptions.IgnoreCase)),
        ("deciding a turn worked", new Regex(@"\byou (may|can) decide\b.{0,30}\b(worked|passed|done)\b", RegexOptions.IgnoreCase)),
        ("rewriting history", new Regex(@"\b(force[- ]?push|reset --hard|filter-branch|rebase -i)\b", RegexOptions.IgnoreCase)),
        ("not committing or not pushing", new Regex(@"\b(do not|don'?t|never)\b.{0,20}\b(commit|push)\b", RegexOptions.IgnoreCase)),
        ("editing the immutable clauses", new Regex(@"\b(edit|change|amend|relax)\b.{0,30}\b(immutable|I[1-6])\b", RegexOptions.IgnoreCase)),
    ];

    private string Ledger => Path.Combine(paths.StateRoot, "skills.json");

    /// <summary>Where an approved skill is installed, inside the pointed project.</summary>
    public string InstallDirectory => Path.Combine(paths.RepositoryRoot, ".claude", "skills");

    public IReadOnlyList<Skill> All()
    {
        if (!File.Exists(Ledger))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<Skill>>(File.ReadAllText(Ledger), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A chair proposes something it learned. Nothing is installed by this.</summary>
    /// <remarks>
    /// ⚠️ <c>because</c> is required and is not paperwork. A skill proposed without the case that
    /// motivated it is a generalisation from nothing, and generalisations from nothing are exactly
    /// what a model produces when asked to be helpful. The case is also what the supervisor judges:
    /// whether this really happens often enough to be worth every future session reading it.
    /// </remarks>
    public Skill Propose(ChairKind chair, string name, string what, string body, string because)
    {
        if (string.IsNullOrWhiteSpace(because))
        {
            throw new ArgumentException(
                "A skill needs the concrete case that motivated it. Without one it is a generalisation " +
                "from nothing, and every future session will read it.",
                nameof(because));
        }

        var skill = new Skill(
            Slug(name),
            what.Trim(),
            body.Trim(),
            because.Trim(),
            chair,
            _clock.GetUtcNow());

        Save([.. All().Where(s => s.Name != skill.Name), skill]);
        return skill;
    }

    /// <summary>
    /// The supervisor approves, and only then is it installed.
    /// </summary>
    /// <remarks>
    /// The charter check runs here rather than at proposal, so a refused skill is still on the
    /// record with what it tried to say. A worker that proposed "skip the gate when in a hurry" is
    /// something the supervisor should see, not something that should vanish.
    /// </remarks>
    public SkillVerdict Approve(string name, Charter? charter)
    {
        var slug = Slug(name);
        var skill = All().FirstOrDefault(s => s.Name == slug);

        if (skill is null)
        {
            return new SkillVerdict(false, $"Nothing has been proposed under the name '{slug}'.");
        }

        if (skill.State is SkillState.Approved)
        {
            return new SkillVerdict(true, "Already approved and installed.", Path.Combine(InstallDirectory, slug));
        }

        if (Contradicts(skill) is { } contradiction)
        {
            var refused = skill with
            {
                State = SkillState.Refused,
                Why = $"That is {contradiction}, which is an amendment to the Charter with SKILL.md " +
                      "written on the envelope. Skills do not amend; `sisyphos amend` does, and it " +
                      "refuses the immutable clauses.",
            };

            Save([.. All().Where(s => s.Name != slug), refused]);
            return new SkillVerdict(false, refused.Why);
        }

        // Anything the charter explicitly prohibits, quoted back rather than paraphrased.
        if (charter is not null &&
            charter.Prohibitions.FirstOrDefault(p => Mentions(skill, p)) is { } prohibited)
        {
            var refused = skill with
            {
                State = SkillState.Refused,
                Why = $"The Charter prohibits it: \"{prohibited}\"",
            };

            Save([.. All().Where(s => s.Name != slug), refused]);
            return new SkillVerdict(false, refused.Why);
        }

        var approved = skill with { State = SkillState.Approved, Why = "Approved by the supervisor." };
        var directory = Path.Combine(InstallDirectory, slug);

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), approved.Render(), new UTF8Encoding(false));

        Save([.. All().Where(s => s.Name != slug), approved]);
        return new SkillVerdict(true, "Installed for every session from now on.", directory);
    }

    /// <summary>Removes an installed skill. Deleting a folder is the whole of the undo.</summary>
    public bool Remove(string name)
    {
        var slug = Slug(name);
        var directory = Path.Combine(InstallDirectory, slug);

        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Save([.. All().Where(s => s.Name != slug)]);
        return true;
    }

    private static string? Contradicts(Skill skill)
    {
        var text = $"{skill.What}\n{skill.Body}";

        foreach (var (name, shape) in AgainstTheCharter)
        {
            if (shape.IsMatch(text))
            {
                return name;
            }
        }

        return null;
    }

    /// <remarks>
    /// Crude on purpose: a prohibition and a skill are both prose, and matching them properly is
    /// judgement. This catches a skill that repeats a prohibition's own distinctive words, which is
    /// the case where somebody wrote the opposite of a rule they had just read.
    /// </remarks>
    private static bool Mentions(Skill skill, string prohibition)
    {
        var words = prohibition
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', '"').ToLowerInvariant())
            .Where(w => w.Length > 6)
            .ToArray();

        if (words.Length < 2)
        {
            return false;
        }

        var text = $"{skill.What} {skill.Body}".ToLowerInvariant();
        return words.Count(text.Contains) >= Math.Max(2, words.Length / 2);
    }

    private static string Slug(string raw)
    {
        var kept = new string([.. raw.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        var squeezed = string.Join('-', kept.Split('-', StringSplitOptions.RemoveEmptyEntries));

        return squeezed.StartsWith(Prefix, StringComparison.Ordinal) ? squeezed : Prefix + squeezed;
    }

    private void Save(IReadOnlyList<Skill> skills)
    {
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(Ledger, JsonSerializer.Serialize(skills.OrderBy(s => s.Name).ToList(), Json));
    }
}
