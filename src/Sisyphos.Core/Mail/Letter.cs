using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Mail;

/// <summary>Who is speaking in a delivered message.</summary>
public enum LetterKind
{
    /// <summary>The other chair. Delivered word for word, with nothing added.</summary>
    FromChair,

    /// <summary>
    /// A fact SISYPHOS measured. Delivered labelled as the tool's, never folded into the other
    /// chair's speech.
    /// </summary>
    /// <remarks>
    /// ⚠️ This distinction is the product, not formatting. A gate reading presented inside the
    /// supervisor's message reads to the worker as the supervisor's judgement, and the whole
    /// design rests on the worker being able to tell a measurement from an opinion — the one
    /// event that escalates straight to a deep audit is an agent's claim disagreeing with a
    /// machine reading, and that comparison is impossible if the two arrive as one voice.
    /// </remarks>
    FromTool,
}

/// <summary>One message from one chair to the other.</summary>
/// <param name="Id">Sequence number, for the copy SISYPHOS keeps.</param>
/// <param name="From">Who wrote it. For a tool fact, the chair it is about.</param>
/// <param name="To">Whose window it is typed into.</param>
/// <param name="Kind">Whether this is the other chair speaking or the tool reporting.</param>
/// <param name="Body">The text, exactly as written. Never edited, never summarised.</param>
public sealed record Letter(
    string Id,
    ChairKind From,
    ChairKind To,
    LetterKind Kind,
    string Body,
    DateTimeOffset Written)
{
    /// <summary>
    /// What actually gets typed into the window.
    /// </summary>
    /// <remarks>
    /// SISYPHOS is a postman, not an editor: a chair's words go through untouched, with no header,
    /// no footer and no summary. The only thing it ever adds is a label around its own facts, and
    /// that label is there so nobody can mistake them for the other chair's.
    /// </remarks>
    public string Rendered => Kind switch
    {
        LetterKind.FromTool =>
            $"[SISYPHOS measured, about the {From} chair, {Written:u}]" + Environment.NewLine + Body,
        _ => Body,
    };
}
