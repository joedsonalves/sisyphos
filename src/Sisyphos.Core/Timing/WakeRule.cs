using System.Globalization;
using System.Text.RegularExpressions;

namespace Sisyphos.Core.Timing;

/// <summary>
/// When a chair wants to be woken: at a moment, after a while, on a candle close, or on a rhythm.
/// </summary>
/// <remarks>
/// Exactly one of the four is set. A rule is only ever turned into an instant by the tool, against
/// the tool's clock — a chair says "the next H1 close" and never "in 23 minutes", because it has no
/// way to know which of those two sentences is true.
/// </remarks>
public sealed record WakeRule
{
    /// <summary>
    /// How long after a close the wake lands, when nobody says otherwise.
    /// </summary>
    /// <remarks>
    /// An exchange has to finish the candle before it can be read: the closing kline arrives a
    /// moment after the boundary, and a data endpoint queried on the boundary itself can still hand
    /// back the candle that is closing. Five seconds is nothing to a chair that takes a minute to
    /// think, and it is the difference between reading the closed candle and reading a guess.
    /// </remarks>
    public static TimeSpan DefaultSettle { get; } = TimeSpan.FromSeconds(5);

    /// <summary>The furthest ahead a chair may ask to be woken.</summary>
    /// <remarks>
    /// A month and a bit, which covers a monthly candle. Past that the request is almost always a
    /// typo — <c>--in 300h</c> for thirty — and a typo here parks a chair for a fortnight with
    /// every instrument saying it is asleep on purpose.
    /// </remarks>
    public static TimeSpan Horizon { get; } = TimeSpan.FromDays(32);

    /// <summary>The shortest rhythm the tool will keep.</summary>
    /// <remarks>
    /// Under this a chair is not being woken, it is being held awake: every wake is a turn that
    /// somebody pays for, and a session cannot read a candle, think and act in less.
    /// </remarks>
    public static TimeSpan ShortestRhythm { get; } = TimeSpan.FromSeconds(30);

    private WakeRule()
    {
    }

    public DateTimeOffset? Until { get; private init; }

    public TimeSpan? In { get; private init; }

    public Timeframe? Candle { get; private init; }

    public TimeSpan? Every { get; private init; }

    /// <summary>After a close for a candle rule; negative wakes that long before it.</summary>
    public TimeSpan Settle { get; private init; }

    /// <summary>The exchange's offset from UTC, for where its candles are cut.</summary>
    public TimeSpan Offset { get; private init; }

    /// <summary>True for a rule that keeps firing: a candle or a fixed rhythm.</summary>
    public bool Recurs => Candle is not null || Every is not null;

    public static WakeRule At(DateTimeOffset until) => new() { Until = until };

    public static WakeRule After(TimeSpan span) =>
        span > TimeSpan.Zero
            ? new() { In = span }
            : throw new ArgumentOutOfRangeException(nameof(span), "A wake has to be in the future.");

    public static WakeRule OnClose(Timeframe frame, TimeSpan? settle = null, TimeSpan offset = default) =>
        (settle ?? DefaultSettle).Duration() < (frame.Length ?? TimeSpan.FromDays(28))
            ? new() { Candle = frame, Settle = settle ?? DefaultSettle, Offset = offset }
            : throw new ArgumentOutOfRangeException(
                nameof(settle), $"A settle of {Durations.Describe(settle!.Value)} is longer than a {frame.Name} candle.");

    public static WakeRule Each(TimeSpan every) =>
        every >= ShortestRhythm
            ? new() { Every = every }
            : throw new ArgumentOutOfRangeException(
                nameof(every), $"A rhythm under {Durations.Describe(ShortestRhythm)} is not a rhythm, it is a chair held awake.");

    /// <summary>The first instant this rule fires, strictly after <paramref name="now"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is in the past or beyond the horizon.</exception>
    public DateTimeOffset First(DateTimeOffset now)
    {
        var at = this switch
        {
            { Until: { } until } => until,
            { In: { } span } => now + span,
            { Every: { } every } => now + every,
            _ => CandleAfter(now),
        };

        if (at <= now)
        {
            throw new ArgumentOutOfRangeException(
                nameof(now), string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:u} has already passed; it is {now.UtcDateTime:u}. A wake has to be in the future."));
        }

        if (at - now > Horizon)
        {
            throw new ArgumentOutOfRangeException(
                nameof(now), $"{Durations.Describe(at - now)} from now is further than the tool will hold a chair " +
                             $"asleep ({Durations.Describe(Horizon)}). That is usually a typo; say it again.");
        }

        return at;
    }

