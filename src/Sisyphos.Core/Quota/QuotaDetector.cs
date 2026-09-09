using System.Globalization;
using System.Text.RegularExpressions;

namespace Sisyphos.Core.Quota;

/// <summary>Which wall was hit, because the answer to each is different.</summary>
public enum QuotaKind
{
    None,

    /// <summary>The rolling few-hour window. Hours away, and the loop simply waits.</summary>
    RollingWindow,

    /// <summary>The weekly allowance. Days away, and the loop parks and says so out loud.</summary>
    Weekly,

    /// <summary>A limit was recognised and its shape was not. Treated as the shorter one.</summary>
    Unknown,
}

/// <param name="Kind">Which wall.</param>
/// <param name="Phrase">The text that said so, kept verbatim for the operator to read.</param>
/// <param name="ResetsAt">When it reopens, when the message said.</param>
public sealed record QuotaSignal(QuotaKind Kind, string Phrase, DateTimeOffset? ResetsAt)
{
    public static QuotaSignal None { get; } = new(QuotaKind.None, string.Empty, null);

    public bool Exhausted => Kind is not QuotaKind.None;
}

/// <summary>
/// Tells "I have no more ideas" apart from "I have no more tokens".
/// </summary>
/// <remarks>
/// Inherited whole from RolloutLoud, and the reason is unchanged: from the outside these look
/// identical — the session stops mid-work and the turn produces nothing — and treating them the
/// same is expensive in both directions. Restarting into a spent quota burns turns against a wall
/// until something declares the setup broken, which is the wrong diagnosis and abandons a run that
/// was going fine. Waiting on a genuine dead end wastes the night doing nothing.
///
/// ⚠️ What is new here is the <b>weekly</b> wall, and it is not the same problem wearing a bigger
/// number. A rolling window reopens in hours, so waiting is obviously right. A weekly one can be
/// days away, and a loop that quietly sleeps for four days looks exactly like a loop that died —
/// so a weekly wall is parked, written to disk, and said out loud to the operator, who is the only
/// one who can decide whether four days of waiting is what they wanted.
/// </remarks>
public static class QuotaDetector
{
    /// <summary>Added to a parsed reset time. A window that opens "at 3pm" is not reliably open at 3pm.</summary>
    public static TimeSpan Grace { get; } = TimeSpan.FromMinutes(2);

    /// <summary>Used when the limit is recognised but no reset time is given.</summary>
    public static TimeSpan BlindWait { get; } = TimeSpan.FromMinutes(30);

    /// <summary>A weekly wall with no stated reset. Long, because guessing short means hammering.</summary>
    public static TimeSpan BlindWeeklyWait { get; } = TimeSpan.FromHours(6);

    private static readonly (QuotaKind Kind, string Pattern)[] Walls =
    [
        // The weekly ones first: "weekly limit reached" also matches the generic limit patterns,
        // and the first match wins, so the more specific shape has to be tested first or every
        // weekly wall is misread as a rolling one and retried in half an hour, all week.
        (QuotaKind.Weekly, @"weekly (usage )?limit (reached|exceeded)"),
        (QuotaKind.Weekly, @"limit(e)? semanal"),
        (QuotaKind.Weekly, @"(reached|hit) your weekly"),
        (QuotaKind.Weekly, @"resets? (next|on) (week|monday|sunday)"),

        (QuotaKind.RollingWindow, @"\d+-hour limit reached"),
        (QuotaKind.RollingWindow, @"usage limit reached"),
        // ⚠️ Any word between "your" and "limit", not a list of the ones I had thought of.
        // Measured 07/09/2026 on a real wall: Claude Code said "You've hit your session limit —
        // resets 11:50am", and the pattern that named "usage" and "rate" matched none of it. Both
        // chairs stood dead against a wall the tool reported as "Not parked. Work." for five and a
        // half hours, and the reset it could have read came and went two hours before I looked.
        //
        // A detector that only recognises the wordings someone remembered is a detector that fails
        // exactly when the wording changes — which is the one event it exists for.
        (QuotaKind.RollingWindow, @"you'?ve (hit|reached) your ([\w-]+ )?limit"),
        (QuotaKind.RollingWindow, @"(session|usage) limit (reached|exceeded)"),
        (QuotaKind.RollingWindow, @"limite de uso atingido"),
        (QuotaKind.RollingWindow, @"l[ií]mite de uso alcanzado"),

        (QuotaKind.Unknown, @"rate[ -]?limit(ed| exceeded| reached)?"),
        (QuotaKind.Unknown, @"quota (exceeded|exhausted|reached)"),
        (QuotaKind.Unknown, @"too many requests"),
        (QuotaKind.Unknown, @"insufficient (quota|credits|balance)"),
        (QuotaKind.Unknown, @"out of (credits|tokens)"),
        (QuotaKind.Unknown, @"\b429\b"),
    ];

