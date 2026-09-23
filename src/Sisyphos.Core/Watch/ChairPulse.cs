using System.Text.Json;

using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;

namespace Sisyphos.Core.Watch;

/// <param name="Measured">False when no transcript is tied to this chair yet.</param>
/// <param name="LastSaid">The last thing the session said, as text.</param>
/// <param name="Waiting">True when it asked a question and stopped, waiting for a person.</param>
/// <param name="Wall">The quota wall it hit, if it hit one.</param>
/// <param name="WallAt">
/// When the wall was announced.
/// </param>
/// <remarks>
/// ⚠️ <c>WallAt</c> is what keeps a wall from being parked for twice. The notice stays in the
/// transcript for ever, so every sweep goes on finding it — and a park recorded again each time
/// resets its own "already told this chair" marker, which is a pair parked for ever by the very
/// thing meant to bring it back.
/// </remarks>
public sealed record Pulse(
    bool Measured,
    string LastSaid,
    bool Waiting,
    QuotaSignal Wall,
    DateTimeOffset? WallAt = null,
    IReadOnlyList<SeenCommand>? Commands = null)
{
    public static Pulse None { get; } = new(false, string.Empty, false, QuotaSignal.None);

    /// <summary>Commands the session ran in its own shell, read from the transcript. Never empty-null.</summary>
    public IReadOnlyList<SeenCommand> Ran => Commands ?? [];
}

/// <summary>A command a chair ran, as its own transcript recorded it.</summary>
/// <param name="Command">The command line, verbatim.</param>
/// <param name="At">When the transcript says it was issued.</param>
public sealed record SeenCommand(string Command, DateTimeOffset At);

/// <summary>
/// Reads a chair's own transcript for the things the session cannot report about itself.
/// </summary>
/// <remarks>
/// ⚠️ <b>This exists because of a five and a half hour hole measured on 07/09/2026.</b> Both chairs
/// hit the account's rolling limit at 08:26 and were told "You've hit your session limit — resets
/// 11:50am". The reset came and went. At 13:57 the tool still said <c>"Not parked. Work."</c>, the
/// worker's turn had been open for 5h44m, and the only thing that had happened in all that time was
/// two letters to a supervisor that had itself stopped to ask the operator a question.
///
/// Two separate assumptions failed, and both are the same assumption:
///
/// <list type="bullet">
///   <item><b>The quota wall arrived through the bridge</b> — a session ran <c>sisyphos quota</c> to
///   report it. But the session that hit the wall is precisely the one that cannot run anything.
///   The report had to come from somewhere the blocked session is not needed.</item>
///   <item><b>A chair that asks and waits</b> is invisible. It is not quiet because it is thinking;
///   it is quiet because it handed the decision to somebody who is asleep, which is the single
///   thing this product exists to remove. From outside, "thinking hard" and "waiting for a human"
///   look identical — unless you read the transcript, where they do not look alike at all.</item>
/// </list>
///
/// The transcript is the one channel that keeps working when the session cannot act: Claude Code
/// writes it continuously, and SISYPHOS already knows which one belongs to which chair.
/// </remarks>
public sealed class ChairPulse(SisyphosHost host, CeilingWatch ceiling)
{
    /// <summary>How many lines from the end to read. The wall and the question are always recent.</summary>
    public int Tail { get; init; } = 60;

