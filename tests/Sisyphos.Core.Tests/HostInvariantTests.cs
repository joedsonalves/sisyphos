using Xunit;

using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The two invariants the host exists to hold, and the states around them.
/// </summary>
/// <remarks>
/// These are the tests that are allowed to look paranoid. Both invariants are violated by races
/// that only happen when nobody is watching — a detector and a session closing the same turn, a
/// second ceiling reached while a chair is already handing off — so a suite that only exercises
/// the happy path would pass for months and then let the pair run all night in a state its own
/// design calls impossible.
/// </remarks>
public sealed class HostInvariantTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

    private static TurnEnvelope Envelope(string did = "changed the thing") =>
        TurnEnvelope.From(did, "because it was broken", "src/a.cs,src/b.cs", "it builds", "nothing about b", "none");

    [Fact]
    public void A_turn_closes_once()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        space.Host.CloseTurn(turn.Id, Envelope());

        var second = Assert.Throws<InvalidOperationException>(
            () => space.Host.CloseTurn(turn.Id, TurnEnvelope.Abandoned("session went quiet")));

        Assert.Contains("closes once", second.Message);
    }

    [Fact]
    public void The_first_close_keeps_the_envelope_the_second_would_have_replaced()
    {
        // The race that matters: the worker runs `sisyphos turn` at the same moment the give-up
        // detector decides it never will. Whichever loses, what the supervisor reads has to be
        // one envelope — and never an empty abandoned one written over an honest one.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        space.Host.CloseTurn(turn.Id, Envelope("wrote the parser"));
        try
        {
            space.Host.CloseTurn(turn.Id, TurnEnvelope.Abandoned("no output for 20 minutes"));
        }
        catch (InvalidOperationException)
        {
            // Expected, and asserted in the test above. Here the point is what survived it.
        }

        Assert.Equal("wrote the parser", turn.Envelope!.Did);
        Assert.False(turn.Envelope.IsAbandoned);
    }

    [Fact]
    public void Only_one_of_many_racing_closers_wins()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        var closed = 0;
        var refused = 0;

        Parallel.For(0, 32, i =>
        {
            try
            {
                space.Host.CloseTurn(turn.Id, Envelope($"closer {i}"));
                Interlocked.Increment(ref closed);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref refused);
            }
        });

        Assert.Equal(1, closed);
        Assert.Equal(31, refused);
        Assert.Single(space.Host.ClosedTurns);
    }

    [Fact]
    public void Closing_a_turn_nobody_opened_is_a_lookup_failure_not_an_invariant_one()
    {
        // Different exception on purpose: an unknown id is a caller passing garbage, while a
        // second close is the loop being somewhere it cannot be. Collapsing them would hide the
        // second behind the noise of the first.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);

        Assert.Throws<KeyNotFoundException>(() => space.Host.CloseTurn("t0009-worker", Envelope()));
    }

    [Fact]
    public void A_chair_takes_one_move_at_a_time()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.OpenTurn(ChairKind.Worker);

        Assert.Throws<InvalidOperationException>(() => space.Host.OpenTurn(ChairKind.Worker));
    }

    [Fact]
    public void An_empty_chair_takes_no_move()
    {
        using var space = TestWorkspace.Create();

        var refusal = Assert.Throws<InvalidOperationException>(() => space.Host.OpenTurn(ChairKind.Supervisor));
        Assert.Contains("empty", refusal.Message);
    }

    [Fact]
    public void A_chair_is_seated_once_and_then_only_rotates()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Supervisor);

        Assert.Throws<InvalidOperationException>(() => space.Host.Seat(ChairKind.Supervisor));
    }

    [Fact]
    public void One_chair_never_rotates_while_the_other_is_rotating()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.Seat(ChairKind.Supervisor);

        space.Host.BeginRotation(ChairKind.Worker, "window ceiling at 250k");

        var refusal = Assert.Throws<InvalidOperationException>(
            () => space.Host.BeginRotation(ChairKind.Supervisor, "window ceiling at 150k"));

        Assert.Contains("Worker chair is already rotating", refusal.Message);
    }

    [Fact]
    public void A_chair_never_rotates_twice_at_once_either()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.BeginRotation(ChairKind.Worker, "ceiling");

        Assert.Throws<InvalidOperationException>(() => space.Host.BeginRotation(ChairKind.Worker, "ceiling again"));
    }

    [Fact]
    public void Only_one_of_many_racing_rotations_begins()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.Seat(ChairKind.Supervisor);

        var begun = 0;

        Parallel.For(0, 32, i =>
        {
            try
            {
                space.Host.BeginRotation(i % 2 == 0 ? ChairKind.Worker : ChairKind.Supervisor, "ceiling");
                Interlocked.Increment(ref begun);
            }
            catch (InvalidOperationException)
            {
                // Expected for all but one.
            }
        });

        Assert.Equal(1, begun);
    }

    [Fact]
    public void A_session_writing_its_handoff_takes_no_new_turn()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.BeginRotation(ChairKind.Worker, "ceiling");

        var refusal = Assert.Throws<InvalidOperationException>(() => space.Host.OpenTurn(ChairKind.Worker));
        Assert.Contains("handoff note", refusal.Message);
    }

    [Fact]
    public void The_successor_is_the_next_ordinal_in_the_same_chair()
    {
        using var space = TestWorkspace.Create();
        var first = space.Host.Seat(ChairKind.Worker);
        var rotation = space.Host.BeginRotation(ChairKind.Worker, "ceiling");
        var second = space.Host.CompleteRotation(rotation.Id);

        Assert.Equal("worker-1", first.Id);
        Assert.Equal("worker-2", second.Id);
        Assert.Equal(2, second.Ordinal);
        Assert.Equal("SISYPHOS · Worker #2", second.WindowTitle);
        Assert.Equal(SessionState.Live, second.State);

        Assert.Equal(second, space.Host.Worker.Current);
        Assert.Equal(SessionState.Retired, Assert.Single(space.Host.Worker.Retired).State);
        Assert.Null(space.Host.RotationInFlight);
    }

    [Fact]
    public void The_other_chair_can_rotate_once_the_first_one_finished()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.Seat(ChairKind.Supervisor);

        var first = space.Host.BeginRotation(ChairKind.Worker, "ceiling");
        space.Host.CompleteRotation(first.Id);

        var second = space.Host.BeginRotation(ChairKind.Supervisor, "ceiling");
        Assert.Equal("supervisor-2", space.Host.CompleteRotation(second.Id).Id);
    }

    [Fact]
    public void A_rotation_that_cannot_finish_can_be_called_off()
    {
        // Without this the chair hands off forever: it takes no turns, and it blocks the other
        // chair from rotating. The loop goes quiet with everything apparently fine.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var rotation = space.Host.BeginRotation(ChairKind.Worker, "ceiling read that turned out wrong");

        var back = space.Host.CancelRotation(rotation.Id);

        Assert.Equal("worker-1", back.Id);
        Assert.Equal(SessionState.Live, back.State);
        Assert.Null(space.Host.RotationInFlight);
        Assert.Empty(space.Host.Worker.Retired);

        // And the chair works again.
        Assert.Equal(ChairKind.Worker, space.Host.OpenTurn(ChairKind.Worker).Chair);
    }

    [Fact]
    public void A_rotation_id_that_is_not_the_one_in_flight_finishes_nothing()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var rotation = space.Host.BeginRotation(ChairKind.Worker, "ceiling");

        Assert.Throws<InvalidOperationException>(() => space.Host.CompleteRotation("r002-worker"));
        Assert.Equal(rotation, space.Host.RotationInFlight);
    }

    [Fact]
    public void A_turn_open_across_a_handoff_is_closed_by_the_successor()
    {
        // Hitting the ceiling mid-work is the ordinary case, not the edge one. The successor
        // inherits the open move along with the seat, and the record has to keep both ends or the
        // journal credits the wrong session with the work.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        var rotation = space.Host.BeginRotation(ChairKind.Worker, "ceiling in the middle of the turn");
        space.Host.CompleteRotation(rotation.Id);
        space.Host.CloseTurn(turn.Id, Envelope());

        Assert.Equal("worker-1", turn.SessionId);
        Assert.Equal("worker-2", turn.ClosedBySessionId);
        Assert.True(turn.CrossedAHandoff);
    }

    [Fact]
    public void A_turn_closed_by_the_session_that_opened_it_crossed_no_handoff()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);
        space.Host.CloseTurn(turn.Id, Envelope());

        Assert.False(turn.CrossedAHandoff);
    }

    [Fact]
    public void The_cycle_turns_over_on_the_supervisors_move_and_not_the_workers()
    {
        // The supervisor's move is what ends a cycle — the verdict and the next mission. Counting
        // on the worker instead would file the judgement of cycle N under cycle N+1 everywhere the
        // number is read.
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        space.Host.Seat(ChairKind.Supervisor);

        var work = space.Host.OpenTurn(ChairKind.Worker);
        space.Host.CloseTurn(work.Id, Envelope());
        Assert.Equal(1, space.Host.CurrentCycle);

        var judge = space.Host.OpenTurn(ChairKind.Supervisor);
        Assert.Equal(1, judge.CycleNumber);

        space.Host.CloseTurn(judge.Id, Envelope("returned it for a test"));
        Assert.Equal(2, space.Host.CurrentCycle);

        var cycle = space.Host.CycleAt(1);
        Assert.Equal(work, cycle.WorkerTurn);
        Assert.Equal(judge, cycle.SupervisorTurn);
        Assert.True(cycle.IsComplete);

        Assert.False(space.Host.CycleAt(2).IsComplete);
    }

    [Fact]
    public void A_turn_is_timed_by_the_clock_it_was_given()
    {
        var clock = new FakeClock(Noon);
        using var space = TestWorkspace.Create(clock);
        space.Host.Seat(ChairKind.Worker);

        var turn = space.Host.OpenTurn(ChairKind.Worker);
        Assert.Null(turn.Duration);

        clock.Advance(TimeSpan.FromMinutes(37));
        space.Host.CloseTurn(turn.Id, Envelope());

        Assert.Equal(TimeSpan.FromMinutes(37), turn.Duration);
        Assert.Equal(Noon, turn.OpenedAt);
    }

    [Fact]
    public void Closing_a_turn_announces_it_once()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);

        var announced = new List<Turn>();
        space.Host.TurnClosed += announced.Add;

        space.Host.CloseTurn(turn.Id, Envelope());
        try
        {
            space.Host.CloseTurn(turn.Id, Envelope());
        }
        catch (InvalidOperationException)
        {
            // The refusal must not announce anything: a second wake-up is a second supervisor
            // turn, and that is the operator's money.
        }

        Assert.Equal(turn, Assert.Single(announced));
    }

    [Fact]
    public void Seating_and_rotating_announce_the_session_that_took_the_chair()
    {
        using var space = TestWorkspace.Create();
        var seated = new List<Session>();
        space.Host.SessionSeated += seated.Add;

        space.Host.Seat(ChairKind.Worker);
        var rotation = space.Host.BeginRotation(ChairKind.Worker, "ceiling");
        space.Host.CompleteRotation(rotation.Id);

        Assert.Equal(new[] { "worker-1", "worker-2" }, seated.Select(s => s.Id).ToArray());
    }
}
