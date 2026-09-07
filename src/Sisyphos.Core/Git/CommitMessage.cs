using System.Text;
using System.Text.RegularExpressions;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Git;

/// <summary>
/// Turns a finished cycle into the commit message the operator will read next morning.
/// </summary>
/// <remarks>
/// English, first person, as the operator — the same voice the rest of their history is in. No
/// tool trailer: no <c>Co-Authored-By</c>, no session link. That is the operator's standing rule
/// about their own history, and it is followed here for the same reason it is followed by hand.
///
/// ⚠️ <b>The worker's words go in verbatim, and that means an agent is writing into the operator's
/// git history.</b> Two things are done about it, and a third is deliberately not.
///
/// <b>Trailer-shaped lines are stripped.</b> A line like <c>Co-Authored-By: someone</c> inside an
/// envelope field would become a real trailer on a real commit, attributed to whoever the text
/// named. Git does not care where in the message it came from — it parses the end of the body — so
/// an agent could sign the operator's commit as somebody else by typing a sentence.
///
/// <b>Control characters and comment markers are removed.</b> A leading <c>#</c> is a comment to
/// git and would silently delete the line.
///
/// <b>Nothing is fenced.</b> A commit message full of UNTRUSTED markers is unreadable, and this
/// text is not being handed to a model — it is being handed to a person reading `git log`. The
/// protection here is that it cannot become metadata, not that it is quarantined as prose.
/// </remarks>
public static class CommitMessage
{
    /// <summary>Git's soft limit for a subject line, and the one every tool wraps at.</summary>
    public const int SubjectLimit = 72;

    private static readonly Regex TrailerShaped = new(
        @"^\s*[A-Za-z][A-Za-z-]{2,40}:\s*\S",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(2));

    public static string Compose(Dossier dossier, Verdict verdict)
    {
        var text = new StringBuilder();
        text.AppendLine(Subject(dossier.Envelope.Did));
        text.AppendLine();

        if (Clean(dossier.Envelope.Why) is { Length: > 0 } why)
        {
            text.AppendLine(Wrap(why));
            text.AppendLine();
        }

        if (Clean(verdict.Why) is { Length: > 0 } said)
        {
            text.AppendLine(Wrap(said));
            text.AppendLine();
        }

        if (Clean(dossier.Envelope.Unsure) is { Length: > 0 } unsure && !dossier.Envelope.LeftNothingUnsure)
        {
            text.AppendLine(Wrap("What I could not settle: " + unsure));
            text.AppendLine();
        }

        // The measured part, last and plainly labelled. It is the only part of this message nobody
        // wrote — and the only part that is a fact rather than an account.
        text.AppendLine(Facts(dossier));

        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>
    /// The first line: what changed, short enough that `git log --oneline` stays readable.
    /// </summary>
    /// <remarks>
    /// Cut at a word boundary rather than mid-word, and never with an ellipsis — a subject that
    /// ends in "…" tells the reader something was lost without telling them what, and the body has
    /// it anyway.
    /// </remarks>
    public static string Subject(string did)
    {
        var line = Clean(did).ReplaceLineEndings(" ").Split("  ", StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            ?? string.Empty;

        // A full stop at the end of a subject is noise in every git log ever printed.
        line = line.TrimEnd('.', ' ');

        if (line.Length == 0)
        {
            return "Record a cycle whose envelope said nothing about what changed";
        }

        if (line.Length <= SubjectLimit)
        {
            return line;
        }

        var cut = line.LastIndexOf(' ', SubjectLimit - 1);
        return cut > 20 ? line[..cut] : line[..SubjectLimit];
    }

    private static string Facts(Dossier dossier)
    {
        var gate = dossier.Gate.MeasuredAnything
            ? dossier.Gate.Passed ? "the gate passed" : "the gate FAILED"
            : "no gate step is configured, so nothing was verified by machine";

        var flags = dossier.Flags.Count == 0
            ? string.Empty
            : Environment.NewLine + "Flagged: " + string.Join(", ", dossier.Flags.Select(f => f.Name)) + ".";

        return
            $"Measured by SISYPHOS on cycle {dossier.Turn.CycleNumber}: {gate}, " +
            $"{dossier.Repo.Files.Count} file(s) changed, +{dossier.Repo.Added} -{dossier.Repo.Removed}. " +
            $"Judged at {dossier.RungUsed}." + flags;
    }

    /// <summary>Strips what must not survive into git metadata.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var kept = new List<string>();

        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = new string([.. raw.Where(c => !char.IsControl(c) || c == '\t')]).TrimEnd();

            // ⚠️ A trailer-shaped line anywhere in an agent's text becomes a real trailer on the
            // operator's commit. That is how an agent signs somebody else's name to their history
            // by writing a sentence.
            if (TrailerShaped.IsMatch(line))
            {
                continue;
            }

            // A leading # is a comment to git, which would delete the line without telling anybody.
            kept.Add(line.TrimStart().StartsWith('#') ? line.TrimStart().TrimStart('#').Trim() : line);
        }

        return string.Join(Environment.NewLine, kept).Trim();
    }

    private static string Wrap(string text, int width = 76)
    {
        var lines = new List<string>();

        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (paragraph.Length <= width)
            {
                lines.Add(paragraph);
                continue;
            }

            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }

                line.Append(line.Length > 0 ? " " : string.Empty).Append(word);
            }

            if (line.Length > 0)
            {
                lines.Add(line.ToString());
            }
        }

        return string.Join(Environment.NewLine, lines);
    }
}