    /// <summary>
    /// The next instant a recurring rule fires after <paramref name="now"/>, keeping its own beat.
    /// </summary>
    /// <remarks>
    /// Anchored on the last firing rather than on now. A thirty-minute rhythm computed from the
    /// moment each wake was delivered drifts by however long delivery took, every time, and by
    /// morning it fires at minutes nobody chose. Missed beats are skipped, never fired in a burst:
    /// five calls in one second after an allowance wall lifts is five turns that say the same thing.
    /// </remarks>
    public DateTimeOffset NextAfter(DateTimeOffset previous, DateTimeOffset now)
    {
        if (Every is { } every)
        {
            var next = previous + every;
            if (next <= now)
            {
                var behind = (now - next).Ticks / every.Ticks + 1;
                next += TimeSpan.FromTicks(behind * every.Ticks);
            }

            return next;
        }

        if (Candle is not null)
        {
            return CandleAfter(now);
        }

        throw new InvalidOperationException("A one-off wake does not recur.");
    }

    /// <summary>The candle close a wake at <paramref name="at"/> is for, when it is for one.</summary>
    public DateTimeOffset? CloseFor(DateTimeOffset at) => Candle is null ? null : at - Settle;

    /// <summary>What was asked for, in words the chair and the operator both read.</summary>
    public string Describe() => this switch
    {
        { Until: { } until } => string.Create(CultureInfo.InvariantCulture, $"at {until.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC"),
        { In: { } span } => $"in {Durations.Describe(span)}",
        { Every: { } every } => $"every {Durations.Describe(every)}",
        { Candle: { } frame } => $"on every {frame.Name} close ({frame.Spoken})" + SettleWords() + OffsetWords(),
        _ => "never",
    };

    private string SettleWords() =>
        Settle == TimeSpan.Zero ? string.Empty
        : Settle > TimeSpan.Zero ? $", {Durations.Describe(Settle)} after it"
        : $", {Durations.Describe(Settle.Duration())} before it";

    private string OffsetWords() =>
        Offset == TimeSpan.Zero ? ", cut in UTC" : $", cut at UTC{(Offset < TimeSpan.Zero ? "-" : "+")}{Offset.Duration():hh\\:mm}";

    /// <summary>
    /// The first close whose wake instant is still ahead.
    /// </summary>
    /// <remarks>
    /// A negative settle — "wake me thirty seconds before it closes" — can put the next close's wake
    /// behind now; that close is skipped for the one after, rather than firing in the past.
    /// </remarks>
    private DateTimeOffset CandleAfter(DateTimeOffset now)
    {
        var frame = Candle!.Value;
        var close = frame.NextClose(now, Offset);

        // ⚠️ Bounded, and a close that does not move forward is an error rather than a loop. Found by
        // a mutant that cut candles in the machine's local time: NextClose came back three hours in
        // the past, this loop walked backwards for ever, and the suite spun at full CPU until it was
        // killed. In production that is the bridge's one-second clock frozen, with every chair asleep
        // and nothing left awake to notice.
        for (var steps = 0; close + Settle <= now; steps++)
        {
            var next = frame.NextClose(close, Offset);
            if (next <= close || steps > 100_000)
            {
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {frame.Name} close after {close:O} did not move forward ({next:O}). Nothing wakes on a clock that runs backwards."));
            }

            close = next;
        }

        return close + Settle;
    }
}

