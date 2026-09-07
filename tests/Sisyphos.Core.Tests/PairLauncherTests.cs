using Xunit;

using Sisyphos.Core;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>A desktop that never existed, so the launch order can be tested without one.</summary>
/// <remarks>
/// It fakes the operating system and nothing else: the plan, the seating and the order they happen
/// in are the real ones. What it cannot tell me is whether <c>wt.exe</c> behaves — that was
/// measured by <c>tools/RiskProbe</c>, and re-measuring it is a run, not a test.
/// </remarks>
internal sealed class FakeWindows : IChairWindows
{
    public List<ChairWindow> OnScreen { get; } = [];

    public List<ChairLaunchPlan> Launched { get; } = [];

    /// <summary>When false, the terminal starts and no window ever appears.</summary>
    public bool WindowAppears { get; set; } = true;

    public ChairWindow? Open(ChairLaunchPlan plan, TimeSpan timeout)
    {
        Launched.Add(plan);
        if (!WindowAppears)
        {
            return null;
        }

        var window = new ChairWindow(0x1000 + Launched.Count, 4242, plan.Title, "CASCADIA_HOSTING_WINDOW_CLASS");
        OnScreen.Add(window);
        return window;
    }

    public IReadOnlyList<ChairWindow> Find(string needle) =>
        [.. OnScreen.Where(w => w.Title.Contains(needle, StringComparison.OrdinalIgnoreCase))];

    public bool IsAlive(ChairWindow window) => OnScreen.Contains(window);

    public bool Close(ChairWindow window, TimeSpan grace) => OnScreen.Remove(window);
}

public sealed class PairLauncherTests
{
    private static (SisyphosHost Host, FakeWindows Windows, PairLauncher Launcher) Rig(TestWorkspace space)
    {
        var windows = new FakeWindows();
        return (space.Host, windows, new PairLauncher(space.Host, windows, new ChairLaunchPlanner(space.Host.Paths), space.Trust()));
    }

    [Fact]
    public void Opening_a_chair_seats_it_writes_the_launcher_and_keeps_the_window()
    {
        using var space = TestWorkspace.Create();
        var (host, _, launcher) = Rig(space);

        var result = launcher.Open(ChairKind.Worker, new Dictionary<string, string> { ["SISYPHOS_CHAIR"] = "worker" });

        Assert.True(result.Opened);
        Assert.Equal("worker-1", result.Session.Id);
        Assert.Equal("SISYPHOS Worker #1", result.Plan.Title);
        Assert.True(File.Exists(result.Plan.LauncherPath));
        Assert.Equal(result.Window, host.Worker.Window);
        Assert.True(launcher.IsAlive(ChairKind.Worker));
    }

    [Fact]
    public void A_title_already_on_screen_is_refused_before_anything_is_started()
    {
        // ⚠️ Two windows with one name is the state the courier cannot resolve, and the way it
        // fails to resolve it is by delivering the supervisor's verdict to a window nobody reads.
        // Refusing has to happen before wt.exe is called, and before the launcher — which carries
        // the bridge token — is written to disk.
        using var space = TestWorkspace.Create();
        var (_, windows, launcher) = Rig(space);
        windows.OnScreen.Add(new ChairWindow(0x99, 1, "SISYPHOS Worker #1", "whatever"));

        var result = launcher.Open(ChairKind.Worker, new Dictionary<string, string>());

        Assert.Equal(LaunchOutcome.TitleAlreadyTaken, result.Outcome);
        Assert.Empty(windows.Launched);
        Assert.False(File.Exists(result.Plan.LauncherPath));
    }

    [Fact]
    public void A_window_that_never_appears_leaves_the_seat_taken_and_says_so()
    {
        // The seat is the record that SISYPHOS tried. Un-seating on failure would leave a chair
        // that looks untouched after something really happened.
        using var space = TestWorkspace.Create();
        var (host, windows, launcher) = Rig(space);
        windows.WindowAppears = false;

        var result = launcher.Open(ChairKind.Worker, new Dictionary<string, string>());

        Assert.Equal(LaunchOutcome.NoWindowAppeared, result.Outcome);
        Assert.Equal("worker-1", host.Worker.Current!.Id);
        Assert.Null(host.Worker.Window);
        Assert.True(File.Exists(result.Plan.LauncherPath), "the launcher stays, because it is the only account of what was asked for");
    }

    [Fact]
    public void Closing_takes_the_window_off_screen_and_erases_the_token_on_disk()
    {
        using var space = TestWorkspace.Create();
        var (host, windows, launcher) = Rig(space);
        var opened = launcher.Open(ChairKind.Worker, new Dictionary<string, string> { ["SISYPHOS_TOKEN"] = "secret" });

        Assert.True(launcher.Close(ChairKind.Worker));

        Assert.Empty(windows.OnScreen);
        Assert.Null(host.Worker.Window);
        Assert.False(File.Exists(opened.Plan.LauncherPath));
        Assert.False(launcher.IsAlive(ChairKind.Worker));
    }

