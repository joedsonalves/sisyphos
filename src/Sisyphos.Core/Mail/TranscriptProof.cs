using System.Text.Json;

using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Mail;

/// <summary>
/// Confirms a letter by finding it in the session's own transcript.
/// </summary>
/// <remarks>
/// ⚠️ <b>Keys pressed at a window is not the same claim as a prompt the session received</b>, and
/// the courier reported the first as the second until a real handoff proved the difference. On
/// 07/09/2026 a successor briefing was pasted into a chair opened seconds earlier and the Enter
/// after it was swallowed: the text sat in the prompt box, unsent, and the rotation was recorded as
/// complete. A successor seated, briefed on paper, and having read nothing.
///
/// This is the same lever as everywhere else in this codebase — the transcript is the one channel
/// that reports the session rather than the window. A prompt that arrived is a <c>user</c> entry
/// with text in it; anything else the window did is not.
///
/// ⚠️ It watches for <b>any</b> new prompt after the instant the letter went out, not for the
/// letter's own words. Matching the text would be stricter and would be wrong: the operator can
/// type into a chair at any moment, and treating their prompt as proof of ours is a small error
/// compared with the alternative — a courier that re-presses Enter for ever because the transcript
/// wrote the body in a shape the matcher did not expect.
/// </remarks>
public sealed class TranscriptProof(SisyphosHost host, CeilingWatch ceiling) : IDeliveryProof
{
    /// <summary>How many lines from the end to read. A new prompt is always at the very end.</summary>
    public int Tail { get; init; } = 40;

    public bool Landed(ChairKind chair, DateTimeOffset after)
    {
        if (host.ChairFor(chair).Current is not { } session)
        {
            return false;
        }

        ceiling.LearnBoth();

        if (ceiling.Trail.TranscriptFor(chair, session.Id) is not { } transcript)
        {
            // ⚠️ No transcript means no proof, and no proof must not read as delivered. It reads as
            // not-yet, which costs some extra presses of a key that is harmless to press.
            return false;
        }

        try
        {
            foreach (var line in File.ReadLines(transcript).TakeLast(Tail))
            {
                if (Prompt(line) is { } at && at > after)
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            // Written while read. Ordinary, and it only means "not confirmed this second".
        }

        return false;
    }

    /// <summary>When this line is a prompt the session received, or null when it is anything else.</summary>
    private static DateTimeOffset? Prompt(string line)
    {
        JsonElement entry;
        try
        {
            entry = JsonDocument.Parse(line).RootElement;
        }
        catch (JsonException)
        {
            return null;
        }

        if (!entry.TryGetProperty("type", out var type) || type.GetString() is not "user")
        {
            return null;
        }

        if (!entry.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        // A tool result is also a "user" entry. Only text is a prompt — otherwise every command the
        // session ran would confirm a delivery that never arrived.
        var spoken = content.ValueKind switch
        {
            JsonValueKind.String => true,
            JsonValueKind.Array => content.EnumerateArray().Any(
                part => part.ValueKind is JsonValueKind.Object && part.TryGetProperty("text", out _)),
            _ => false,
        };

        if (!spoken)
        {
            return null;
        }

        return entry.TryGetProperty("timestamp", out var stamp) &&
               DateTimeOffset.TryParse(stamp.GetString(), out var at)
            ? at
            : null;
    }
}
