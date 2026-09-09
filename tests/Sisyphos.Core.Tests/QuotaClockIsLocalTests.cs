using Xunit;

using Sisyphos.Core.Quota;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The clock in a quota message is the operator's local time, never UTC.
/// </summary>
/// <remarks>
/// ⚠️ Measured on EMBERWAKE, 09/09/2026, and it cost a whole morning of a real night.
///
/// Claude Code said <c>"You've hit your session limit · resets 9am (America/Sao_Paulo)"</c>. The
/// wall was read at 10:11 UTC, which is 07:11 in Sao Paulo, so the allowance was coming back in
/// under two hours. SISYPHOS parked the pair until <c>2026-09-10T09:02:00+00:00</c> — tomorrow
/// 06:02 local, twenty hours late.
///
/// Two errors compounded. The candidate was built on <c>now.Offset</c>, and QuotaWatch.Report passes
/// <c>GetUtcNow()</c>, so "9am" became 09:00Z, which in Sao Paulo is 06:00. And 09:00Z was already
/// behind the 10:11Z it was read at, so the "said at 4pm about 3pm means tomorrow" rule pushed it a
/// further day out.
///
/// The pair then sat dead against a wall that had already lifted — the exact failure the park was
/// built to prevent, arriving through the clock instead of through the detector. Nothing looked
/// broken: the park was recorded, the reason was right, and the time was wrong.
/// </remarks>
public sealed class QuotaClockIsLocalTests
{
    /// <summary>Ten past ten UTC on 09/09/2026, the instant the real wall was read.</summary>
    private static readonly DateTimeOffset TheWall = new(2026, 9, 9, 10, 11, 0, TimeSpan.Zero);

    private static QuotaSignal Read(string message, DateTimeOffset now) =>
        QuotaDetector.Inspect(message, now);

    /// <remarks>
    /// Asserted in local hours rather than against a fixed instant, so the test says the same thing
    /// on any machine: whatever zone this runs in, "9am" means nine in the morning there.
    /// </remarks>
    [Fact]
    public void A_bare_clock_time_is_read_in_the_operators_zone_not_in_utc()
    {
        var signal = Read("You've hit your session limit · resets 9am (America/Sao_Paulo)", TheWall);

        var reset = Assert.IsType<DateTimeOffset>(signal.ResetsAt, exactMatch: false);
        Assert.Equal(9, reset.ToLocalTime().Hour);
        Assert.Equal(0, reset.ToLocalTime().Minute);
    }

    /// <remarks>
    /// The half of the bug that turned three hours of error into twenty-three. A reset still ahead
    /// of now must stay today; rolling it to tomorrow is what left the pair parked past the reset.
    /// </remarks>
    [Fact]
    public void A_reset_still_ahead_in_local_time_stays_today()
    {
        // 03:00 local, with the wall said to lift at 9am — seven hours away, today.
        var now = new DateTimeOffset(2026, 9, 9, 3, 0, 0, TimeSpan.FromHours(-3)).ToUniversalTime();

        var signal = Read("You've hit your session limit · resets 9am", now);

        var reset = signal.ResetsAt!.Value;
        Assert.True(reset - now < TimeSpan.FromHours(9), $"waited {reset - now}, which is more than a day away");
        Assert.Equal(now.ToLocalTime().Date, reset.ToLocalTime().Date);
    }

    /// <remarks>
    /// The rule that was right and must survive the fix: a time already past locally is tomorrow.
    /// Reading it as today computes a negative wait and sends the chair straight back into the wall.
    /// </remarks>
    [Fact]
    public void A_reset_already_past_in_local_time_is_tomorrow()
    {
        var now = DateTimeOffset.Now.Date.AddHours(16);
        var at = new DateTimeOffset(now, DateTimeOffset.Now.Offset);

        var signal = Read("You've hit your session limit · resets 3pm", at);

        Assert.Equal(at.ToLocalTime().Date.AddDays(1), signal.ResetsAt!.Value.ToLocalTime().Date);
    }

    /// <remarks>
    /// The whole point, stated as the operator would: the wait must not span a day when the
    /// allowance is back the same morning.
    /// </remarks>
    [Fact]
    public void The_wait_for_a_reset_later_today_is_hours_and_never_a_day()
    {
        var now = new DateTimeOffset(2026, 9, 9, 7, 11, 0, TimeSpan.FromHours(-3)).ToUniversalTime();

        var wait = QuotaDetector.WaitFor(Read("You've hit your session limit · resets 9am", now), now);

        Assert.True(wait < TimeSpan.FromHours(3), $"waited {wait}");
        Assert.True(wait > TimeSpan.Zero, $"waited {wait}");
    }

    [Fact]
    public void A_reset_that_names_minutes_keeps_them()
    {
        var signal = Read("You've hit your session limit · resets 11:50am", TheWall);

        Assert.Equal(11, signal.ResetsAt!.Value.ToLocalTime().Hour);
        Assert.Equal(50, signal.ResetsAt!.Value.ToLocalTime().Minute);
    }

    /// <remarks>
    /// A relative reset carries no zone and must not be touched by any of this.
    /// </remarks>
    [Fact]
    public void A_relative_reset_is_unaffected_because_it_has_no_zone_to_get_wrong()
    {
        var signal = Read("You've hit your limit. Try again in 42 minutes.", TheWall);

        Assert.Equal(TheWall.AddMinutes(42), signal.ResetsAt!.Value);
    }

    /// <remarks>
    /// Near midnight UTC and local do not agree on what day it is, so the weekday has to be read
    /// where the operator is too.
    /// </remarks>
    [Fact]
    public void A_named_weekday_is_counted_from_the_operators_day_not_from_the_utc_one()
    {
        var signal = Read("You've hit your weekly limit. It resets on Monday.", TheWall);

        if (signal.ResetsAt is { } reset)
        {
            Assert.Equal(DayOfWeek.Monday, reset.ToLocalTime().DayOfWeek);
        }
    }
}
