using Xunit;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Telling "no more ideas" apart from "no more tokens", and the two walls behaving differently.
/// </summary>
public sealed class QuotaTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("5-hour limit reached", QuotaKind.RollingWindow)]
    [InlineData("Claude usage limit reached. Your limit will reset at 11pm.", QuotaKind.RollingWindow)]
    [InlineData("limite de uso atingido", QuotaKind.RollingWindow)]
    [InlineData("You have reached your weekly limit.", QuotaKind.Weekly)]
    [InlineData("Weekly usage limit exceeded", QuotaKind.Weekly)]
    [InlineData("limite semanal atingido", QuotaKind.Weekly)]
    [InlineData("HTTP 429 too many requests", QuotaKind.Unknown)]
    [InlineData("I have run out of ideas for this approach", QuotaKind.None)]
    [InlineData("the build failed with 3 errors", QuotaKind.None)]
    public void The_wall_is_recognised_and_told_apart(string output, QuotaKind expected)
    {
        Assert.Equal(expected, QuotaDetector.Inspect(output).Kind);
    }

    [Fact]
    public void A_weekly_wall_is_read_as_weekly_even_though_it_also_matches_the_generic_shapes()
    {
        // ⚠️ Order matters in the pattern list: "weekly limit reached" also matches the plain limit
        // patterns, and the first match wins. Testing the generic shape first would misread every
        // weekly wall as a rolling one and retry it every half hour, all week.
        var signal = QuotaDetector.Inspect("Weekly limit reached. You have hit your limit.");

        Assert.Equal(QuotaKind.Weekly, signal.Kind);
    }

    [Fact]
    public void A_stated_reset_time_is_used_and_given_a_little_grace()
    {
        // Coming back at the exact reset second is how you collect one more rejection from a clock
        // that is a few seconds behind yours.
        var signal = QuotaDetector.Inspect("usage limit reached, try again in 45 minutes", Noon);
        var wait = QuotaDetector.WaitFor(signal, Noon);

        Assert.InRange(wait, TimeSpan.FromMinutes(45), TimeSpan.FromMinutes(48));
    }

    [Fact]
    public void A_recognised_wall_with_no_reset_time_waits_longer_when_it_is_the_weekly_one()
    {
        var rolling = QuotaDetector.Inspect("usage limit reached");
        var weekly = QuotaDetector.Inspect("you have reached your weekly limit");

        Assert.Equal(QuotaDetector.BlindWait, QuotaDetector.WaitFor(rolling, Noon));
        Assert.Equal(QuotaDetector.BlindWeeklyWait, QuotaDetector.WaitFor(weekly, Noon));
        Assert.True(QuotaDetector.BlindWeeklyWait > QuotaDetector.BlindWait);
    }

    [Fact]
    public void A_reset_time_already_in_the_past_still_waits()
    {
        // A stale message, or clocks that disagree. Neither is a reason to skip the wait and hit
        // the wall again immediately.
        var signal = new QuotaSignal(QuotaKind.RollingWindow, "limit", Noon.AddHours(-3));

        Assert.Equal(QuotaDetector.Grace, QuotaDetector.WaitFor(signal, Noon));
    }

    [Fact]
    public void Resets_on_the_day_it_is_today_does_not_wait_a_whole_week()
    {
        // ⚠️ A live bug, caught by running it: "resets on Monday" read on a Monday computed seven
        // days. The pair parks until Monday 00:02, wakes, hits the same wall, reads the same
        // sentence — now on a Monday — and parks for another week. One early retry becomes a week
        // of silence.
        var today = Noon.DayOfWeek.ToString();
        var signal = QuotaDetector.Inspect($"You have reached your weekly limit. Resets on {today}.", Noon);

        Assert.Equal(QuotaKind.Weekly, signal.Kind);
        Assert.Null(signal.ResetsAt);
        Assert.Equal(QuotaDetector.BlindWeeklyWait, QuotaDetector.WaitFor(signal, Noon));
    }

    [Fact]
    public void A_park_survives_the_process_that_wrote_it()
    {
        // ⚠️ Load-bearing: this project's build rule kills the exe, so a park held in memory is a
        // park that a rebuild turns into an immediate retry against a wall that has not moved.
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);

        var first = new QuotaWatch(space.Host.Paths, clock);
        first.Report(QuotaDetector.Inspect("5-hour limit reached"), ChairKind.Worker, "t0007-worker");

        var second = new QuotaWatch(space.Host.Paths, clock);

        Assert.True(second.IsParked());
        Assert.Equal("t0007-worker", second.Current()!.OpenTurnId);
    }

    [Fact]
    public void The_park_lifts_itself_when_its_time_passes()
    {
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);
        var watch = new QuotaWatch(space.Host.Paths, clock);

        watch.Report(QuotaDetector.Inspect("usage limit reached, try again in 30 minutes", Noon), ChairKind.Worker, null);
        Assert.True(watch.IsParked());

        clock.Advance(TimeSpan.FromHours(2));
        Assert.False(watch.IsParked());
    }

    [Fact]
    public void The_turn_in_flight_is_recorded_and_not_closed()
    {
        // It was not abandoned and it did not fail — nobody gave up, the meter ran out. Closing it
        // would hand the supervisor an envelope that says nothing, and cost a judgement on work
        // that is still half done.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        var watch = new QuotaWatch(space.Host.Paths, new FakeClock(Noon));
        var park = watch.Report(QuotaDetector.Inspect("5-hour limit reached"), ChairKind.Worker, turn.Id);

        Assert.Equal(turn.Id, park.OpenTurnId);
        Assert.Equal(TurnState.Open, turn.State);
        Assert.Equal(turn, space.Host.Worker.OpenTurn);
    }

    [Fact]
    public void What_the_resumed_session_is_told_says_that_nothing_failed()
    {
        // ⚠️ A session that comes back after a wall and is told nothing concludes it failed, then
        // spends its first turn re-checking work that was fine — or undoing it.
        using var space = TestWorkspace.Create();
        var watch = new QuotaWatch(space.Host.Paths, new FakeClock(Noon));
        var park = watch.Report(QuotaDetector.Inspect("5-hour limit reached"), ChairKind.Worker, "t0003-worker");

        var said = watch.Explain(park);

        Assert.Contains("Nothing failed and nobody gave up", said, StringComparison.Ordinal);
        Assert.Contains("the meter ran out", said, StringComparison.Ordinal);
        Assert.Contains("t0003-worker", said, StringComparison.Ordinal);
        Assert.Contains("[SISYPHOS measured]", said, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_park_file_reads_as_not_parked()
    {
        // The uncomfortable direction, chosen on purpose: one refused request costs a second, a
        // permanent false park costs the night, and nobody would be able to say why.
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(space.Host.Paths.StateRoot, "quota.json"), "{ this is not json");

        Assert.False(new QuotaWatch(space.Host.Paths).IsParked());
    }
}
