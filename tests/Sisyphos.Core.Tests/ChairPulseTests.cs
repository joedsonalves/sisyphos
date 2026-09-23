using Xunit;

using Sisyphos.Core.Context;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Watch;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The five and a half hours nobody noticed.
/// </summary>
/// <remarks>
/// ⚠️ Measured 07/09/2026. Both chairs hit the account's rolling limit at 08:26 and were told
/// "You've hit your session limit — resets 11:50am". The reset came and went. At 13:57 the tool
/// still answered <c>"Not parked. Work."</c>, the worker's turn had been open for 5h44m, and the
/// supervisor had stopped to ask the operator a question and was still waiting for it.
/// </remarks>
public sealed class ChairPulseTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    // ---- the wall the detector could not see -------------------------------------------------

    [Fact]
    public void The_wall_claude_code_actually_prints_is_recognised()
    {
        // ⚠️ The exact sentence, character for character. The old pattern named the words someone
        // had thought of — "usage limit", "rate limit" — and this one says "session limit", so the
        // tool reported "Not parked. Work." at a wall both chairs were standing dead against.
        var signal = QuotaDetector.Inspect(
            "You've hit your session limit — resets 11:50am (America/Sao_Paulo)",
            new DateTimeOffset(2026, 9, 7, 8, 26, 0, TimeSpan.Zero));

        Assert.Equal(QuotaKind.RollingWindow, signal.Kind);
        Assert.NotNull(signal.ResetsAt);
        Assert.Equal(11, signal.ResetsAt!.Value.Hour);
        Assert.Equal(50, signal.ResetsAt.Value.Minute);
    }

    [Theory]
    [InlineData("You've hit your session limit", QuotaKind.RollingWindow)]
    [InlineData("You've hit your usage limit", QuotaKind.RollingWindow)]
    [InlineData("You've reached your five-hour limit", QuotaKind.RollingWindow)]
    [InlineData("Session limit reached", QuotaKind.RollingWindow)]
    [InlineData("You've hit your weekly limit", QuotaKind.Weekly)]
    public void A_limit_is_a_limit_whatever_word_sits_in_front_of_it(string said, QuotaKind expected)
    {
        // The weekly one still has to win, because it is tested first and is the expensive one to
        // misread: a week of waiting retried every half hour is a week of hammering a wall.
        Assert.Equal(expected, QuotaDetector.Inspect(said, Noon).Kind);
    }

    // ---- reading it from the transcript ------------------------------------------------------

    private sealed record Rig(SisyphosHost Host, ChairPulse Pulse, string Home);

    private static Rig Build(TestWorkspace space)
    {
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, new FakeClock(Noon), new FileChairMemory(paths));
        var ceiling = new CeilingWatch(host);

        return new Rig(host, new ChairPulse(host, ceiling), Path.Combine(space.Root, "home"));
    }

    private static void Transcript(Rig rig, ChairKind chair, params string[] lines)
    {
        var session = rig.Host.ChairFor(chair).Current ?? rig.Host.Seat(chair);
        var folder = ContextMeter.FolderFor(rig.Host.Paths.RepositoryRoot, rig.Home);
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, $"{Guid.NewGuid():D}.jsonl"), lines);

        new SessionTrail(rig.Host.Paths, rig.Host.Clock).Learn(chair, session, rig.Home);
    }

    private static string Said(string text) =>
        $"{{\"type\":\"assistant\",\"message\":{{\"content\":[{{\"type\":\"text\",\"text\":\"{text}\"}}]}}}}";

    private const string Asked =
        "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"AskUserQuestion\"}]}}";

    private const string Answered =
        "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\"}]}}";

    [Fact]
    public void A_chair_with_no_transcript_has_no_pulse_and_that_is_not_a_failure()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);

        Assert.False(rig.Pulse.Read(ChairKind.Worker, rig.Home).Measured);
    }

    [Fact]
    public void The_wall_is_read_from_the_transcript_without_the_session_reporting_it()
    {
        // ⚠️ The whole point. The session that hit the wall is by definition the one that cannot
        // run `sisyphos quota` to say so, and that was the only way this arrived.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(
            rig,
            ChairKind.Worker,
            Said("Now the CLI verbs and the window, then build."),
            Said("You've hit your session limit — resets 11:50am (America/Sao_Paulo)"));

        var felt = rig.Pulse.Read(ChairKind.Worker, rig.Home);

        Assert.True(felt.Wall.Exhausted);
        Assert.Equal(QuotaKind.RollingWindow, felt.Wall.Kind);
    }

    [Fact]
    public void The_wall_is_still_found_after_the_session_kept_writing()
    {
        // Claude Code prints the notice and then goes on writing — a title, bookkeeping, a summary.
        // A check that reads only the last thing said loses the notice within seconds.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(
            rig,
            ChairKind.Worker,
            Said("You've hit your session limit — resets 11:50am (America/Sao_Paulo)"),
            Said("Wrapping up."),
            Said("Done for now."));

        Assert.True(rig.Pulse.Read(ChairKind.Worker, rig.Home).Wall.Exhausted);
    }

    [Fact]
    public void A_chair_that_asked_and_stopped_is_visible_as_waiting()
    {
        // ⚠️ From outside, "thinking hard" and "waiting for a human who is asleep" look identical.
        // In the transcript they do not look alike at all.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(rig, ChairKind.Supervisor, Said("The worker strayed into promotion. What do you want done?"), Asked);

        Assert.True(rig.Pulse.Read(ChairKind.Supervisor, rig.Home).Waiting);
    }

    [Fact]
    public void A_question_that_was_answered_is_not_a_chair_standing_still()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(rig, ChairKind.Supervisor, Asked, Answered, Said("Right, carrying on."));

        Assert.False(rig.Pulse.Read(ChairKind.Supervisor, rig.Home).Waiting);
    }

    [Fact]
    public void Working_normally_is_neither_walled_nor_waiting()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(rig, ChairKind.Worker, Said("Reading SelfBuild.cs."), Said("Now the tests."));

        var felt = rig.Pulse.Read(ChairKind.Worker, rig.Home);

        Assert.True(felt.Measured);
        Assert.False(felt.Waiting);
        Assert.False(felt.Wall.Exhausted);
        Assert.Equal("Now the tests.", felt.LastSaid);
    }

    // ---- what it ran, and when it last wrote ------------------------------------------------

    private static string Ran(string tool, string command, DateTimeOffset at) =>
        $"{{\"type\":\"assistant\",\"timestamp\":\"{at:O}\",\"message\":{{\"content\":[" +
        $"{{\"type\":\"tool_use\",\"id\":\"toolu_1\",\"name\":\"{tool}\",\"input\":{{\"command\":\"{command}\",\"description\":\"x\"}}}}]}}}}";

    [Fact]
    public void The_commands_a_chair_ran_in_its_own_shell_are_read_without_being_reported()
    {
        // ⚠️ The destructive-git wire used to see only what a chair chose to post to the bridge. The
        // transcript records every shell call the session makes, in either shell it has.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(
            rig,
            ChairKind.Worker,
            Said("Cleaning up before the next attempt."),
            Ran("Bash", "git reset --hard HEAD~2", Noon.AddMinutes(1)),
            Ran("PowerShell", "dotnet test tests/Sisyphos.Core.Tests", Noon.AddMinutes(2)),
            Asked);

        var ran = rig.Pulse.Read(ChairKind.Worker, rig.Home).Ran;

        Assert.Equal(["git reset --hard HEAD~2", "dotnet test tests/Sisyphos.Core.Tests"], ran.Select(r => r.Command));
        Assert.Equal(Noon.AddMinutes(1), ran[0].At);
    }

    [Fact]
    public void A_tool_call_that_is_not_a_shell_is_not_a_command()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(rig, ChairKind.Worker, Ran("Read", "not a command at all", Noon), Asked);

        Assert.Empty(rig.Pulse.Read(ChairKind.Worker, rig.Home).Ran);
    }

    [Fact]
    public void The_last_time_the_transcript_was_written_is_readable_as_a_heartbeat()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        Transcript(rig, ChairKind.Worker, Said("working"));

        rig.Pulse.Read(ChairKind.Worker, rig.Home);
        var beat = rig.Pulse.LastWritten(ChairKind.Worker);

        Assert.NotNull(beat);
        Assert.InRange(DateTimeOffset.UtcNow - beat!.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_chair_with_no_transcript_has_no_heartbeat()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);

        Assert.Null(rig.Pulse.LastWritten(ChairKind.Worker));
    }

    // ---- coming back ------------------------------------------------------------------------

    [Fact]
    public void The_park_is_still_readable_after_it_expires()
    {
        // ⚠️ The interesting moment is the one Current() hides. Nothing happens when a park runs
        // out: the session is at a prompt it stopped answering hours ago, and a window reopening is
        // invisible from in there. To say "carry on, and here is the turn you still owe", the tool
        // has to still know what the park was after it stopped being one.
        using var space = TestWorkspace.Create();

        // The hour the real wall was hit, so "resets 11:50am" means later today rather than
        // tomorrow — which is the reading that made this a five-hour park and not a day-long one.
        var hitTheWall = new DateTimeOffset(2026, 9, 7, 8, 26, 0, TimeSpan.Zero);
        var clock = new FakeClock(hitTheWall);
        var quota = new QuotaWatch(space.Host.Paths, clock);

        quota.Report(
            QuotaDetector.Inspect("You've hit your session limit — resets 11:50am", hitTheWall),
            ChairKind.Worker,
            "t0001-worker");

        // ⚠️ Advanced past the park rather than by a fixed six hours. "11:50am" is the operator's
        // local time, so how far away it is depends on the zone this test runs in — and pinning six
        // hours quietly asserted that the tool reads the clock as UTC, which is the bug that left a
        // real pair parked twenty hours past its reset. What is under test here is that an expired
        // park stays readable, not how long it lasted.
        clock.Advance(quota.Last()!.Until - clock.GetUtcNow() + TimeSpan.FromHours(1));

        Assert.Null(quota.Current());
        Assert.Equal("t0001-worker", quota.Last()!.OpenTurnId);
    }

    [Fact]
    public void A_chair_is_told_the_window_reopened_once_and_not_twice_a_minute()
    {
        using var space = TestWorkspace.Create();
        var quota = new QuotaWatch(space.Host.Paths, new FakeClock(Noon));
        quota.Report(QuotaDetector.Inspect("usage limit reached", Noon), ChairKind.Worker, null);

        Assert.False(quota.AlreadyBack(ChairKind.Worker));

        quota.CameBack(ChairKind.Worker);

        Assert.True(quota.AlreadyBack(ChairKind.Worker));
        Assert.False(quota.AlreadyBack(ChairKind.Supervisor));
    }
}