/// <summary>
/// Turns what a chair or the operator typed into a <see cref="WakeRule"/>, or says what was wrong.
/// </summary>
/// <remarks>
/// One reader for the bridge and the command line, so "H1", "15m" and "09:30" mean the same thing
/// whichever door they came in by.
/// </remarks>
public static class WakeRules
{
    private static readonly Regex WrittenZone = new(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Builds the rule, or throws a <see cref="FormatException"/> a chair can act on.</summary>
    /// <param name="here">The operator's time zone, for a bare <c>09:30</c>.</param>
    public static WakeRule Build(
        string? candle,
        string? inSpan,
        string? until,
        string? every,
        string? settle,
        string? offset,
        DateTimeOffset now,
        TimeZoneInfo? here = null)
    {
        var given = new[] { candle, inSpan, until, every }.Count(v => !string.IsNullOrWhiteSpace(v));
        if (given != 1)
        {
            throw new FormatException(
                given == 0
                    ? "Say when: --candle H1 (the next close), --in 15m, --until 09:30, or --every 30m for a rhythm."
                    : "Say when once: one of --candle, --in, --until or --every.");
        }

        if (!string.IsNullOrWhiteSpace(candle))
        {
            var frame = Timeframe.Parse(candle);
            var settleSpan = string.IsNullOrWhiteSpace(settle) ? (TimeSpan?)null : Durations.Parse(settle);
            return WakeRule.OnClose(frame, settleSpan, Offset(offset));
        }

        if (!string.IsNullOrWhiteSpace(inSpan))
        {
            return WakeRule.After(Durations.Parse(inSpan));
        }

        if (!string.IsNullOrWhiteSpace(every))
        {
            return WakeRule.Each(Durations.Parse(every));
        }

        return WakeRule.At(Moment(until!, now, here ?? TimeZoneInfo.Local));
    }

    /// <summary>
    /// A moment as typed: a full ISO instant, or a time of day that means the next time it is that
    /// time — in the operator's zone, or in UTC with a Z.
    /// </summary>
    /// <remarks>
    /// ⚠️ A bare 09:30 is the operator's 09:30, not UTC's. The same mistake left a real pair parked
    /// twenty hours past an allowance reset: "resets 9am" was read as 09:00Z, which in São Paulo was
    /// already three hours gone, so it waited for tomorrow's.
    /// </remarks>
    public static DateTimeOffset Moment(string text, DateTimeOffset now, TimeZoneInfo here)
    {
        var raw = text.Trim();

        var utc = raw.EndsWith('Z') || raw.EndsWith('z') || raw.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase);
        var clock = utc
            ? raw.TrimEnd('Z', 'z').Replace(" UTC", string.Empty, StringComparison.OrdinalIgnoreCase).Trim()
            : raw;

        if (TimeOnly.TryParseExact(clock, TimesOfDay, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            var zone = utc ? TimeZoneInfo.Utc : here;
            var today = TimeZoneInfo.ConvertTime(now, zone).Date;

            for (var day = 0; day < 2; day++)
            {
                var wall = today.AddDays(day) + time.ToTimeSpan();
                var at = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
                if (at > now)
                {
                    return at;
                }
            }
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
        {
            // A date and time with no zone written is the operator's, for the same reason as above.
            return WrittenZone.IsMatch(raw)
                ? instant
                : new DateTimeOffset(instant.DateTime, here.GetUtcOffset(instant.DateTime));
        }

        throw new FormatException(
            $"'{text}' is not a moment. Write 09:30 (your time), 12:30Z (UTC), or 2026-09-24T09:30:00-03:00.");
    }

    /// <summary>An exchange's offset from UTC: +3, -5, +03:00, UTC+8.</summary>
    public static TimeSpan Offset(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TimeSpan.Zero;
        }

        var raw = text.Trim();
        if (raw.StartsWith("UTC", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("GMT", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[3..];
        }

        var negative = raw.StartsWith('-');
        raw = raw.TrimStart('+', '-');

        TimeSpan span;
        if (raw.Contains(':'))
        {
            if (!TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out span))
            {
                throw new FormatException($"'{text}' is not an offset from UTC. Write +3, -05:00 or UTC+8.");
            }
        }
        else if (double.TryParse(raw.TrimEnd('h', 'H'), NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
        {
            span = TimeSpan.FromHours(hours);
        }
        else
        {
            throw new FormatException($"'{text}' is not an offset from UTC. Write +3, -05:00 or UTC+8.");
        }

        if (span > TimeSpan.FromHours(14))
        {
            throw new FormatException($"'{text}' is further from UTC than any clock on Earth.");
        }

        return negative ? -span : span;
    }

    private static readonly string[] TimesOfDay = ["HH:mm", "HH:mm:ss", "H:mm", "H:mm:ss"];
}
