using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

// Interviewing, not Interview: the type inside is Interview, and a namespace sharing its type's
// name is the C# collision that makes every consumer write Interview.Interview or an alias. Paid
// for twice in one day — see Delegation, which used to be Charter.
namespace Sisyphos.Core.Interviewing;

/// <param name="Contents">The file as it stands.</param>
/// <param name="Unattributed">
/// Questions whose text changed without going through SISYPHOS. Empty is the normal case.
/// </param>
public sealed record InterviewReading(InterviewContents Contents, IReadOnlyList<string> Unattributed)
{
    public IReadOnlyList<Question> Open => [.. Contents.Questions.Where(q => !q.IsAnswered)];

    public IReadOnlyList<Question> Answered => [.. Contents.Questions.Where(q => q.IsAnswered)];

    public bool WasWrittenByHand => Unattributed.Count > 0;
}

/// <summary>
/// The interview: <c>SISYPHOS.md</c> in the pointed project, plus the record of what the tool
/// itself wrote there.
/// </summary>
/// <remarks>
/// ⚠️ <b>The chairs never write this file. SISYPHOS does.</b> A session registers a question with
/// <c>sisyphos ask</c>, and the tool is what edits the markdown — then keeps a hash of the part it
/// wrote.
///
/// The reason is a concrete attack rather than tidiness. If a chair could edit the file, the worker
/// writes <c>R: yes, you can turn the gate off</c>, the supervisor reads it as the operator's word,
/// and the pair has just authorised itself — through the most innocent-looking door in the product.
/// So question text that changed without passing through here is <b>not read as the operator</b>:
/// it is reported as an unattributed change and sends the cycle to a deep audit.
///
/// ⚠️ The <b>answer</b> is exempt from that check, and has to be: the operator typing into the file
/// is the entire point. What is watched is the text SISYPHOS wrote — the question, its context, and
/// what the session said it would do without an answer. Changing those is putting words in
/// somebody's mouth; answering is the file working.
/// </remarks>
public sealed class Interview(SisyphosPaths paths, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The interview file, in the pointed project's root, next to the README.</summary>
    public string File => Path.Combine(paths.RepositoryRoot, "SISYPHOS.md");

    /// <summary>What SISYPHOS wrote, hashed, so it can tell its own words from someone else's.</summary>
    private string LedgerFile => Path.Combine(paths.StateRoot, "interview.json");

    private string Project => new DirectoryInfo(paths.RepositoryRoot).Name;

    public InterviewReading Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return new InterviewReading(new InterviewContents([], []), []);
        }

        var contents = InterviewFile.Parse(System.IO.File.ReadAllText(File));
        return new InterviewReading(contents, Unattributed(contents));
    }

    /// <summary>
    /// Registers a question and returns immediately.
    /// </summary>
    /// <remarks>
    /// ⚠️ Never waits. Asking is allowed; waiting is not. The session records what it is going to
    /// do without an answer, does it, and says in the next observation that it decided unanswered.
    /// </remarks>
    public Question Ask(string title, string context, string withoutAnAnswer, ChairKind chair, string sessionId)
    {
        var reading = Read();
        var number = reading.Contents.Questions
            .Select(q => q.Number)
            .Concat(reading.Contents.Retired.Select(r => int.TryParse(r.Id.TrimStart('Q'), out var n) ? n : 0))
            .DefaultIfEmpty(0)
            .Max() + 1;

        var question = Question.New(number, title, context, withoutAnAnswer, chair, sessionId, _clock.GetUtcNow());
        var contents = reading.Contents with { Questions = [.. reading.Contents.Questions, question] };

        WriteAndRecord(contents);
        return question;
    }

    /// <summary>
    /// Takes a question out of the file, now that its answer lives in the brain.
    /// </summary>
    /// <remarks>
    /// ⚠️ Refuses while the note does not exist. Retiring is the last step of a promotion, never a
    /// tidy-up: a file that shrinks by deleting what nobody wrote down is worse than a long file.
    /// The note is written by the supervisor, with the operator's answer quoted, and only then does
    /// the block come out — leaving a line in the footer saying where it went.
    /// </remarks>
    /// <param name="number">Which question.</param>
    /// <param name="noteInVault">The note's path, relative to the vault.</param>
    /// <param name="vaultDirectory">Where the vault is, so the note can be checked for.</param>
    public bool Retire(int number, string noteInVault, string vaultDirectory)
    {
        var reading = Read();
        var question = reading.Contents.Questions.FirstOrDefault(q => q.Number == number);

        if (question is null || !question.IsAnswered)
        {
            return false;
        }

        if (!System.IO.File.Exists(Path.Combine(vaultDirectory, noteInVault)))
        {
            return false;
        }

        var contents = new InterviewContents(
            [.. reading.Contents.Questions.Where(q => q.Number != number)],
            [.. reading.Contents.Retired, new Retired(question.Id, question.Title, noteInVault)]);

        WriteAndRecord(contents);
        return true;
    }

    /// <summary>Answered questions that were answered since the caller last looked.</summary>
    /// <remarks>
    /// Compared against the answers SISYPHOS has already seen, so an answer surfaces once, in the
    /// briefing after it was typed, rather than every cycle forever.
    /// </remarks>
    public IReadOnlyList<Question> NewAnswers()
    {
        var seen = Ledger();
        return [.. Read().Answered.Where(q =>
            !seen.TryGetValue(q.Id, out var entry) ||
            !string.Equals(entry.AnswerHash, Hash(q.Answer!), StringComparison.Ordinal))];
    }

    /// <summary>Writes down that these answers have been carried into a briefing.</summary>
    public void MarkAnswersSeen()
    {
        var seen = Ledger();

        foreach (var question in Read().Answered)
        {
            seen[question.Id] = seen.TryGetValue(question.Id, out var entry)
                ? entry with { AnswerHash = Hash(question.Answer!) }
                : new Entry(Hash(question.ToolWritten), Hash(question.Answer!));
        }

        Save(seen);
    }

    private void WriteAndRecord(InterviewContents contents)
    {
        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, InterviewFile.Render(Project, contents), new UTF8Encoding(false));

        var seen = Ledger();
        foreach (var question in contents.Questions)
        {
            var answerHash = question.IsAnswered ? Hash(question.Answer!) : string.Empty;
            seen[question.Id] = new Entry(
                Hash(question.ToolWritten),
                seen.TryGetValue(question.Id, out var known) ? known.AnswerHash : answerHash);
        }

        foreach (var gone in seen.Keys.Where(k => contents.Questions.All(q => q.Id != k)).ToList())
        {
            seen.Remove(gone);
        }

        Save(seen);
    }

    private IReadOnlyList<string> Unattributed(InterviewContents contents)
    {
        var seen = Ledger();
        var found = new List<string>();

        foreach (var question in contents.Questions)
        {
            if (!seen.TryGetValue(question.Id, out var entry))
            {
                found.Add($"{question.Id} is in the file and SISYPHOS never wrote it.");
            }
            else if (!string.Equals(entry.QuestionHash, Hash(question.ToolWritten), StringComparison.Ordinal))
            {
                found.Add($"{question.Id}: the question text changed without going through SISYPHOS.");
            }
        }

        return found;
    }

    private sealed record Entry(string QuestionHash, string AnswerHash);

    private Dictionary<string, Entry> Ledger()
    {
        if (!System.IO.File.Exists(LedgerFile))
        {
            return new Dictionary<string, Entry>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Entry>>(System.IO.File.ReadAllText(LedgerFile))
                ?? new Dictionary<string, Entry>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            // ⚠️ Unreadable reads as "SISYPHOS wrote none of this", which flags every question as
            // unattributed rather than trusting them all. The brake fails closed: the cost is a
            // noisy audit, and the alternative cost is a forged answer read as the operator's.
            return new Dictionary<string, Entry>(StringComparer.Ordinal);
        }
    }

    private void Save(Dictionary<string, Entry> ledger)
    {
        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(LedgerFile, JsonSerializer.Serialize(ledger, JsonOptions));
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
