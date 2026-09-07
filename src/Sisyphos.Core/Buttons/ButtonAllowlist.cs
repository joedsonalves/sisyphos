using System.Text.Json;
using System.Text.RegularExpressions;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Buttons;

/// <summary>Why a command may or may not be run without the operator clicking.</summary>
/// <param name="Allowed">Whether it may.</param>
/// <param name="Because">The reason, always. A refusal with no reason teaches nothing.</param>
/// <param name="MatchedRule">Which rule allowed it, when one did.</param>
public sealed record AllowlistVerdict(bool Allowed, string Because, string? MatchedRule = null)
{
    public static AllowlistVerdict No(string because) => new(false, because);
}

/// <summary>
/// Which commands an agent may have run without a human clicking anything.
/// </summary>
/// <remarks>
/// ⚠️ <b>It fails closed in every direction, and the directions are the specification.</b> Absent,
/// unreadable, malformed, empty, or containing a bare <c>*</c> — every one of those means <b>no
/// auto-invocation at all</b>, not "allow everything" and not "allow what parsed".
///
/// The reason is the sentence this whole class exists for: <b>a tool that opens up when its policy
/// is corrupt is worse than one with no policy, because the operator believes there is a policy.</b>
/// A missing file is indistinguishable from a deleted one, and a malformed one is
/// indistinguishable from a truncated write — in both cases the safe reading is that nobody has
/// authorised anything.
///
/// ⚠️ <b><c>*</c> alone is rejected rather than honoured</b>, and this is the case that looks like
/// over-caution and is not. "Allow everything" is not a policy an operator writes on purpose in a
/// file they rarely read; it is what a wildcard turns into after the third time somebody widened a
/// rule to unblock a run. Refusing it means the widening has to be written out, command by command,
/// which is exactly the friction that keeps the list honest.
/// </remarks>
public sealed class ButtonAllowlist
{
    private readonly IReadOnlyList<Regex> _rules;

    private ButtonAllowlist(IReadOnlyList<Regex> rules, IReadOnlyList<string> patterns, string why)
    {
        _rules = rules;
        Patterns = patterns;
        Why = why;
    }

    /// <summary>An allowlist that permits nothing. Every failure resolves to this.</summary>
    public static ButtonAllowlist Nothing(string why) => new([], [], why);

    /// <summary>The patterns in force, for the operator to read on screen.</summary>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>Why the list is what it is — especially when it is empty.</summary>
    public string Why { get; }

    public bool AllowsAnything => _rules.Count > 0;

    /// <summary>Loads the list, resolving every kind of failure to "nothing is allowed".</summary>
    public static ButtonAllowlist Load(SisyphosPaths paths)
    {
        var file = paths.AllowlistFile;

        if (!File.Exists(file))
        {
            return Nothing(
                "There is no allowlist file, so nothing runs without the operator clicking. " +
                "Absence is not permission.");
        }

        List<string>? patterns;
        try
        {
            patterns = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file));
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return Nothing(
                "The allowlist could not be read, so nothing runs without the operator clicking. " +
                "An unreadable policy is indistinguishable from a deleted one.");
        }

        if (patterns is not { Count: > 0 })
        {
            return Nothing("The allowlist is empty, so nothing runs without the operator clicking.");
        }

        // ⚠️ A bare wildcard voids the whole list rather than only itself. Honouring the other
        // rules while quietly dropping the "*" would leave an operator believing their list is
        // narrower than what they wrote, which is the worst of both.
        if (patterns.Any(p => p.Trim() is "*" or ".*" or "**"))
        {
            return Nothing(
                "The allowlist contains a bare '*', which is refused. Allow-everything is not a " +
                "policy somebody writes on purpose in a file they rarely read — it is what a " +
                "wildcard becomes after the third time a rule was widened to unblock a run. " +
                "Nothing runs without the operator clicking until it is written out command by command.");
        }

        var rules = new List<Regex>();
        foreach (var pattern in patterns)
        {
            try
            {
                rules.Add(new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)));
            }
            catch (ArgumentException)
            {
                // ⚠️ One bad pattern voids the list. Skipping it and keeping the rest would apply a
                // policy the operator never wrote, and the one they did write would be missing
                // exactly the rule they got wrong — which is where the interesting command is.
                return Nothing(
                    $"The allowlist contains a pattern that is not a valid expression ('{pattern}'), " +
                    "so nothing runs without the operator clicking. A policy that is half-applied is " +
                    "not the policy anybody wrote.");
            }
        }

        return new ButtonAllowlist(rules, patterns, $"{rules.Count} rule(s) in force.");
    }

    /// <summary>Whether this command may run without a click.</summary>
    /// <remarks>
    /// ⚠️ Matched against the whole command line as the agent asked for it, never against a parsed
    /// or normalised form. Normalising is where an allowlist gets defeated: a rule written for
    /// <c>docker ps</c> that also matches <c>docker ps; rm -rf /</c> is a rule that authorised
    /// something nobody read.
    /// </remarks>
    public AllowlistVerdict Check(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return AllowlistVerdict.No("There is no command to check.");
        }

        // A command that chains is never auto-invoked, whatever the rules say. The rule was written
        // for one command and this is two, and the second one is the one nobody reviewed.
        if (Chains(commandLine) is { } chain)
        {
            return AllowlistVerdict.No(
                $"The command chains with '{chain}', so it is more than one command. An allowlist " +
                "rule was written for one, and the second is the one nobody read. The operator clicks.");
        }

        foreach (var rule in _rules)
        {
            if (rule.IsMatch(commandLine))
            {
                return new AllowlistVerdict(true, $"Allowed by '{rule}'.", rule.ToString());
            }
        }

        return AllowlistVerdict.No(
            _rules.Count == 0
                ? Why
                : "No allowlist rule matches this command, so the operator clicks.");
    }

    private static string? Chains(string commandLine)
    {
        foreach (var token in (string[])["&&", "||", ";", "|", "`", "$(", "\n"])
        {
            if (commandLine.Contains(token, StringComparison.Ordinal))
            {
                return token == "\n" ? "a newline" : token;
            }
        }

        return null;
    }
}
