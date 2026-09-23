using System.Text.Json;

using Xunit;

using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Reporting;
using Sisyphos.Core.Safety;

namespace Sisyphos.Core.Tests;

/// <summary>
/// What the operator reads in the morning, read from what the tool wrote during the night.
/// </summary>
public sealed class MorningReportTests
{
    private static readonly DateTimeOffset Morning = new(2026, 9, 24, 9, 0, 0, TimeSpan.Zero);

    private static void Verdict(TestWorkspace space, string rung, DateTimeOffset given, string outcome = "Accepted", string gate = "passed", bool against = false, params string[] flags)
    {
        var line = JsonSerializer.Serialize(new
        {
            turn = "t0001-worker",
            cycle = 1,
            outcome,
            floor = "Reading",
            rung,
            gate,
            againstTheGate = against,
            flags,
            files = 1,
            added = 1,
            removed = 0,
            given,
        });

        File.AppendAllText(Path.Combine(space.Host.Paths.StateRoot, "verdicts.jsonl"), line + "\n");
    }

    [Fact]
    public void The_night_is_counted_from_the_verdict_log_and_only_the_night()
    {
        using var space = TestWorkspace.Create();
        Verdict(space, "Audit", Morning.AddDays(-3));
        Verdict(space, "Reading", Morning.AddHours(-5));
        Verdict(space, "Sample", Morning.AddHours(-4), outcome: "Returned", gate: "failed", flags: "contradiction");
        Verdict(space, "Reading", Morning.AddHours(-3), gate: "failed", against: true);

        var report = MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning);

        Assert.Contains("cycles judged: 3", report, StringComparison.Ordinal);
        Assert.Contains("2 accepted, 1 returned", report, StringComparison.Ordinal);
        Assert.Contains("1 accepted AGAINST the gate", report, StringComparison.Ordinal);
        Assert.Contains("T0 reading 2 · T1 sample 1 · T2 inspection 0 · T3 audit 0", report, StringComparison.Ordinal);
        Assert.Contains("contradiction ×1", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Ten_cycles_with_no_audit_say_the_ladder_may_have_become_a_stamp()
    {
        using var space = TestWorkspace.Create();
        for (var i = 0; i < 10; i++)
        {
            Verdict(space, "Reading", Morning.AddHours(-10 + i));
        }

        Assert.Contains("the ladder may have become a stamp", MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning), StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_on_more_than_a_tenth_says_the_supervisor_may_have_become_a_second_worker()
    {
        using var space = TestWorkspace.Create();
        Verdict(space, "Audit", Morning.AddHours(-3));
        Verdict(space, "Audit", Morning.AddHours(-2));
        Verdict(space, "Reading", Morning.AddHours(-1));

        Assert.Contains("second worker", MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning), StringComparison.Ordinal);
    }

    [Fact]
    public void A_stop_is_the_first_thing_said()
    {
        using var space = TestWorkspace.Create();
        new StopSign(space.Host.Paths).Raise("the worker chair", "a bot it could not stop");

        var report = MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning);

        Assert.True(report.IndexOf("STOPPED by the worker chair", StringComparison.Ordinal) < report.IndexOf("cycles judged", StringComparison.Ordinal));
    }

    [Fact]
    public void What_was_asked_without_the_operator_is_listed_with_what_the_pair_did_meanwhile()
    {
        using var space = TestWorkspace.Create();
        new Interview(space.Host.Paths).Ask("Which exchange?", "the keys differ", "trading on the Binance testnet", ChairKind.Worker, "worker-1");

        var report = MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning);

        Assert.Contains("1 open", report, StringComparison.Ordinal);
        Assert.Contains("Which exchange?", report, StringComparison.Ordinal);
        Assert.Contains("trading on the Binance testnet", report, StringComparison.Ordinal);
    }

    [Fact]
    public void The_clock_says_how_many_calls_went_out_how_many_late_and_whether_any_was_lost()
    {
        using var space = TestWorkspace.Create();
        File.WriteAllLines(Path.Combine(space.Host.Paths.StateRoot, "clock.log"),
        [
            "2026-09-24 01:00:05Z  fired a0001 cadence for the worker at 01:00:05Z",
            "2026-09-24 04:02:10Z  fired a0002 cadence for the worker at 03:00:05Z, 1 h 02 min late",
            "2026-09-24 05:00:00Z  LOST a0003 nap for the worker at 04:55:00Z after 10 tries — no window",
            "2026-09-20 05:00:00Z  fired a0000 nap for the worker at 05:00:00Z",
        ]);

        var report = MorningReport.Compose(space.Host.Paths, Morning.AddHours(-12), Morning);

        Assert.Contains("the clock: 2 call(s), 1 late, ⚠️ 1 LOST", report, StringComparison.Ordinal);
    }
}
