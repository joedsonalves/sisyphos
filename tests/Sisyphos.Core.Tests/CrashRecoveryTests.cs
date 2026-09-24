using Xunit;

using Sisyphos.Core.Context;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Recovery;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The power goes out, or the operator closes everything, and then asks it to carry on.
/// </summary>
/// <remarks>
/// ⚠️ Measured 07/09/2026 by killing the process mid-turn. What came back was the seat and nothing
/// else: <c>worker-2</c> with <c>openTurn: null</c>, both chairs idle, no window, nothing reopening
/// one. The loop did not resume badly — it did not resume.
/// </remarks>
public sealed class CrashRecoveryTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    // ---- what survives the process ----------------------------------------------------------

    [Fact]
    public void The_move_comes_back_with_the_seat()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);

        var before = new SisyphosHost(paths, memory: memory);
        before.Seat(ChairKind.Worker);
        var open = before.OpenTurn(ChairKind.Worker);

        // The power goes: no close, no dispose, nothing.
        var after = new SisyphosHost(paths, memory: memory);
        after.Resume(ChairKind.Worker);

        Assert.Equal(open.Id, after.Worker.OpenTurn!.Id);
        Assert.Equal(open.OpenedAt, after.Worker.OpenTurn.OpenedAt);
        Assert.Equal("worker-1", after.Worker.OpenTurn.SessionId);
    }

    [Fact]
    public void A_restored_turn_can_actually_be_closed()
    {
        // ⚠️ Restoring it onto the chair but not into the host's index would produce a turn that is
        // open, is displayed, and that nothing can ever close — the loop stuck with the paperwork
        // in its hand.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);

        var before = new SisyphosHost(paths, memory: memory);
        before.Seat(ChairKind.Worker);
        var open = before.OpenTurn(ChairKind.Worker);

        var after = new SisyphosHost(paths, memory: memory);
        after.Resume(ChairKind.Worker);

        var closed = after.CloseTurn(open.Id, TurnEnvelope.Abandoned("the power went"));

        Assert.Equal(TurnState.Closed, closed.State);
        Assert.Null(after.Worker.OpenTurn);
    }

    [Fact]
    public void The_turn_counter_and_the_cycle_do_not_start_over()
    {
        // ⚠️ Otherwise the next turn is called t0001 again — the same name as one already in the
        // record — and every line written after the cut says cycle 1. Both are silent: the journal
        // simply reads as if the night began now.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);

        var before = new SisyphosHost(paths, memory: memory);
        before.Seat(ChairKind.Supervisor);
        before.CloseTurn(before.OpenTurn(ChairKind.Supervisor).Id, TurnEnvelope.Abandoned("done"));

        var after = new SisyphosHost(paths, memory: memory);
        after.Resume(ChairKind.Supervisor);

        Assert.Equal("t0002-supervisor", after.OpenTurn(ChairKind.Supervisor).Id);
        Assert.Equal(2, after.Supervisor.OpenTurn!.CycleNumber);
    }

    [Fact]
    public void Closing_the_turn_forgets_it_so_a_restart_does_not_reopen_a_closed_move()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);

        var before = new SisyphosHost(paths, memory: memory);
        before.Seat(ChairKind.Worker);
        before.CloseTurn(before.OpenTurn(ChairKind.Worker).Id, TurnEnvelope.Abandoned("closed properly"));

        var after = new SisyphosHost(paths, memory: memory);
        after.Resume(ChairKind.Worker);

        Assert.Null(after.Worker.OpenTurn);
    }

    // ---- putting the pair back on screen -----------------------------------------------------

    private sealed record Rig(SisyphosHost Host, CrashRecovery Recovery, FakeWindows Windows, FakeHands Hands, string Home);

    private static Rig Build(TestWorkspace space, Ceilings? ceilings = null)
    {
        var clock = new FakeClock(Noon);
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, clock, new FileChairMemory(paths));
        var windows = new FakeWindows();
        var hands = new FakeHands();
        var launcher = new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust());
        var ceiling = new CeilingWatch(host, ceilings);

        return new Rig(
            host,
            new CrashRecovery(host, launcher, ceiling, new Courier(host, hands, clock), paths),
            windows,
            hands,
            Path.Combine(space.Root, "home"));
    }

    /// <summary>Puts a transcript on disk for the chair's session, as Claude Code would.</summary>
    private static string Transcript(Rig rig, ChairKind chair, int tokens)
    {
        var id = Guid.NewGuid().ToString("D");
        var folder = ContextMeter.FolderFor(rig.Host.Paths.RepositoryRoot, rig.Home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, id + ".jsonl"),
            "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":" + tokens + "}}}");

        return id;
    }

    [Fact]
    public void A_chair_nobody_ever_sat_in_needs_nothing()
    {
        using var space = TestWorkspace.Create();

        Assert.Equal(RecoveryOutcome.NothingToDo, Build(space).Recovery.Recover(ChairKind.Worker).Outcome);
    }

    [Fact]
    public void A_window_that_survived_is_adopted_and_not_relaunched()
    {
        // A restart of the tool is not a power cut. Relaunching a live chair would open a second
        // window with the same title and leave the courier with two candidates.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        var session = rig.Host.Seat(ChairKind.Worker);
        rig.Windows.OnScreen.Add(new ChairWindow(0x99, 7, $"SISYPHOS Worker #{session.Ordinal}", "cls"));

        var back = rig.Recovery.Recover(ChairKind.Worker);

        Assert.Equal(RecoveryOutcome.NothingToDo, back.Outcome);
        Assert.Empty(rig.Windows.Launched);
    }

    [Fact]
    public void A_dead_window_comes_back_with_the_same_session_resumed()
    {
        // ⚠️ The bit that looks unrecoverable and is not. Claude Code writes its transcript
        // continuously and names the file after the session, so the session that was killed
        // mid-thought can be brought back with everything it had worked out.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);
        var claudeSession = Transcript(rig, ChairKind.Worker, 1000);

        var back = rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        Assert.Equal(RecoveryOutcome.Resumed, back.Outcome);
        Assert.Equal(claudeSession, back.Resumed);
        Assert.Contains($"claude --resume {claudeSession}", Assert.Single(rig.Windows.Launched).Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_chair_brought_back_carries_the_brake_like_one_opened_by_start()
    {
        // ⚠️ Until 24/09/2026 the recovery opened chairs without SISYPHOS_STOP_FILE, so a bot a
        // recovered chair started had no stop to watch: the operator's STOP reached every process
        // but the one trading.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);
        Transcript(rig, ChairKind.Worker, 1000);

        rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        Assert.Contains(
            $"set \"SISYPHOS_STOP_FILE={new Sisyphos.Core.Safety.StopSign(space.Host.Paths).File}\"",
            Assert.Single(rig.Windows.Launched).Script,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_at_its_ceiling_is_not_dragged_back_into_the_chair()
    {
        // Reloading a nearly-full window costs the reload and then costs the rotation minutes
        // later. It was about to hand over anyway.
        using var space = TestWorkspace.Create();
        var rig = Build(space, new Ceilings(Supervisor: 500, Worker: 500));
        rig.Host.Seat(ChairKind.Worker);
        Transcript(rig, ChairKind.Worker, 900_000);

        var back = rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        Assert.Equal(RecoveryOutcome.ReopenedFresh, back.Outcome);
        Assert.DoesNotContain("--resume", Assert.Single(rig.Windows.Launched).Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_chair_with_no_transcript_comes_back_fresh_and_says_so()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);

        var back = rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        Assert.Equal(RecoveryOutcome.ReopenedFresh, back.Outcome);
        Assert.Contains("no handoff note", rig.Hands.Sent[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void What_comes_back_is_told_that_it_was_interrupted_and_what_it_still_owes()
    {
        // ⚠️ A resumed session comes back mid-thought and does not know time passed, that its
        // command was killed in flight, or that the disk may have moved under it.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);
        var open = rig.Host.OpenTurn(ChairKind.Worker);
        Transcript(rig, ChairKind.Worker, 1000);

        rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        var told = rig.Hands.Sent[^1].Text;
        Assert.Contains("stopped without warning", told, StringComparison.Ordinal);
        Assert.Contains("killed mid-flight", told, StringComparison.Ordinal);
        Assert.Contains($"Turn {open.Id} is still open", told, StringComparison.Ordinal);
    }

    [Fact]
    public void A_window_that_will_not_come_back_leaves_the_seat_and_says_why()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        rig.Host.Seat(ChairKind.Worker);
        rig.Windows.WindowAppears = false;

        var back = rig.Recovery.Recover(ChairKind.Worker, rig.Home);

        Assert.Equal(RecoveryOutcome.CouldNotReopen, back.Outcome);
        Assert.Equal("worker-1", rig.Host.Worker.Current!.Id);
    }
}
