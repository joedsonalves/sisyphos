using System.Text;
using System.Text.RegularExpressions;

namespace Sisyphos.Core.Safety;

/// <param name="Kind">What it looked like, in words the operator reads.</param>
/// <param name="Index">Where it starts in the text.</param>
/// <param name="Value">The secret itself. Never printed.</param>
public sealed record SecretFound(string Kind, int Index, string Value);

/// <param name="Text">The operator's words, with each secret replaced by where it was put.</param>
/// <param name="Files">Where each one was put, in the order they appeared.</param>
public sealed record SecretsSetAside(string Text, IReadOnlyList<string> Files);

/// <summary>
/// Finds what looks like a key in the operator's own words, and takes it out before those words go
/// anywhere a chair re-reads.
/// </summary>
/// <remarks>
/// ⚠️ <b>Clause I5 is about exactly this moment.</b> An order typed into the window becomes the
/// charter's objective, and the charter is read by every session of both chairs, pasted into every
/// briefing, for the life of the project. The operator said, on 24/09/2026, that for an exchange they
/// would "point at the file with the API, or put it in .env and explain the format" — a pointer, which
/// is the right shape. This is for the night they paste the key itself instead: the key goes to a file
/// under <c>.sisyphos\secrets</c>, which is git-ignored, and the objective carries the path. Nothing is
/// lost — the pair reads the file when it needs the key — and nothing is repeated.
///
/// ⚠️ <b>It errs towards finding.</b> A false positive costs one level of indirection: the value is
/// in a file, and the text says which. A false negative is a key in every briefing until the project
/// is deleted. So a long token with mixed case and digits is taken even when it might be something
/// else, and what is spared is only what is plainly not a key — a git hash, a UUID, a path, a word.
/// </remarks>
public static class Secrets
{
    private static readonly (string Kind, Regex Pattern)[] Shapes =
    [
        ("a private key", new Regex(
            @"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]+?-----END [A-Z ]*PRIVATE KEY-----",
            RegexOptions.CultureInvariant)),

        ("a value named like a secret", new Regex(
            @"(?i)\b[\w.-]*(api[_-]?key|apikey|secret|token|passw(or)?d|senha|private[_-]?key|access[_-]?key|passphrase)[\w.-]*\s*[:=]\s*[""']?(?<value>[^\s""']{8,})",
            RegexOptions.CultureInvariant)),

        ("a token with a known prefix", new Regex(
            @"(?<![\w-])(sk-(ant-)?[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,}|AIza[0-9A-Za-z_-]{35})",
            RegexOptions.CultureInvariant)),

        ("a long key-shaped token", new Regex(
            @"(?<![\w/\\.:-])[A-Za-z0-9+/_-]{32,}={0,2}(?![\w/\\.-])",
            RegexOptions.CultureInvariant)),
    ];

    /// <summary>Everything in the text that looks like a key, in the order it appears.</summary>
    public static IReadOnlyList<SecretFound> Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var found = new List<SecretFound>();

        foreach (var (kind, pattern) in Shapes)
        {
            foreach (Match match in pattern.Matches(text))
            {
                var group = match.Groups["value"] is { Success: true } named ? named : match.Groups[0];
                var value = group.Value;

                if (!Taken(kind, value) ||
                    found.Any(f => group.Index < f.Index + f.Value.Length && f.Index < group.Index + value.Length))
                {
                    continue;
                }

                found.Add(new SecretFound(kind, group.Index, value));
            }
        }

        return [.. found.OrderBy(f => f.Index)];
    }

    /// <summary>
    /// Writes each secret to its own file in <paramref name="folder"/> and puts the path where it was.
    /// </summary>
    /// <remarks>The folder is created only when there is something to put in it.</remarks>
    public static SecretsSetAside SetAside(string text, string folder)
    {
        var found = Find(text);
        if (found.Count == 0)
        {
            return new SecretsSetAside(text, []);
        }

        Directory.CreateDirectory(folder);

        // Numbered in the order they appear, so the first key the operator typed is secret-1.
        var put = new List<(SecretFound Secret, string File)>();
        foreach (var secret in found)
        {
            var file = NextFile(folder);
            File.WriteAllText(file, secret.Value, new UTF8Encoding(false));
            put.Add((secret, file));
        }

        // Replaced from the end, so every index found still points where it did.
        var kept = new StringBuilder(text);
        foreach (var (secret, file) in put.OrderByDescending(p => p.Secret.Index))
        {
            kept.Remove(secret.Index, secret.Value.Length);
            kept.Insert(
                secret.Index,
                $"[a secret, set aside by SISYPHOS: read it from \"{file}\" when you need it, and never copy it into code, a commit, a log or a message]");
        }

        return new SecretsSetAside(kept.ToString(), [.. put.Select(p => p.File)]);
    }

    /// <summary>What is plainly not a key, even though it matched the shape of one.</summary>
    private static bool Taken(string kind, string value)
    {
        if (kind == "a value named like a secret")
        {
            // A path or an address named "key_file" is a pointer, which is the shape the operator
            // was asked for. Taking it out would hide where the key is.
            // A number short of a real key is a setting — "token_limit: 100000000" — not a secret.
            return !(Regex.IsMatch(value, @"^([A-Za-z]:[\\/]|[.~]?[\\/]|https?://)", RegexOptions.CultureInvariant) ||
                     value.Contains('\\') ||
                     value.StartsWith('<') ||
                     value.StartsWith('$') ||
                     value.StartsWith('%') ||
                     (value.Length < 16 && value.All(char.IsAsciiDigit)));
        }

        if (kind != "a long key-shaped token")
        {
            return true;
        }

        var letters = value.Any(char.IsAsciiLetter);
        var digits = value.Any(char.IsAsciiDigit);
        var mixed = value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower);
        var hex = value.All(char.IsAsciiHexDigit);

        // A git hash is forty lower-case hex digits and a UUID is hex with dashes: both are named in
        // commits and logs every day, and neither opens anything. Long hex is kept, because an exchange
        // secret is often exactly that.
        if (hex)
        {
            return value.Length >= 48;
        }

        return letters && digits && mixed;
    }

    private static string NextFile(string folder)
    {
        for (var n = 1; ; n++)
        {
            var file = Path.Combine(folder, $"secret-{n}.txt");
            if (!File.Exists(file))
            {
                return file;
            }
        }
    }
}