    /// <param name="output">What the session was told.</param>
    /// <param name="now">
    /// The clock to read "in 30 minutes" against.
    /// </param>
    /// <remarks>
    /// ⚠️ The clock is a parameter because it used to be <c>DateTimeOffset.Now</c> read inside this
    /// method, and that made the whole thing untestable in a way that hid rather than failed: a
    /// park computed against the system clock and then checked against an injected one produced a
    /// wait of several hours where the test expected thirty minutes, and the test that caught it
    /// looked like a bug in the test. A detector whose answer depends on a clock nobody passed in
    /// cannot be exercised, and this is the one that decides whether the loop sleeps or hammers.
    /// </remarks>
    public static QuotaSignal Inspect(string? output, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return QuotaSignal.None;
        }

        // The whole output, never just the tail: a CLI prints the limit notice and then a usage
        // summary or a stack trace after it, which pushes the notice out of a tail window and turns
        // a quota stop into a mystery.
        foreach (var (kind, pattern) in Walls)
        {
            var match = Regex.Match(output, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            if (match.Success)
            {
                return new QuotaSignal(kind, match.Value, FindResetTime(output, kind, now ?? DateTimeOffset.Now));
            }
        }

        return QuotaSignal.None;
    }

    /// <summary>How long to wait before the chair is worth opening again.</summary>
    public static TimeSpan WaitFor(QuotaSignal signal, DateTimeOffset now)
    {
        if (signal.ResetsAt is not { } reset)
        {
            return signal.Kind is QuotaKind.Weekly ? BlindWeeklyWait : BlindWait;
        }

        var wait = reset + Grace - now;

        // A reset time already in the past means the message was stale, or the clocks disagree.
        // Neither is a reason to skip the wait and hit the wall again.
        return wait <= TimeSpan.Zero ? Grace : wait;
    }

