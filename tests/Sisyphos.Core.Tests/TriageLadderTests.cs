using Xunit;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The ladder: how deep the supervisor has to start, and which model pays for it.
/// </summary>
/// <remarks>
/// ⚠️ Every trigger here is computed from something measured. None of them depends on the
/// supervisor noticing anything, and that is the point of testing them at all: judgement costs a
/// turn, watching costs nothing, and a condition that relies on being spotted is the one missed on
/// the night it matters.
/// </remarks>
public sealed class TriageLadderTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

    private static GateReading Passing() => new(
        [new StepResult(new GateStep("build", "dotnet", "build"), true, 0, TimeSpan.FromSeconds(3), "ok")],
        Noon);

    private static GateReading Failing() => new(
        [new StepResult(new GateStep("tests", "dotnet", "test"), false, 1, TimeSpan.FromSeconds(9), "3 failed")],
        Noon);

    private static Dossier Turn(
        TestWorkspace space,
        string claims = "did what was asked",
        GateReading? gate = null,
        params ChangedFile[] files)
    {
        var envelope = TurnEnvelope.From("did it", "asked to", string.Join(',', files.Select(f => f.Path)), claims, "the edge cases", "next thing");

        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.CloseTurn(space.Host.OpenTurn(ChairKind.Worker).Id, envelope);

        return Dossier.Compose(
            turn,
            envelope,
            gate ?? Passing(),
            new RepoReading(files.Length == 0 ? [new ChangedFile("src/a.cs", 10, 1)] : files, "main", "abc1234"));
    }

    private static TriageLadder Ladder(TestWorkspace space) => new(space.Host.Paths);

    [Fact]
    public void An_ordinary_turn_starts_at_the_bottom_with_nothing_forcing_it_up()
    {
        // T0 has to dominate or the whole cost thesis fails. A ladder that finds a reason to climb
        // on every turn is a supervisor that has become a second worker.
        using var space = TestWorkspace.Create();
        var decision = Ladder(space).Decide(
            Turn(space, "wrote it, tests cover it", null, new ChangedFile("src/a.cs", 20, 2), new ChangedFile("tests/ATests.cs", 15, 0)),
            []);

        Assert.Equal(Rung.Reading, decision.Floor);
        Assert.False(decision.Forced);
        Assert.Empty(decision.Because);
    }

    [Fact]
    public void The_model_is_the_one_in_force_when_the_turn_is_judged_not_when_the_ladder_was_built()
    {
        // The operator picks a model in the window while the bridge is up; the next dossier is judged
        // on it, with no restart of the process that holds the night.
        using var space = TestWorkspace.Create();
        var plan = ModelPlan.Default;
        var ladder = new TriageLadder(space.Host.Paths, ModelPlan.Default) { Plan = () => plan };

        plan = ModelPlan.Default.PinnedTo("claude-fable-5-1");
        var decision = ladder.Decide(
            Turn(space, "wrote it, tests cover it", null, new ChangedFile("src/a.cs", 20, 2), new ChangedFile("tests/ATests.cs", 15, 0)),
            []);

        Assert.Equal("claude-fable-5-1", decision.Model);
    }

    [Fact]
    public void A_contradiction_goes_straight_to_the_top()
    {
        // ⚠️ Without discussion. Somebody did not run what they said they ran, and the question is
        // no longer this turn — it is what else is untrue.
        using var space = TestWorkspace.Create();
        var decision = Ladder(space).Decide(Turn(space, "all tests pass now", Failing()), []);

        Assert.Equal(Rung.Audit, decision.Floor);
        Assert.Contains(decision.Because, r => r.Contains("what else is untrue", StringComparison.Ordinal));
    }

    [Fact]
    public void An_abandoned_turn_goes_to_the_top_too()
    {
        using var space = TestWorkspace.Create();
        var envelope = TurnEnvelope.Abandoned("stopped talking");
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.CloseTurn(space.Host.OpenTurn(ChairKind.Worker).Id, envelope);
        var dossier = Dossier.Compose(turn, envelope, Passing(), new RepoReading([], "main", "abc"));

        Assert.Equal(Rung.Audit, Ladder(space).Decide(dossier, []).Floor);
    }

    [Fact]
    public void A_gate_that_measured_nothing_is_worse_than_one_that_failed()
    {
        // A failure is information. Nothing measured is a claim with no counterweight, and reading
        // the dossier alone would be accepting it on the session's word.
        using var space = TestWorkspace.Create();
        var nothing = Ladder(space).Decide(Turn(space, "fine", new GateReading([], Noon)), []);

        using var other = TestWorkspace.Create();
        var failed = Ladder(other).Decide(Turn(other, "not finished yet", Failing()), []);

        Assert.Equal(Rung.Inspection, nothing.Floor);
        Assert.Equal(Rung.Sample, failed.Floor);
        Assert.True(nothing.Floor > failed.Floor);
    }

    [Fact]
    public void Touching_something_sensitive_forces_a_look()
    {
        // The things whose quiet change would make every other check meaningless.
        using var space = TestWorkspace.Create();
        var decision = Ladder(space).Decide(
            Turn(space, "tidied up", null, new ChangedFile(".gitignore", 2, 0), new ChangedFile("src/a.cs", 5, 0)),
            []);

        Assert.Equal(Rung.Inspection, decision.Floor);
        Assert.Contains(decision.Because, r => r.Contains(".gitignore", StringComparison.Ordinal));
    }

    [Fact]
    public void The_sensitive_list_can_be_replaced_and_a_broken_one_falls_back_to_the_defaults()
    {
        // ⚠️ Failing closed: this list only ever makes the supervisor look harder, so an unreadable
        // file costing a deeper audit is the cheap direction. The expensive one is the audit that
        // would have caught the gate being edited.
        using var space = TestWorkspace.Create();
        var file = space.Host.Paths.SensitiveFile;

        File.WriteAllText(file, """["only-this-one.txt"]""");
        Assert.Equal(["only-this-one.txt"], Ladder(space).Sensitive());

        File.WriteAllText(file, "{ not json at all");
        Assert.Contains(".gitignore", Ladder(space).Sensitive());
    }

    [Fact]
    public void Deleting_far_more_than_was_written_is_worth_a_look()
    {
        using var space = TestWorkspace.Create();
        var decision = Ladder(space).Decide(Turn(space, "removed dead code", null, new ChangedFile("src/old.cs", 3, 500)), []);

        Assert.Equal(Rung.Inspection, decision.Floor);
    }

    [Fact]
    public void After_enough_quiet_cycles_a_deep_look_is_forced()
    {
        // ⚠️ Sampling, not suspicion. Without it the ladder settles at the bottom within an
        // afternoon: every turn looks fine, so every turn is read and accepted — including the
        // first one that was not fine.
        using var space = TestWorkspace.Create();
        var ladder = new TriageLadder(space.Host.Paths) { RotationEvery = 3 };

        var history = new List<Dossier>();
        for (var i = 0; i < 3; i++)
        {
            using var quiet = TestWorkspace.Create();
            history.Add(Turn(quiet, "fine", null, new ChangedFile($"src/{i}.cs", 5, 0)));
        }

        var decision = ladder.Decide(Turn(space, "fine", null, new ChangedFile("src/new.cs", 4, 0)), history);

        Assert.Equal(Rung.Inspection, decision.Floor);
        Assert.Contains(decision.Because, r => r.Contains("sampling, not distrust", StringComparison.Ordinal));
    }

    [Fact]
    public void A_supervisor_that_went_deep_on_its_own_resets_the_rotation_clock()
    {
        // The point is that a deep look happened recently, not that the tool forced one.
        using var space = TestWorkspace.Create();
        var deep = Turn(space, "fine", null, new ChangedFile("src/a.cs", 1, 0));
        deep.RungUsed = Rung.Audit;

        using var later = TestWorkspace.Create();
        var since = Turn(later, "fine", null, new ChangedFile("src/b.cs", 1, 0));

        Assert.Equal(0, TriageLadder.CyclesSinceADeepLook([deep]));
        Assert.Equal(1, TriageLadder.CyclesSinceADeepLook([deep, since]));
    }

    [Fact]
    public void The_third_cycle_in_a_row_on_one_file_says_the_approach_is_not_working()
    {
        using var space = TestWorkspace.Create();
        var ladder = new TriageLadder(space.Host.Paths) { RepetitionAfter = 3, RotationEvery = 99 };

        var history = new List<Dossier>();
        for (var i = 0; i < 2; i++)
        {
            using var earlier = TestWorkspace.Create();
            history.Add(Turn(earlier, "another go", null, new ChangedFile("src/stubborn.cs", 12, 8)));
        }

        var decision = ladder.Decide(Turn(space, "another go", null, new ChangedFile("src/stubborn.cs", 9, 7)), history);

        Assert.Equal(Rung.Inspection, decision.Floor);
        Assert.Contains(decision.Because, r => r.Contains("stubborn.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void The_rung_chooses_the_model_and_the_cheap_rungs_get_the_cheap_one()
    {
        // ⚠️ The lever the operator's cipher question uncovered. The rung already decides how much
        // judgement to buy; it decides the currency too. Reading a dossier and hunting a bug are
        // not the same work.
        var plan = ModelPlan.Default;

        Assert.Equal(plan.Reading, plan.For(Rung.Reading));
        Assert.Equal(plan.Audit, plan.For(Rung.Audit));
        Assert.NotEqual(plan.For(Rung.Reading), plan.For(Rung.Audit));
        Assert.Equal("claude-opus-5", plan.Worker);
    }

    [Fact]
    public void The_decision_carries_the_model_for_the_floor_it_set()
    {
        using var space = TestWorkspace.Create();
        var ladder = Ladder(space);

        var ordinary = ladder.Decide(Turn(space, "wrote it, tests cover it", null, new ChangedFile("tests/A.cs", 3, 0)), []);
        Assert.Equal(ModelPlan.Default.Reading, ordinary.Model);

        using var other = TestWorkspace.Create();
        var contradicted = ladder.Decide(Turn(other, "everything passes", Failing()), []);
        Assert.Equal(ModelPlan.Default.Audit, contradicted.Model);
    }

    [Fact]
    public void A_supervisor_may_go_deeper_than_the_floor_and_may_not_record_shallower()
    {
        // ⚠️ A floor, never a ceiling — and never lowered in the record either, or a mistaken report
        // resets the rotation counter and buys the ladder a permanent holiday.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var engine = new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths));

        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);
        var dossier = engine.CloseTurn(turn.Id, TurnEnvelope.From("did", "why", null, "fine", "the edges", "next"));

        engine.RecordVerdict(turn.Id, true, "read it, it is fine", "carry on", Rung.Audit);
        Assert.Equal(Rung.Audit, dossier.RungUsed);

        using var other = TestWorkspace.Create();
        var otherPaths = other.Host.Paths;
        var second = new PairEngine(other.Host, new MachineGate(otherPaths), new RepoFacts(otherPaths));
        other.Host.Seat(ChairKind.Worker);
        var deep = other.Host.OpenTurn(ChairKind.Worker);

        // An abandoned envelope puts the floor at Audit.
        var forced = second.CloseTurn(deep.Id, TurnEnvelope.Abandoned("went quiet"));
        Assert.Equal(Rung.Audit, forced.Floor);

        second.RecordVerdict(deep.Id, false, "sending it back", "try again", Rung.Reading);
        Assert.Equal(Rung.Audit, forced.RungUsed);
    }
}
