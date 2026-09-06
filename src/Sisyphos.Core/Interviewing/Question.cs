using Sisyphos.Core.Pair;

// Interviewing, not Interview: the type inside is Interview, and a namespace sharing its type's
// name is the C# collision that makes every consumer write Interview.Interview or an alias. Paid
// for twice in one day — see Delegation, which used to be Charter.
namespace Sisyphos.Core.Interviewing;

/// <summary>
/// One thing the pair needs to know and only the operator can answer.
/// </summary>
/// <remarks>
/// ⚠️ <see cref="WithoutAnAnswer"/> is not decoration and is not optional. A question that stops
/// the work hands the decision to somebody who is asleep, which is the single thing this product
/// exists to remove. Every question therefore arrives with what the session is going to do anyway,
/// and the operator's answer improves the next cycle rather than unblocking this one.
/// </remarks>
/// <param name="Number">Its number in the file. Stable: retiring Q7 does not renumber Q8.</param>
/// <param name="Title">The question itself, one line.</param>
/// <param name="Context">Why it is being asked, and what depends on the answer.</param>
/// <param name="WithoutAnAnswer">What the session decided to do in the meantime.</param>
/// <param name="AskedBy">Which chair asked, and which session.</param>
/// <param name="Answer">
/// The operator's words, exactly as typed, newlines and all. Null while unanswered.
/// </param>
public sealed record Question(
    int Number,
    string Title,
    string Context,
    string WithoutAnAnswer,
    string AskedBy,
    DateTimeOffset Asked,
    string? Answer = null)
{
    public string Id => $"Q{Number}";

    public bool IsAnswered => !string.IsNullOrWhiteSpace(Answer);

    /// <summary>
    /// The part SISYPHOS wrote, as one string, for checking that nobody else rewrote it.
    /// </summary>
    /// <remarks>
    /// The answer is deliberately not in here. The answer is the one part of this file that is
    /// supposed to change without the tool: that is what "the operator opens it and types" means.
    /// Everything else was written by SISYPHOS and changing it is somebody putting words in
    /// somebody else's mouth.
    /// </remarks>
    public string ToolWritten => string.Join('\u001f', Id, Title, Context, WithoutAnAnswer, AskedBy);

    public static Question New(
        int number,
        string title,
        string context,
        string withoutAnAnswer,
        ChairKind chair,
        string sessionId,
        DateTimeOffset asked) =>
        new(number, title.Trim(), context.Trim(), withoutAnAnswer.Trim(), $"the {chair} chair, {sessionId}", asked);
}
