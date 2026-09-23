using System.Globalization;
using System.Text.RegularExpressions;

namespace Sisyphos.Core.Timing;

/// <summary>
/// Reads and says spans of time the way a person types them: <c>90s</c>, <c>15m</c>, <c>1h30m</c>.
/// </summary>
/// <remarks>
/// ⚠️ In a span, <c>m</c> is always minutes, whatever its case. Months are candles, not spans, and
/// live in <see cref="Timeframe"/> where the capital letter means something; a chair typing
/// <c>--in 15M</c> means a quarter of an hour, and reading it as fifteen months would park a pair
/// until the year after next.
/// </remarks>
public static class Durations
{
    // ⚠️ Longest spelling first in every group. Alternation takes the first that fits, so with a
    // bare "m" ahead of "minutes", "15min" matched "15m" and left "in" behind — and a span with
    // letters left over is refused, correctly, as something that was not understood.
    private static readonly Regex Part = new(
        @"(?<count>\d+(?:[.,]\d+)?)\s*(?<unit>milliseconds?|ms|seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h|days?|d|weeks?|w)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryParse(string? text, out TimeSpan span)
    {
        span = TimeSpan.Zero;
        var raw = text?.Trim() ?? string.Empty;

        if (raw.Length == 0)
        {
            return false;
        }

        var negative = raw.StartsWith('-');
        if (negative)
        {
            raw = raw[1..].TrimStart();
        }

        // hh:mm:ss, which is how a clock prints a span.
        if (raw.Contains(':') && TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out var clock))
        {
            span = negative ? -clock : clock;
            return true;
        }

        var consumed = 0;
        var total = TimeSpan.Zero;

        foreach (Match match in Part.Matches(raw))
        {
            // Every character has to belong to a part: "15 minutes or so" is not a span, and
            // taking the "15 minutes" out of it would be guessing at what the rest meant.
            if (raw[consumed..match.Index].Trim().Length > 0)
            {
                return false;
            }

            consumed = match.Index + match.Length;

            var count = double.Parse(match.Groups["count"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var unit = match.Groups["unit"].Value.ToLowerInvariant();

            total += unit switch
            {
                "ms" or "millisecond" or "milliseconds" => TimeSpan.FromMilliseconds(count),
                _ when unit.StartsWith('s') => TimeSpan.FromSeconds(count),
                _ when unit.StartsWith('m') => TimeSpan.FromMinutes(count),
                _ when unit.StartsWith('h') => TimeSpan.FromHours(count),
                _ when unit.StartsWith('d') => TimeSpan.FromDays(count),
                _ => TimeSpan.FromDays(7 * count),
            };
        }

        if (consumed == 0 || raw[consumed..].Trim().Length > 0)
        {
            return false;
        }

        span = negative ? -total : total;
        return true;
    }

    public static TimeSpan Parse(string? text) =>
        TryParse(text, out var span)
            ? span
            : throw new FormatException(
                $"'{text}' is not a span of time. Write it like 90s, 15m, 2h, 1h30m or 1d.");

    /// <summary>A span as a person reads it: "57 min", "2 h 03 min", "3 d 4 h".</summary>
    public static string Describe(TimeSpan span)
    {
        var sign = span < TimeSpan.Zero ? "-" : string.Empty;
        var value = span.Duration();

        return sign + value switch
        {
            { TotalSeconds: < 1 } => "now",
            { TotalMinutes: < 1 } => $"{value.Seconds} s",
            { TotalHours: < 1 } => value.Seconds == 0 ? $"{value.Minutes} min" : $"{value.Minutes} min {value.Seconds:D2} s",
            { TotalDays: < 1 } => $"{value.Hours} h {value.Minutes:D2} min",
            _ => $"{(int)value.TotalDays} d {value.Hours} h",
        };
    }
}
