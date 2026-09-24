using Xunit;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Starting a pair again on a project that already has one: the same sessions come back, and a
/// restart does not change what the operator chose before it.
/// </summary>
public sealed class RestartTests
{
    // ---- what start does with chairs that already exist ---------------------------------------

    [Fact]
    public void A_chair_somebody_sat_in_is_left_to_the_recovery_and_not_given_a_successor()
    {
        // ⚠️ The bug this replaces: start adopted before it resumed, found nobody in a process that
        // had never read the chairs, and opened a window — seating worker-2 on top of a worker-1 that
        // was never retired, with its open turn left on disk for nobody.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);
        var before = new SisyphosHost(paths, memory: memory);
        before.Seat(ChairKind.Supervisor);
        before.Seat(ChairKind.Worker);
        var open = before.OpenTurn(ChairKind.Worker);

        var after = new SisyphosHost(paths, memory: memory);
        var windows = new FakeWindows();
        var seatings = PairSeating.Seat(after, new PairLauncher(after, windows, new ChairLaunchPlanner(paths), space.Trust()), NoVariables, Claude);

        Assert.All(seatings, s => Assert.Equal(SeatingOutcome.LeftToRecovery, s.Outcome));
        Assert.Empty(windows.Launched);
        Assert.Equal(1, memory.LastOrdinal(ChairKind.Worker));
        Assert.Equal(open.Id, after.Worker.OpenTurn!.Id);
    }

    [Fact]
    public void A_chair_still_on_screen_is_kept_as_it_is()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);
        new SisyphosHost(paths, memory: memory).Seat(ChairKind.Worker);

        var after = new SisyphosHost(paths, memory: memory);
        var windows = new FakeWindows();
        windows.OnScreen.Add(new ChairWindow(0x99, 7, "SISYPHOS Worker #1", "CASCADIA_HOSTING_WINDOW_CLASS"));

        var seatings = PairSeating.Seat(after, new PairLauncher(after, windows, new ChairLaunchPlanner(paths), space.Trust()), NoVariables, Claude);

        Assert.Equal(SeatingOutcome.Kept, seatings.Single(s => s.Chair is ChairKind.Worker).Outcome);
        Assert.DoesNotContain(windows.Launched, plan => plan.Title == "SISYPHOS Worker #1");
    }

    [Fact]
    public void A_chair_nobody_ever_sat_in_is_opened_with_its_first_session()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var windows = new FakeWindows();

        var seatings = PairSeating.Seat(host, new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust()), NoVariables, Claude);

        Assert.All(seatings, s => Assert.Equal(SeatingOutcome.Opened, s.Outcome));
        Assert.Equal(2, windows.Launched.Count);
        Assert.Equal("worker-1", host.Worker.Current!.Id);
    }

    [Fact]
    public void A_window_that_does_not_open_stops_the_seating_there()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var windows = new FakeWindows { WindowAppears = false };

        var seatings = PairSeating.Seat(host, new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust()) { OpenTimeout = TimeSpan.Zero }, NoVariables, Claude);

        Assert.Equal(SeatingOutcome.Failed, Assert.Single(seatings).Outcome);
    }

    [Fact]
    public void A_project_says_whether_a_pair_has_ever_sat_in_it()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;

        Assert.False(paths.PairHasSatHere);

        new SisyphosHost(paths, memory: new FileChairMemory(paths)).Seat(ChairKind.Worker);

        Assert.True(paths.PairHasSatHere);
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static IReadOnlyDictionary<string, string> NoVariables(ChairKind chair) => new Dictionary<string, string>();

    private static string Claude(ChairKind chair) => ChairLaunchPlanner.DefaultCommand;
}