    private static DateTimeOffset? FindResetTime(string output, QuotaKind kind, DateTimeOffset now)
    {
        // "try again in 42 minutes" / "in 2 hours" / "in 3 days"
        var relative = Regex.Match(
            output,
            @"(?:try again|retry|wait|resets?)[^.\n]{0,20}?in\s+(\d+)\s*(second|minute|hour|day)",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(2));

        if (relative.Success && int.TryParse(relative.Groups[1].Value, out var amount))
        {
            return relative.Groups[2].Value.ToLowerInvariant() switch
            {
                "second" => now.AddSeconds(amount),
                "minute" => now.AddMinutes(amount),
                "hour" => now.AddHours(amount),
                _ => now.AddDays(amount),
            };
        }

        var iso = Regex.Match(
            output,
            @"resets?(?:\s+at|\s+on)?\s+(\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2})?(?:Z|[+-]\d{2}:?\d{2})?)",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(2));

        if (iso.Success &&
            DateTimeOffset.TryParse(
                iso.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            return parsed;
        }

        // A named weekday: "resets on Monday". Worth handling separately because a weekly wall
        // almost always says a day rather than a clock time.
        var weekday = Regex.Match(
            output,
            @"resets?(?:\s+(?:at|on|next))?\s+(monday|tuesday|wednesday|thursday|friday|saturday|sunday|segunda|ter[çc]a|quarta|quinta|sexta|s[áa]bado|domingo)",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(2));

        if (weekday.Success && DayOf(weekday.Groups[1].Value) is { } day)
        {
            // Local, for the same reason the clock below is: the weekday in the message is the
            // operator's weekday, and near midnight UTC and local do not agree on which day it is.
            var here = now.ToLocalTime();
            var ahead = ((int)day - (int)here.DayOfWeek + 7) % 7;

            // ⚠️ "Resets on Monday" said ON a Monday means later today, not in seven days. Reading
            // it as a full week was a live bug: the pair parks until Monday 00:02, wakes, hits the
            // same wall, reads the same sentence — now on a Monday — and parks for another week.
            // One early retry becomes a week of silence, and the sentence that caused it looks
            // perfectly reasonable.
            //
            // Unknown is the honest answer here: it says today and does not say when, so the blind
            // weekly wait applies and the loop tries again in hours rather than days.
            return ahead == 0
                ? null
                : new DateTimeOffset(here.Date.AddDays(ahead), here.Offset);
        }

        // "resets at 3pm", "resets 10:30pm", "will reset at 14:00" — the common shape.
        var clock = Regex.Match(
            output,
            @"reset[s]?(?:\s+at)?\s+(\d{1,2})(?::(\d{2}))?\s*(am|pm)?",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(2));

        if (!clock.Success || !int.TryParse(clock.Groups[1].Value, out var hour))
        {
            return null;
        }

        var minute = clock.Groups[2].Success && int.TryParse(clock.Groups[2].Value, out var m) ? m : 0;
        var meridiem = clock.Groups[3].Value.ToLowerInvariant();

        if (meridiem == "pm" && hour < 12)
        {
            hour += 12;
        }
        else if (meridiem == "am" && hour == 12)
        {
            hour = 0;
        }

        if (hour > 23 || minute > 59)
        {
            return null;
        }

        // ⚠️ <b>The clock in a quota message is the OPERATOR'S local time, never UTC.</b> Claude
        // Code prints it in the machine's zone and often names the zone outright -- the wall that
        // caught this said "resets 9am (America/Sao_Paulo)".
        //
        // This used to build the candidate on now.Offset, so it was right only when the caller
        // happened to pass a local `now`. QuotaWatch.Report passes _clock.GetUtcNow(), and the two
        // errors compounded: 9am became 09:00Z, which in Sao Paulo is 06:00; and 09:00Z was already
        // behind the 10:11Z the wall was read at, so the "said at 4pm about 3pm means tomorrow" rule
        // pushed it a further day out.
        //
        // Measured on EMBERWAKE, 09/09/2026: the allowance came back at 09:00 local and the park was
        // written until 2026-09-10T09:02:00+00:00 -- tomorrow 06:02 local, twenty hours late. The
        // pair sat dead against a wall that had already lifted, which is the exact failure the park
        // was built to prevent, arriving through the clock instead of through the detector.
        //
        // Local first, then compared as an instant: DateTimeOffset comparison is absolute, so the
        // "already past" test below stays correct whatever zone either side is expressed in.
        var local = now.ToLocalTime();
        var candidate = new DateTimeOffset(local.Year, local.Month, local.Day, hour, minute, 0, local.Offset);

        // "resets at 3pm" said at 4pm means tomorrow. Reading it as today computes a negative wait
        // and sends the chair straight back into the wall.
        //
        // ⚠️ Except on a weekly wall, where a bare clock time almost certainly belongs to another
        // day entirely. Guessing "tomorrow" there would come back six days early, every day.
        if (candidate > now)
        {
            return candidate;
        }

        return kind is QuotaKind.Weekly ? null : candidate.AddDays(1);
    }

    private static DayOfWeek? DayOf(string name) => name.ToLowerInvariant() switch
    {
        "monday" or "segunda" => DayOfWeek.Monday,
        "tuesday" or "terça" or "terca" => DayOfWeek.Tuesday,
        "wednesday" or "quarta" => DayOfWeek.Wednesday,
        "thursday" or "quinta" => DayOfWeek.Thursday,
        "friday" or "sexta" => DayOfWeek.Friday,
        "saturday" or "sábado" or "sabado" => DayOfWeek.Saturday,
        "sunday" or "domingo" => DayOfWeek.Sunday,
        _ => null,
    };
}