    [Fact]
    public void A_second_process_adopts_the_window_it_did_not_open()
    {
        // The ordinary case, not the edge one: `sisyphos close` runs in a different process from
        // the one that opened the chair, and a SISYPHOS restarted after a crash finds both chairs
        // still on screen and working.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);
        var windows = new FakeWindows();

        var first = new SisyphosHost(paths, memory: memory);
        new PairLauncher(first, windows, new ChairLaunchPlanner(paths), space.Trust())
            .Open(ChairKind.Worker, new Dictionary<string, string>());

        var second = new SisyphosHost(paths, memory: memory);
        var launcher = new PairLauncher(second, windows, new ChairLaunchPlanner(paths), space.Trust());

        Assert.Equal("worker-1", second.Resume(ChairKind.Worker)!.Id);
        Assert.Equal("SISYPHOS Worker #1", launcher.Adopt(ChairKind.Worker)!.Title);
        Assert.True(launcher.Close(ChairKind.Worker));
    }

    [Fact]
    public void A_chair_never_reuses_an_ordinal_a_previous_process_handed_out()
    {
        // Without the chair's memory, a second process starts counting at one and opens a window
        // called exactly what the live one is called.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var memory = new FileChairMemory(paths);

        var first = new SisyphosHost(paths, memory: memory);
        Assert.Equal("worker-1", first.Seat(ChairKind.Worker).Id);

        var second = new SisyphosHost(paths, memory: memory);
        Assert.Equal("worker-2", second.Seat(ChairKind.Worker).Id);

        var third = new SisyphosHost(paths, memory: memory);
        Assert.Equal(2, memory.LastOrdinal(ChairKind.Worker));
        Assert.Equal("worker-3", third.Seat(ChairKind.Worker).Id);
    }

    [Fact]
    public void A_chair_with_no_memory_resumes_nothing_rather_than_inventing_a_session()
    {
        using var space = TestWorkspace.Create();

        Assert.Null(new SisyphosHost(space.Host.Paths, memory: new FileChairMemory(space.Host.Paths))
            .Resume(ChairKind.Supervisor));
    }

    [Fact]
    public void Resuming_a_chair_that_is_already_seated_changes_nothing()
    {
        using var space = TestWorkspace.Create();
        var seated = space.Host.Seat(ChairKind.Worker);

        Assert.Equal(seated, space.Host.Resume(ChairKind.Worker));
    }

    [Fact]
    public void A_window_that_merely_mentions_the_chair_is_not_the_chair()
    {
        // ⚠️ Measured on the first real launch, 06/09/2026: the operator had a File Explorer window
        // called "SISYPHOS - Explorador de Ficheiros" open, and the substring search matched it.
        // A folder with the project's name in it is not a rare thing on the machine this runs on.
        using var space = TestWorkspace.Create();
        var (host, windows, launcher) = Rig(space);
        windows.OnScreen.Add(new ChairWindow(0x1, 7, "SISYPHOS Worker #1 - Notepad", "Notepad"));
        windows.OnScreen.Add(new ChairWindow(0x2, 8, "SISYPHOS - Explorador de Ficheiros", "CabinetWClass"));

        // Neither of them blocks the launch, and neither of them gets adopted as the chair.
        var result = launcher.Open(ChairKind.Worker, new Dictionary<string, string>());

        Assert.True(result.Opened);
        Assert.Equal("SISYPHOS Worker #1", result.Window!.Title);

        host.DetachWindow(ChairKind.Worker);
        Assert.Equal(result.Window, launcher.Adopt(ChairKind.Worker));
    }

    [Fact]
    public void Closing_a_chair_that_was_never_opened_is_a_no_and_not_a_crash()
    {
        using var space = TestWorkspace.Create();
        var (_, _, launcher) = Rig(space);

        Assert.False(launcher.Close(ChairKind.Supervisor));
        Assert.False(launcher.IsAlive(ChairKind.Supervisor));
        Assert.Null(launcher.Adopt(ChairKind.Supervisor));
    }

    [Fact]
    public void A_chair_can_find_the_tool_it_is_told_to_report_to()
    {
        // ⚠️ Every letter a chair gets ends with `sisyphos turn`, and `sisyphos` was on nobody's
        // PATH. The chair would do the work, fail to hand it in, and then be closed by the give-up
        // detector as Abandoned — a good turn sent to the deepest triage there is, for a reason
        // that has nothing to do with the work.
        using var space = TestWorkspace.Create();
        var planner = new ChairLaunchPlanner(space.Host.Paths) { ToolDirectory = @"C:	ools\sisyphos\" };
        var plan = planner.Plan(space.Host.Seat(ChairKind.Worker), new Dictionary<string, string>());

        Assert.Contains(@"set ""PATH=C:	ools\sisyphos;%PATH%""", plan.Script, StringComparison.Ordinal);
    }
}