    public Pulse Read(ChairKind chair, string? home = null)
    {
        if (host.ChairFor(chair).Current is not { } session)
        {
            return Pulse.None;
        }

        ceiling.LearnBoth(home);

        if (ceiling.Trail.TranscriptFor(chair, session.Id) is not { } transcript)
        {
            return Pulse.None;
        }

        string[] lines;
        try
        {
            lines = File.ReadLines(transcript).TakeLast(Tail).ToArray();
        }
        catch (IOException)
        {
            // Being written while being read is the ordinary case, not a failure.
            return Pulse.None;
        }

        var said = new List<(string Text, DateTimeOffset At)>();
        var ran = new List<SeenCommand>();
        var asked = false;

        foreach (var line in lines)
        {
            JsonElement entry;
            try
            {
                entry = JsonDocument.Parse(line).RootElement;
            }
            catch (JsonException)
            {
                continue;
            }

            if (!entry.TryGetProperty("type", out var type))
            {
                continue;
            }

            var kind = type.GetString();
            if (kind is not ("assistant" or "user"))
            {
                continue;
            }

            // ⚠️ A tool result from the user side clears the waiting flag, because a question that
            // was answered is not a chair standing still. Only a question with nothing after it
            // means nobody came.
            if (kind is "user")
            {
                asked = false;
                continue;
            }

            foreach (var part in Parts(entry))
            {
                if (part.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } spoken)
                {
                    said.Add((spoken, When(entry)));
                    asked = false;
                }

                if (part.TryGetProperty("name", out var name) &&
                    string.Equals(name.GetString(), "AskUserQuestion", StringComparison.Ordinal))
                {
                    asked = true;
                }

                // ⚠️ What the session ran in its own shell, read here rather than reported. The
                // destructive-git wire used to see only commands a chair chose to post to the
                // bridge — and the command that most needs seeing is the one a session in trouble
                // is least inclined to mention. Measured 07/09/2026: the wire that guards I4 was, on
                // the watching side, resting on the word of the thing being watched.
                if (Shell(part) is { } command)
                {
                    ran.Add(new SeenCommand(command, When(entry)));
                }
            }
        }

        var lastSaid = said.Count == 0 ? string.Empty : said[^1].Text;

        // ⚠️ Backwards through everything recent, not only the last thing said: Claude Code prints
        // the limit notice and then keeps writing — a summary, a title, bookkeeping — and a check
        // that reads only the final line loses the notice within seconds of it arriving.
        //
        // ⚠️ And each line is read against ITS OWN timestamp, never against now. "Resets 11:50am"
        // read at 08:26 means later this morning; the same sentence read out of the transcript at
        // 14:00 means 11:50 TOMORROW, because that is the next time it is 11:50. One stale line
        // would park the pair for a day, and the park would look perfectly well reasoned.
        var wall = QuotaSignal.None;
        DateTimeOffset? wallAt = null;

        for (var i = said.Count - 1; i >= 0; i--)
        {
            wall = QuotaDetector.Inspect(said[i].Text, said[i].At);
            if (wall.Exhausted)
            {
                wallAt = said[i].At;
                break;
            }
        }

        return new Pulse(true, lastSaid, asked, wall, wallAt, ran);
    }

    /// <summary>
    /// When this chair's transcript was last written, which is the heartbeat nobody has to report.
    /// </summary>
    /// <remarks>
    /// ⚠️ The silence wire used to be the age of the turn with a different name. Measured
    /// 07/09/2026: <c>gone-quiet</c> fired five times in twenty minutes over a worker that had saved
    /// two files forty-five seconds earlier, each time claiming a silence equal to the turn's age to
    /// the minute — because nothing in production ever recorded activity. Claude Code writes the
    /// transcript as the session works, so its modification time is a beat measured by the tool
    /// and owed to nobody's goodwill.
    ///
    /// Only a stat, never a read: this is asked on every sweep.
    /// </remarks>
    public DateTimeOffset? LastWritten(ChairKind chair)
    {
        if (host.ChairFor(chair).Current is not { } session ||
            ceiling.Trail.TranscriptFor(chair, session.Id) is not { } transcript)
        {
            return null;
        }

        try
        {
            var file = new FileInfo(transcript);
            return file.Exists ? new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The command line of a shell tool call, or null for anything else.</summary>
    private static string? Shell(JsonElement part) =>
        part.TryGetProperty("type", out var type) &&
        string.Equals(type.GetString(), "tool_use", StringComparison.Ordinal) &&
        part.TryGetProperty("name", out var name) &&
        name.GetString() is "Bash" or "PowerShell" &&
        part.TryGetProperty("input", out var input) &&
        input.ValueKind is JsonValueKind.Object &&
        input.TryGetProperty("command", out var command) &&
        command.ValueKind is JsonValueKind.String &&
        command.GetString() is { Length: > 0 } line
            ? line
            : null;

    /// <summary>When the line was written, as the transcript recorded it.</summary>
    private DateTimeOffset When(JsonElement entry) =>
        entry.TryGetProperty("timestamp", out var stamp) &&
        DateTimeOffset.TryParse(stamp.GetString(), out var at)
            ? at
            : host.Clock.GetUtcNow();

    private static IEnumerable<JsonElement> Parts(JsonElement entry)
    {
        if (!entry.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        return content.EnumerateArray().Where(part => part.ValueKind is JsonValueKind.Object);
    }
}
