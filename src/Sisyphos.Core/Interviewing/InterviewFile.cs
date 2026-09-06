using System.Text;
using System.Text.RegularExpressions;

// Interviewing, not Interview: the type inside is Interview, and a namespace sharing its type's
// name is the C# collision that makes every consumer write Interview.Interview or an alias. Paid
// for twice in one day — see Delegation, which used to be Charter.
namespace Sisyphos.Core.Interviewing;

/// <param name="Id">The question that was retired.</param>
/// <param name="Title">What it asked, kept so the footer still reads as something.</param>
/// <param name="Note">Where the answer went to live, relative to the vault.</param>
public sealed record Retired(string Id, string Title, string Note);

/// <param name="Questions">Open and answered, in file order.</param>
/// <param name="Retired">The footer: what was promoted into the brain, and where.</param>
public sealed record InterviewContents(IReadOnlyList<Question> Questions, IReadOnlyList<Retired> Retired);

/// <summary>
/// Reads and writes <c>SISYPHOS.md</c> — the file where the loop asks and the operator answers.
/// </summary>
/// <remarks>
/// The rule the whole format rests on: <b>an empty <c>R:</c> is an open question, and an <c>R:</c>
/// with text under it is an answer.</b> No checkbox, no command. The operator opens the file,
/// types, saves.
///
/// ⚠️ <b>Everything between the <c>R:</c> and the next question is the answer</b> — blank lines,
/// indentation, bullet points, pasted paragraphs and all. The parser does not stop at the first
/// empty line, and it does not tidy anything, because a long answer pasted from somewhere else is
/// the ordinary case rather than the exotic one, and an answer read half-way is worse than no
/// answer: it is confidently wrong.
///
/// ⚠️ The one collision that survives: an answer containing a line that itself starts with
/// <c>## Q</c> followed by digits would be read as the start of the next question. It is narrow —
/// the operator would have to paste this file into itself — and the symptom, an answer cut in
/// half, is exactly the kind of bug that passes the tests and lies. It is written down here rather
/// than pretended away.
/// </remarks>
public static class InterviewFile
{
    public const string AnswerMarker = "R:";
    public const string RetiredHeading = "Retired";
    private const string AskedPrefix = "*Asked by ";
    private const string WithoutPrefix = "**Without an answer:**";

    private static readonly Regex QuestionHeading = new(
        @"^##\s+Q(?<number>\d+)\s*(?:·\s*(?<title>.*))?$",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(2));

    public static InterviewContents Parse(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var questions = new List<Question>();
        var retired = new List<Retired>();

        var block = new List<string>();
        Match? heading = null;
        var inRetired = false;

        void Close()
        {
            if (heading is not null)
            {
                questions.Add(ReadQuestion(heading, block));
            }

            heading = null;
            block.Clear();
        }

        foreach (var line in lines)
        {
            var match = QuestionHeading.Match(line);
            if (match.Success)
            {
                Close();
                inRetired = false;
                heading = match;
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                inRetired = line[3..].Trim().Equals(RetiredHeading, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (heading is not null)
            {
                block.Add(line);
            }
            else if (inRetired && ReadRetired(line) is { } entry)
            {
                retired.Add(entry);
            }
        }

        Close();
        return new InterviewContents(questions, retired);
    }

    public static string Render(string project, InterviewContents contents)
    {
        var text = new StringBuilder();
        text.AppendLine($"# SISYPHOS · questions about {project}");
        text.AppendLine();
        text.AppendLine("The pair asks here; you answer when you can. **An empty `R:` is an open question.**");
        text.AppendLine("Write under it and save — that is the whole of it. Your answer can be as long as you");
        text.AppendLine("like: everything between the `R:` and the next question is yours, line breaks included.");
        text.AppendLine();
        text.AppendLine("Nothing here blocks the work. Each question says what the session decided to do without");
        text.AppendLine("an answer, so yours improves the next cycle rather than unblocking this one.");
        text.AppendLine();

        foreach (var question in contents.Questions)
        {
            text.AppendLine($"## {question.Id} · {question.Title}");
            text.AppendLine();
            text.AppendLine($"{AskedPrefix}{question.AskedBy}, on {question.Asked:yyyy-MM-dd}.*");
            text.AppendLine();
            text.AppendLine(question.Context);
            text.AppendLine();
            text.AppendLine($"{WithoutPrefix} {question.WithoutAnAnswer}");
            text.AppendLine();
            text.AppendLine(question.IsAnswered ? $"{AnswerMarker} {question.Answer}" : AnswerMarker);
            text.AppendLine();
        }

        if (contents.Retired.Count > 0)
        {
            text.AppendLine($"## {RetiredHeading}");
            text.AppendLine();
            text.AppendLine("Answered, used, and promoted into the brain. The note is where the answer lives now.");
            text.AppendLine();

            foreach (var entry in contents.Retired)
            {
                text.AppendLine($"- **{entry.Id}** {entry.Title} → `{entry.Note}`");
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    private static Question ReadQuestion(Match heading, List<string> block)
    {
        var number = int.Parse(heading.Groups["number"].Value);
        var title = heading.Groups["title"].Success ? heading.Groups["title"].Value.Trim() : string.Empty;

        var askedBy = string.Empty;
        var asked = DateTimeOffset.MinValue;
        var without = string.Empty;
        var context = new List<string>();
        string? answer = null;
        var answerLines = new List<string>();

        foreach (var line in block)
        {
            if (answer is not null)
            {
                answerLines.Add(line);
                continue;
            }

            if (line.StartsWith(AnswerMarker, StringComparison.Ordinal))
            {
                answer = line[AnswerMarker.Length..].TrimStart();
                continue;
            }

            if (line.StartsWith(AskedPrefix, StringComparison.Ordinal))
            {
                var body = line[AskedPrefix.Length..].TrimEnd('*', '.', ' ');
                var on = body.LastIndexOf(", on ", StringComparison.Ordinal);
                if (on >= 0)
                {
                    askedBy = body[..on];
                    _ = DateTimeOffset.TryParse(body[(on + 5)..], out asked);
                }
                else
                {
                    askedBy = body;
                }

                continue;
            }

            if (line.StartsWith(WithoutPrefix, StringComparison.Ordinal))
            {
                without = line[WithoutPrefix.Length..].Trim();
                continue;
            }

            context.Add(line);
        }

        if (answer is not null && answerLines.Count > 0)
        {
            // Joined back with the line breaks the operator typed. Trimmed only at the ends, where
            // the trailing blank line before the next heading is the file's, not theirs.
            answer = string.Join(Environment.NewLine, [answer, .. answerLines]).Trim();
        }

        return new Question(
            number,
            title,
            string.Join(Environment.NewLine, context).Trim(),
            without,
            askedBy,
            asked,
            string.IsNullOrWhiteSpace(answer) ? null : answer);
    }

    private static Retired? ReadRetired(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith("- **", StringComparison.Ordinal))
        {
            return null;
        }

        var close = trimmed.IndexOf("**", 4, StringComparison.Ordinal);
        var arrow = trimmed.LastIndexOf("→", StringComparison.Ordinal);
        if (close < 0 || arrow < 0 || arrow < close)
        {
            return null;
        }

        return new Retired(
            trimmed[4..close],
            trimmed[(close + 2)..arrow].Trim(),
            trimmed[(arrow + 1)..].Trim().Trim('`'));
    }
}
