using Xunit;

using Sisyphos.Core;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A process that did not open a chair must adopt the session in it, never invent a successor.
/// </summary>
/// <remarks>
/// ⚠️ Measured on EMBERWAKE, 09/09/2026, and it stopped the first real night before it started.
///
/// `sisyphos open --chair worker` runs in its own process. It seats worker-1, writes it to disk,
/// opens the window titled "SISYPHOS Worker #1", and exits. The bridge is a different process, and
/// its in-memory Chair.Current for that chair is still null — it never saw the open.
///
/// The mission handler then read Chair.Current, found nothing, and called Seat. Seat is documented
/// as being for the FIRST session of a chair, with every session after it arriving through
/// CompleteRotation, "which is what guarantees the predecessor was retired and its note collected".
/// So the bridge got worker-2: a successor invented for a chair whose predecessor was never
/// retired, whose note was never collected, and whose window is still on screen under the old name.
///
/// ⚠️ Nothing failed. The turn opened, the cycle advanced, the response came back 200. The courier
/// then went looking for "SISYPHOS Worker #2" and the live window said #1, so every delivery
/// returned delivered:false for a pair that was up, elevated and perfectly healthy.
/// </remarks>
public sealed class BridgeAdoptsTheSeatedChairTests
{
    private static SisyphosPaths At()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "a project");
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    /// <summary>Two hosts over one state root: the process that opened the chair, and the bridge.</summary>
    private static (SisyphosHost Opener, SisyphosHost Bridge) TwoProcesses(SisyphosPaths paths) =>
        (new SisyphosHost(paths, memory: new FileChairMemory(paths)),
         new SisyphosHost(paths, memory: new FileChairMemory(paths)));

    [Fact]
    public void The_second_process_resumes_the_session_the_first_one_seated()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        var seated = opener.Seat(ChairKind.Worker);

        var adopted = bridge.Resume(ChairKind.Worker) ?? bridge.Seat(ChairKind.Worker);

        Assert.Equal(seated.Id, adopted.Id);
        Assert.Equal(1, adopted.Ordinal);
    }

    /// <remarks>
    /// The ordinal is the last word of the window title, which is the only thing identifying the
    /// chair on screen. Burning one leaves the courier looking for a window nobody opened.
    /// </remarks>
    [Fact]
    public void Adopting_burns_no_ordinal_so_the_window_title_still_matches()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        var seated = opener.Seat(ChairKind.Worker);
        var adopted = bridge.Resume(ChairKind.Worker)!;

        Assert.Equal("worker-1", seated.Id);
        Assert.Equal("worker-1", adopted.Id);
        Assert.Equal(1, new FileChairMemory(paths).LastOrdinal(ChairKind.Worker));
    }

    /// <remarks>
    /// The bug, pinned from the other side: this is what the old code did, and the assertion says
    /// exactly why it was wrong rather than merely that it differed.
    /// </remarks>
    [Fact]
    public void Seating_without_resuming_first_invents_a_successor_nobody_opened_a_window_for()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        opener.Seat(ChairKind.Worker);

        var invented = bridge.ChairFor(ChairKind.Worker).Current ?? bridge.Seat(ChairKind.Worker);

        Assert.Equal("worker-2", invented.Id);
    }

    [Fact]
    public void A_chair_nobody_has_ever_seated_still_gets_its_first_session()
    {
        var paths = At();
        var (_, bridge) = TwoProcesses(paths);

        Assert.Null(bridge.Resume(ChairKind.Worker));

        var first = bridge.Resume(ChairKind.Worker) ?? bridge.Seat(ChairKind.Worker);

        Assert.Equal("worker-1", first.Id);
    }

    [Fact]
    public void Resuming_twice_is_the_same_session_and_not_a_second_seat()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        opener.Seat(ChairKind.Supervisor);

        Assert.Equal("supervisor-1", bridge.Resume(ChairKind.Supervisor)!.Id);
        Assert.Equal("supervisor-1", bridge.Resume(ChairKind.Supervisor)!.Id);
        Assert.Equal(1, new FileChairMemory(paths).LastOrdinal(ChairKind.Supervisor));
    }

    /// <remarks>
    /// The two chairs are adopted independently. A bridge that resumed one and invented the other
    /// would deliver half its letters and report both as sent.
    /// </remarks>
    [Fact]
    public void Each_chair_is_adopted_on_its_own()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        opener.Seat(ChairKind.Worker);

        Assert.Equal("worker-1", (bridge.Resume(ChairKind.Worker) ?? bridge.Seat(ChairKind.Worker)).Id);
        Assert.Equal("supervisor-1", (bridge.Resume(ChairKind.Supervisor) ?? bridge.Seat(ChairKind.Supervisor)).Id);
    }

    /// <remarks>
    /// The move comes back with the seat. A restored turn the host cannot find by id is a turn
    /// nobody can ever close, and the give-up detector would eventually mark it Abandoned.
    /// </remarks>
    [Fact]
    public void An_open_turn_comes_back_with_the_adopted_seat()
    {
        var paths = At();
        var (opener, bridge) = TwoProcesses(paths);

        opener.Seat(ChairKind.Worker);
        var opened = opener.OpenTurn(ChairKind.Worker, "abc1234");

        bridge.Resume(ChairKind.Worker);

        Assert.Equal(opened.Id, bridge.ChairFor(ChairKind.Worker).OpenTurn?.Id);
        Assert.Equal("abc1234", bridge.ChairFor(ChairKind.Worker).OpenTurn?.OpenedAtCommit);
    }
}
