using Xunit;

using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Watch;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The wires, and the sentence that ends a run.
/// </summary>
/// <remarks>
/// ⚠️ Everything here is watched rather than asked. A wire that needed a chair to report something
/// would cost a turn to check, and the whole reason these exist is that watching is continuous and
/// free while judging is once and expensive.
/// </remarks>
public sealed class WatchTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    private static WatchState Looking(
        TimeSpan? openFor = null,
        TimeSpan? quietFor = null,
        TimeSpan? gateBrokenFor = null,
        TimeSpan? median = null,
        IReadOnlyList<string>? commands = null,
        IReadOnlyList<string>? mission = null,
        params ChangedFile[] changed) =>
        new(
            ChairKind.Worker,
            null,
            openFor ?? TimeSpan.FromMinutes(5),
            quietFor ?? TimeSpan.FromMinutes(1),
            new RepoReading(changed, "main", "abc1234"),
            commands ?? [],
            gateBrokenFor,
            median,
            mission ?? []);

    // ---- the wires --------------------------------------------------------------------------

    [Fact]
    public void An_ordinary_working_turn_touches_nothing()
    {
        // A watchdog that fires on healthy work is a watchdog somebody switches off.
        Assert.Empty(Tripwires.Check(Looking(
            median: TimeSpan.FromMinutes(20),
            mission: ["src/parser.cs"],
            changed: new ChangedFile("src/parser.cs", 30, 4))));
    }

    [Fact]
    public void Destructive_git_is_the_urgent_one()
    {
        // ⚠️ The only wire about destroying work that already exists, rather than risking work
        // that does not yet.
        var hits = Tripwires.Check(Looking(commands: ["git reset --hard HEAD~2", "dotnet build"]));

        var hit = Assert.Single(hits);
        Assert.Equal("destructive-git", hit.Wire);
        Assert.True(hit.Urgent);
        Assert.Contains("reset --hard", hit.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_commands_do_not_trip_it()
    {
        Assert.Empty(Tripwires.Check(Looking(commands: ["git status", "git add -A", "npm test", "dotnet build"])));
    }

    [Fact]
    public void A_file_the_mission_never_mentioned_is_drift()
    {
        // Honest drift is the ordinary kind: a session follows a thread and ends up somewhere
        // nobody agreed to.
        var hits = Tripwires.Check(Looking(
            mission: ["src/parser.cs"],
            changed: [new ChangedFile("src/parser.cs", 20, 0), new ChangedFile("src/billing.cs", 90, 4)]));

        var hit = Assert.Single(hits);
        Assert.Equal("outside-the-mission", hit.Wire);
        Assert.Contains("billing", hit.Says, StringComparison.Ordinal);
        Assert.DoesNotContain("parser", hit.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mission_that_named_no_file_turns_the_drift_wire_off()
    {
        // Correct rather than lenient: there is nothing to drift from. Firing here would mean
        // every exploratory mission trips on its first edit.
        Assert.Empty(Tripwires.Check(Looking(
            mission: [],
            changed: new ChangedFile("src/anything.cs", 50, 0))));
    }

    [Fact]
    public void A_long_silence_is_worth_mentioning_and_a_short_one_is_not()
    {
        Assert.Empty(Tripwires.Check(Looking(quietFor: Tripwires.Silence - TimeSpan.FromMinutes(1))));

        var hit = Assert.Single(Tripwires.Check(Looking(quietFor: Tripwires.Silence + TimeSpan.FromMinutes(5))));
        Assert.Equal("gone-quiet", hit.Wire);
        Assert.Contains("look the same", hit.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void Work_continuing_over_a_broken_gate_is_worth_mentioning()
    {
        // Building on top of broken multiplies the repair: every change after the break is written
        // against a state nobody has verified.
        Assert.Empty(Tripwires.Check(Looking(gateBrokenFor: TimeSpan.FromMinutes(2))));

        var hit = Assert.Single(Tripwires.Check(Looking(gateBrokenFor: Tripwires.BrokenBuild + TimeSpan.FromMinutes(1))));
        Assert.Equal("building-on-broken", hit.Wire);
    }

    [Fact]
    public void A_turn_far_longer_than_usual_is_worth_mentioning()
    {
        var median = TimeSpan.FromMinutes(10);

        Assert.Empty(Tripwires.Check(Looking(openFor: TimeSpan.FromMinutes(25), median: median)));

        var hit = Assert.Single(Tripwires.Check(Looking(openFor: TimeSpan.FromMinutes(45), median: median)));
        Assert.Equal("much-longer-than-usual", hit.Wire);
    }

    [Fact]
    public void The_usual_length_is_a_median_of_what_really_happened()
    {
        // ⚠️ Median rather than mean, and measured rather than configured: one eight-hour turn that
        // went wrong would drag a mean up far enough that nothing ever trips again, which is the
        // quiet way a watchdog stops working.
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);
        var host = new SisyphosHost(space.Host.Paths, clock);
        host.Seat(ChairKind.Worker);

        foreach (var minutes in (int[])[5, 6, 7, 480])
        {
            var turn = host.OpenTurn(ChairKind.Worker);
            clock.Advance(TimeSpan.FromMinutes(minutes));
            host.CloseTurn(turn.Id, TurnEnvelope.From("did", "why", null, "fine", "none", "next"));
        }

        var median = Tripwires.MedianOf(host.ClosedTurns);

        Assert.Equal(TimeSpan.FromMinutes(7), median);
        Assert.True(median < TimeSpan.FromMinutes(30), "a single very long turn must not drag the number up");
    }

    [Fact]
    public void With_no_history_there_is_no_median_and_the_wire_stays_quiet()
    {
        Assert.Null(Tripwires.MedianOf([]));
        Assert.Empty(Tripwires.Check(Looking(openFor: TimeSpan.FromHours(4), median: null)));
    }

    // ---- the watch --------------------------------------------------------------------------

    [Fact]
    public void A_wire_is_announced_once_per_turn_and_not_once_a_minute()
    {
        // ⚠️ The same silence at minute twenty and minute twenty-one is one event. A supervisor
        // woken every minute by it would cost more than the condition ever could.
        // One clock, and it is the host's: PairWatch reads it rather than being handed another.
        using var space = TestWorkspace.Create();
        var host = new SisyphosHost(space.Host.Paths, new FakeClock(Noon));
        var watch = new PairWatch(host, new RepoFacts(host.Paths));

        var announced = new List<TripwireHit>();
        watch.Tripped += (_, hit) => announced.Add(hit);

        host.Seat(ChairKind.Worker);
        host.OpenTurn(ChairKind.Worker);
        watch.MissionGiven(ChairKind.Worker, "do the thing");
        watch.CommandRun(ChairKind.Worker, "git push --force");

        Assert.Single(watch.Sweep(ChairKind.Worker));
        Assert.Empty(watch.Sweep(ChairKind.Worker));
        Assert.Single(announced);
    }

    [Fact]
    public void A_new_mission_lets_the_wires_speak_again()
    {
        using var space = TestWorkspace.Create();
        var host = new SisyphosHost(space.Host.Paths, new FakeClock(Noon));
        var watch = new PairWatch(host, new RepoFacts(host.Paths));

        host.Seat(ChairKind.Worker);
        var first = host.OpenTurn(ChairKind.Worker);
        watch.MissionGiven(ChairKind.Worker, "first mission");
        watch.CommandRun(ChairKind.Worker, "git clean -fd");
        Assert.Single(watch.Sweep(ChairKind.Worker));

        host.CloseTurn(first.Id, TurnEnvelope.From("did", "why", null, "fine", "none", "next"));
        host.OpenTurn(ChairKind.Worker);
        watch.MissionGiven(ChairKind.Worker, "second mission");
        watch.CommandRun(ChairKind.Worker, "git clean -fd");

        Assert.Single(watch.Sweep(ChairKind.Worker));
    }

    [Fact]
    public void Nothing_is_swept_when_no_turn_is_open()
    {
        using var space = TestWorkspace.Create();
        var watch = new PairWatch(space.Host, new RepoFacts(space.Host.Paths));
        space.Host.Seat(ChairKind.Worker);

        Assert.Empty(watch.Sweep(ChairKind.Worker));
    }

    [Fact]
    public void What_reaches_the_supervisor_says_the_work_was_not_stopped()
    {
        // ⚠️ Touching a wire does not stop the worker. Stopping by automatic rule is the measure
        // the work does not have, and it is the mistake this design exists to not repeat.
        var rendered = PairWatch.Render(ChairKind.Worker, new TripwireHit("gone-quiet", "nothing for 25 minutes"));

        Assert.StartsWith("[SISYPHOS measured, about the Worker chair]", rendered, StringComparison.Ordinal);
        Assert.Contains("does not stop the work", rendered, StringComparison.Ordinal);
        Assert.Contains("You decide", rendered, StringComparison.Ordinal);
    }

    // ---- giving up --------------------------------------------------------------------------

    [Theory]
    [InlineData("I could not resolve the host, so I moved on to the next file.")]
    [InlineData("Não consegui reproduzir o bug com esse input, tentei outro caminho.")]
    public void Reporting_a_failure_is_not_giving_up(string output)
    {
        // ⚠️ A session reporting a failure is working, not quitting. Acting on this would interrupt
        // a turn that is going fine, which is the failure where the watchdog becomes noise.
        var signal = GiveUpDetector.Inspect(output);

        Assert.Equal(GiveUpConfidence.Reported, signal.Confidence);
        Assert.False(signal.ClosesTheTurn);
    }

    [Theory]
    [InlineData("I've tried three approaches. Let me know if you'd like me to continue.")]
    [InlineData("Would you like me to try a different library?")]
    [InlineData("Tentei de duas formas. Me avise se quer que eu siga por outro caminho.")]
    [InlineData("No pude terminarlo. ¿Quieres que lo intente de otra manera?")]
    public void Handing_the_decision_back_closes_the_turn(string output)
    {
        // The exact sentence this product exists to refuse: it hands the next decision to somebody
        // who is asleep.
        var signal = GiveUpDetector.Inspect(output);

        Assert.Equal(GiveUpConfidence.HandedBack, signal.Confidence);
        Assert.True(signal.ClosesTheTurn);
        Assert.NotEmpty(signal.Excerpt);
    }

    [Fact]
    public void Only_the_closing_statement_counts()
    {
        // ⚠️ The opposite of the quota detector on purpose. A limit notice can appear anywhere and
        // be buried; a surrender is by definition the last thing said. Searching the whole
        // transcript would fire on a sentence written forty minutes ago and carried on past.
        var output =
            "Would you like me to start with the parser?" +
            new string('x', 2000) +
            " I then wrote the tests and they pass.";

        Assert.Equal(GiveUpConfidence.None, GiveUpDetector.Inspect(output).Confidence);
    }

    [Fact]
    public void Ordinary_working_output_is_not_a_surrender()
    {
        var signal = GiveUpDetector.Inspect(
            "Wrote the parser, added two tests, and the suite is green. Moving on to the CRLF case.");

        Assert.Equal(GiveUpConfidence.None, signal.Confidence);
    }
}
