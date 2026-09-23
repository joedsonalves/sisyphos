using System.Globalization;
using System.Text.RegularExpressions;

namespace Sisyphos.Core.Timing;

/// <summary>The unit a candle is counted in.</summary>
public enum TimeframeUnit
{
    Minute,
    Hour,
    Day,
    Week,
    Month,
}

/// <summary>
/// A candle length — M1, M15, H1, H4, D1, W1, MN1 — and where its closes fall.
/// </summary>
/// <remarks>
/// ⚠️ <b>The close is computed by the tool, never estimated by a chair.</b> A session has no clock
/// of its own: it knows what time it is only if something tells it, and a model asked "how long
/// until the next hourly close" answers with the confidence of arithmetic on a time it made up.
/// Waking a pair on the hour is the tool measuring, which is rule one applied to time.
///
/// ⚠️ <b>Closes are aligned to the exchange's clock, which for crypto is UTC.</b> Binance, Bybit and
/// OKX cut intraday candles on UTC epoch boundaries, the daily at 00:00 UTC, the weekly on Monday
/// 00:00 UTC and the monthly on the first. A broker whose server runs at UTC+3 cuts its H4 and its
/// daily somewhere else, which is what <c>offset</c> is for. The machine's own time zone never
/// enters into it: the operator in São Paulo and the exchange in UTC disagree about when "the day"
/// ends, and the exchange is the one whose candle it is.
///
/// ⚠️ <b>Two notations, and they disagree about one letter.</b> MetaTrader writes the unit first
/// (<c>M1</c> is a minute, <c>MN1</c> a month); exchanges write the number first (<c>1m</c> is a
/// minute and <c>1M</c> a month). The operator says "m1" and "h1". Both are read, the case of that
/// one letter is respected in the exchange form, and <see cref="Name"/> always says back which one
/// was understood — a month read as a minute is a pair woken 43,200 times too often.
/// </remarks>
public readonly record struct Timeframe
{
    private static readonly Regex UnitFirst = new(
        @"^(?<unit>MN|M|H|D|W)(?<count>\d{1,4})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NumberFirst = new(
        @"^(?<count>\d{1,4})(?<unit>m|M|h|H|d|D|w|W)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Spelled = new(
        @"^(?<count>\d{1,4})\s*(?<unit>min|mins|minute|minutes|hour|hours|hr|hrs|day|days|week|weeks|month|months)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The first Monday after the Unix epoch, where weekly candles are counted from.</summary>
    private static readonly DateTime FirstMonday = new(1970, 1, 5, 0, 0, 0, DateTimeKind.Utc);

    public Timeframe(TimeframeUnit unit, int count)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "A candle is at least one unit long.");
        }

        Unit = unit;
        Count = count;
    }

    public TimeframeUnit Unit { get; }

    public int Count { get; }

    /// <summary>The name in the operator's notation, which says back what was understood.</summary>
    public string Name => Unit switch
    {
        TimeframeUnit.Minute => $"M{Count}",
        TimeframeUnit.Hour => $"H{Count}",
        TimeframeUnit.Day => $"D{Count}",
        TimeframeUnit.Week => $"W{Count}",
        _ => $"MN{Count}",
    };

    /// <summary>In words, for the line that has to be impossible to misread.</summary>
    public string Spoken => Unit switch
    {
        TimeframeUnit.Minute => Count == 1 ? "one minute" : $"{Count} minutes",
        TimeframeUnit.Hour => Count == 1 ? "one hour" : $"{Count} hours",
        TimeframeUnit.Day => Count == 1 ? "one day" : $"{Count} days",
        TimeframeUnit.Week => Count == 1 ? "one week" : $"{Count} weeks",
        _ => Count == 1 ? "one month" : $"{Count} months",
    };

    /// <summary>How long one candle lasts, or null for months, which do not have one length.</summary>
    public TimeSpan? Length => Unit switch
    {
        TimeframeUnit.Minute => TimeSpan.FromMinutes(Count),
        TimeframeUnit.Hour => TimeSpan.FromHours(Count),
        TimeframeUnit.Day => TimeSpan.FromDays(Count),
        TimeframeUnit.Week => TimeSpan.FromDays(7 * Count),
        _ => null,
    };

    public override string ToString() => Name;

    public static bool TryParse(string? text, out Timeframe frame)
    {
        frame = default;
        var raw = text?.Trim() ?? string.Empty;

        if (raw.Length == 0)
        {
            return false;
        }

        if (UnitFirst.Match(raw) is { Success: true } first)
        {
            var unit = first.Groups["unit"].Value.ToUpperInvariant() switch
            {
                "MN" => TimeframeUnit.Month,
                "M" => TimeframeUnit.Minute,
                "H" => TimeframeUnit.Hour,
                "D" => TimeframeUnit.Day,
                _ => TimeframeUnit.Week,
            };

            return Make(unit, first.Groups["count"].Value, out frame);
        }

        if (NumberFirst.Match(raw) is { Success: true } number)
        {
            // ⚠️ Case-sensitive for this one letter, on purpose: 1m is a minute and 1M is a month,
            // which is how every exchange API spells them.
            var unit = number.Groups["unit"].Value switch
            {
                "m" => TimeframeUnit.Minute,
                "M" => TimeframeUnit.Month,
                "h" or "H" => TimeframeUnit.Hour,
                "d" or "D" => TimeframeUnit.Day,
                _ => TimeframeUnit.Week,
            };

            return Make(unit, number.Groups["count"].Value, out frame);
        }

        if (Spelled.Match(raw) is { Success: true } spelled)
        {
            var word = spelled.Groups["unit"].Value.ToLowerInvariant();
            var unit =
                word.StartsWith("min", StringComparison.Ordinal) ? TimeframeUnit.Minute :
                word.StartsWith('h') ? TimeframeUnit.Hour :
                word.StartsWith('d') ? TimeframeUnit.Day :
                word.StartsWith('w') ? TimeframeUnit.Week :
                TimeframeUnit.Month;

            return Make(unit, spelled.Groups["count"].Value, out frame);
        }

        return false;
    }

    public static Timeframe Parse(string? text) =>
        TryParse(text, out var frame)
            ? frame
            : throw new FormatException(
                $"'{text}' is not a candle length. Say it the way the chart does: M1, M5, M15, H1, H4, " +
                "D1, W1, MN1 — or the exchange way, 1m, 15m, 1h, 4h, 1d, 1w, 1M (capital M is a month).");

    /// <summary>
    /// The first close strictly after <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Strictly after, so a chair asking at exactly 15:00:00 is given 16:00:00 — the candle that
    /// closed at 15:00 has closed, and the question was about the next one.
    /// </remarks>
    /// <param name="now">Any instant; only the UTC value is used.</param>
    /// <param name="offset">
    /// The exchange's own offset from UTC. Zero for crypto; a broker on UTC+3 passes three hours.
    /// </param>
    public DateTimeOffset NextClose(DateTimeOffset now, TimeSpan offset = default)
    {
        var local = now.UtcDateTime + offset;

        if (Unit is TimeframeUnit.Month)
        {
            var months = ((local.Year - 1970) * 12) + (local.Month - 1);
            var next = (int)((FloorDiv(months, Count) + 1) * Count);
            return At(new DateTime(1970 + (next / 12), (next % 12) + 1, 1, 0, 0, 0, DateTimeKind.Utc), offset);
        }

        var origin = Unit is TimeframeUnit.Week ? FirstMonday : DateTime.UnixEpoch;
        var length = Length!.Value.Ticks;
        var k = FloorDiv((local - origin).Ticks, length);

        return At(origin.AddTicks((k + 1) * length), offset);
    }

    /// <summary>The latest close at or before <paramref name="now"/>.</summary>
    public DateTimeOffset LastClose(DateTimeOffset now, TimeSpan offset = default)
    {
        var local = now.UtcDateTime + offset;

        if (Unit is TimeframeUnit.Month)
        {
            var months = ((local.Year - 1970) * 12) + (local.Month - 1);
            var last = (int)(FloorDiv(months, Count) * Count);
            return At(new DateTime(1970 + (last / 12), (last % 12) + 1, 1, 0, 0, 0, DateTimeKind.Utc), offset);
        }

        var origin = Unit is TimeframeUnit.Week ? FirstMonday : DateTime.UnixEpoch;
        var length = Length!.Value.Ticks;

        return At(origin.AddTicks(FloorDiv((local - origin).Ticks, length) * length), offset);
    }

    /// <summary>How many closes fall after <paramref name="from"/> and at or before <paramref name="to"/>.</summary>
    /// <remarks>
    /// What a late wake reports: a pair held back by an allowance wall for two hours on H1 did not
    /// see two closes, and a chair told only "it is 17:02" would reason about the one it expected.
    /// </remarks>
    public int ClosesBetween(DateTimeOffset from, DateTimeOffset to, TimeSpan offset = default)
    {
        var count = 0;

        for (var close = NextClose(from, offset); close <= to && count < 100_000; count++)
        {
            // A close that does not move forward would count to the cap and report a number that
            // looks like data. Stop at the first step that fails to advance.
            var next = NextClose(close, offset);
            if (next <= close)
            {
                return count + 1;
            }

            close = next;
        }

        return count;
    }

    private static bool Make(TimeframeUnit unit, string digits, out Timeframe frame)
    {
        frame = default;

        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
        {
            return false;
        }

        frame = new Timeframe(unit, count);
        return true;
    }

    private static DateTimeOffset At(DateTime exchangeLocal, TimeSpan offset) =>
        new(DateTime.SpecifyKind(exchangeLocal - offset, DateTimeKind.Utc), TimeSpan.Zero);

    private static long FloorDiv(long value, long by) =>
        value >= 0 ? value / by : -((-value + by - 1) / by);
}
