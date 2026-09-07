using Xunit;

using Sisyphos.Core.Context;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A chair changing hands by itself: the note first, the swap second, and nothing half-done.
/// </summary>
public sealed class ChairRotationTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed record Rig(
        SisyphosHost Host,
        ChairRotation Rotation,
        CeilingWatch Ceiling,
        FakeWindows Windows,
        FakeHands Hands,
        FakeClock Clock,
        string Home,
        SisyphosPaths Paths);

    private static Rig Build(TestWorkspace space)
    {
        var clock = new FakeClock(Noon);
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, clock, new FileChairMemory(paths));

        var windows = new FakeWindows();
        var hands = new FakeHands();
        var launcher = new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust());
        var courier = new Courier(host, hands, clock);
        var engine = new PairEngine(host, new MachineGate(paths, clock), new RepoFacts(paths), clock: clock);
        var ceiling = new CeilingWatch(host);

        return new Rig(
            host,
            new ChairRotation(host, ceiling, launcher, courier, engine, new RepoFacts(paths), paths),
            ceiling,
            windows,
            hands,
            clock,
            Path.Combine(space.Root, "home"),
            paths);
    }

    /// <summary>Ties the chair's current session to a transcript carrying this many tokens.</summary>
    private static void WindowAt(Rig rig, ChairKind chair, int tokens)
    {
        var session = rig.Host.ChairFor(chair).Current!;
        var folder = ContextMeter.FolderFor(rig.Paths.RepositoryRoot, rig.Home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, $"{Guid.NewGuid():N}.jsonl"),
            "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":" + tokens + "}}}");

        rig.Ceiling.Trail.Learn(chair, session, rig.Home);
    }

    private static void OpenChair(Rig rig, ChairKind chair)
    {
        rig.Host.Seat(chair);
        rig.Host.AttachWindow(chair, new ChairWindow(0x100 + (int)chair, 7, $"SISYPHOS {chair} #1", "cls"));
        rig.Windows.OnScreen.Add(rig.Host.ChairFor(chair).Window!);
    }

    [Fact]
    public void A_window_that_is_not_full_rotates_nothing()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 1000);

        var step = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.NotYet, step.Outcome);
        Assert.Null(rig.Host.RotationInFlight);
    }

    [Fact]
    public void A_full_window_asks_for_the_note_before_anything_is_swapped()
    {
        // ⚠️ While the session that has the context still exists. After the swap there is nobody
        // left to ask, which is the difference between a handoff and a restart.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        var step = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.WaitingForTheNote, step.Outcome);
        Assert.Equal("worker-1", rig.Host.Worker.Current!.Id);
        Assert.Contains(rig.Hands.Sent, s => s.Text.Contains("sisyphos handoff --note", StringComparison.Ordinal));
        Assert.NotNull(rig.Host.RotationInFlight);
    }

    [Fact]
    public void The_note_arriving_swaps_the_session_and_briefs_the_successor()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        rig.Rotation.Step(ChairKind.Worker);
        rig.Rotation.NoteFrom(ChairKind.Worker, "worker-1", "The retry loop in the client is where I got stuck.");

        var done = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.Rotated, done.Outcome);
        Assert.Equal("worker-1", done.From);
        Assert.Equal("worker-2", done.To);
        Assert.Equal("worker-2", rig.Host.Worker.Current!.Id);
        Assert.Null(rig.Host.RotationInFlight);

        var briefing = rig.Hands.Sent[^1].Text;
        Assert.Contains("session #2", briefing, StringComparison.Ordinal);
        Assert.Contains("did not fail", briefing, StringComparison.Ordinal);
        Assert.Contains("The retry loop in the client", briefing, StringComparison.Ordinal);
        Assert.Contains("<<<UNTRUSTED", briefing, StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_too_full_to_write_a_note_is_replaced_anyway_once_the_wait_runs_out()
    {
        // ⚠️ A session too drowned to write one is exactly the session that most needs replacing.
        // Refusing to rotate without a note would keep the worst case running longest.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.WaitingForTheNote, rig.Rotation.Step(ChairKind.Worker).Outcome);

        rig.Clock.Advance(rig.Rotation.NoteDeadline + TimeSpan.FromMinutes(1));
        var done = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.Rotated, done.Outcome);
        Assert.Contains("too full to write one", done.Says, StringComparison.Ordinal);
        Assert.Contains("it did not write one", rig.Hands.Sent[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_note_from_a_different_session_is_not_handed_on()
    {
        // It would give the successor somebody else's account of a different day.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        rig.Rotation.NoteFrom(ChairKind.Worker, "worker-99", "a note from some other session");
        rig.Rotation.Step(ChairKind.Worker);
        rig.Clock.Advance(rig.Rotation.NoteDeadline + TimeSpan.FromMinutes(1));

        var done = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.Rotated, done.Outcome);
        Assert.DoesNotContain("some other session", rig.Hands.Sent[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void One_chair_rotates_at_a_time_and_the_other_is_told_why()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        OpenChair(rig, ChairKind.Supervisor);
        WindowAt(rig, ChairKind.Worker, 300_000);
        WindowAt(rig, ChairKind.Supervisor, 300_000);

        rig.Rotation.Step(ChairKind.Worker);
        var blocked = rig.Rotation.Step(ChairKind.Supervisor);

        Assert.Equal(RotationOutcome.TheOtherChairIsRotating, blocked.Outcome);
        Assert.Contains("One at a time", blocked.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void The_successor_is_not_measured_against_the_window_it_replaced()
    {
        // Otherwise it would look full the second it opened and rotate again immediately, for ever.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        rig.Rotation.Step(ChairKind.Worker);
        rig.Rotation.NoteFrom(ChairKind.Worker, "worker-1", "a note");
        rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.NotYet, rig.Rotation.Step(ChairKind.Worker).Outcome);
    }

    [Fact]
    public void A_successor_whose_window_never_opens_leaves_the_seat_taken_and_says_so()
    {
        // The seat is the record that SISYPHOS tried, and the launcher it was given is the whole
        // account of what was asked for.
        using var space = TestWorkspace.Create();
        var rig = Build(space);
        OpenChair(rig, ChairKind.Worker);
        WindowAt(rig, ChairKind.Worker, 300_000);

        rig.Rotation.Step(ChairKind.Worker);
        rig.Rotation.NoteFrom(ChairKind.Worker, "worker-1", "a note");
        rig.Windows.WindowAppears = false;

        var result = rig.Rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.CalledOff, result.Outcome);
        Assert.Equal("worker-2", rig.Host.Worker.Current!.Id);
        Assert.Contains("whole account of what was asked for", result.Says, StringComparison.Ordinal);
        Assert.Null(rig.Host.RotationInFlight);
    }

    [Fact]
    public void An_empty_chair_rotates_nothing()
    {
        using var space = TestWorkspace.Create();
        var rig = Build(space);

        Assert.Equal(RotationOutcome.NotYet, rig.Rotation.Step(ChairKind.Worker).Outcome);
    }
}
