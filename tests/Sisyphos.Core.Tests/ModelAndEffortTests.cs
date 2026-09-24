using System.Net.Http.Json;

using Xunit;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Context;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Recovery;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Which model each chair runs on and how hard it thinks — chosen by the operator, and kept through
/// every way a chair's window opens.
/// </summary>
/// <remarks>
/// Asked for on 24/09/2026: "vamos adicionar opção de definir modelo e effort do supervisor e worker".
/// </remarks>
public sealed class ModelAndEffortTests
{
    // In the past on purpose: a transcript is tied to the session seated before it was created, and
    // the files these tests write are created now.
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    // ---- the levels, as Claude Code takes them --------------------------------------------------

    [Theory]
    [InlineData("low", "low")]
    [InlineData(" MAX ", "max")]
    [InlineData("xhigh", "xhigh")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("default", null)]
    [InlineData("auto", null)]
    public void A_level_is_read_the_way_a_person_writes_it(string? given, string? level)
    {
        Assert.True(Effort.TryRead(given, out var read));
        Assert.Equal(level, read);
    }

    [Theory]
    [InlineData("maximum")]
    [InlineData("ultra")]
    [InlineData("high;calc")]
    public void Something_that_is_not_a_level_is_refused_where_it_is_written(string given)
    {
        // ⚠️ Claude Code 2.1.281 does not refuse it: "Unknown --effort value ... ignoring it and using
        // the default effort", in a window nobody reads.
        Assert.False(Effort.TryRead(given, out _));
    }

    // ---- the command line -----------------------------------------------------------------------

    [Fact]
    public void Model_effort_and_resume_all_reach_the_one_command_line()
    {
        Assert.Equal(
            "claude --resume 1b2c3d4e-0000-4000-8000-00000000abcd --dangerously-skip-permissions --model claude-opus-5-5 --effort xhigh",
            ChairLaunchPlanner.CommandFor("claude-opus-5-5", "xhigh", resume: "1b2c3d4e-0000-4000-8000-00000000abcd"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("default")]
    [InlineData("maximum")]
    public void No_level_or_a_wrong_one_leaves_the_flag_out_rather_than_passing_it_to_be_ignored(string? effort)
    {
        Assert.Equal(
            $"{ChairLaunchPlanner.DefaultCommand} --model claude-sonnet-5",
            ChairLaunchPlanner.CommandFor("claude-sonnet-5", effort));
    }

    [Fact]
    public void A_resume_id_is_filtered_like_everything_else_that_reaches_cmd()
    {
        Assert.StartsWith("claude --resume abcdef --dangerously", ChairLaunchPlanner.CommandFor(null, null, resume: "abc&def\""), StringComparison.Ordinal);
    }

    // ---- pair.json --------------------------------------------------------------------------------

    [Fact]
    public void Effort_is_read_per_chair_and_left_to_Claude_Code_when_not_written()
    {
        using var space = TestWorkspace.Create();
        File.WriteAllText(space.Host.Paths.PairFile, """{ "effort": { "worker": "max" } }""");

        var config = PairConfig.Read(space.Host.Paths);

        Assert.Equal("max", config.Effort.Worker);
        Assert.Null(config.Effort.Supervisor);
        Assert.Equal(ModelPlan.Default, config.Models);
    }

    [Fact]
    public void A_level_written_wrong_makes_the_whole_file_unreadable_and_says_which_key()
    {
        using var space = TestWorkspace.Create();
        File.WriteAllText(space.Host.Paths.PairFile, """{ "effort": { "supervisor": "maximum" } }""");

        var refused = Assert.Throws<PairConfigUnreadable>(() => PairConfig.Read(space.Host.Paths));

        Assert.Contains("effort.supervisor", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_written_is_what_is_read_back_and_no_effort_writes_no_section()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;

        var chosen = PairConfig.Default with
        {
            Models = ModelPlan.Default.PinnedTo("claude-opus-5-5") with { Worker = "sonnet" },
            Effort = new EffortPlan("high", "max"),
        };
        chosen.Write(paths);

        Assert.Equal(chosen, PairConfig.Read(paths));

        PairConfig.Default.Write(paths);
        Assert.DoesNotContain("effort", File.ReadAllText(paths.PairFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_broken_in_the_night_keeps_what_the_pair_was_already_running_on()
    {
        using var space = TestWorkspace.Create();
        var running = PairConfig.Default with { Effort = new EffortPlan(null, "high") };
        File.WriteAllText(space.Host.Paths.PairFile, "{ this is not json");

        Assert.Same(running, PairConfig.ReadOr(space.Host.Paths, running));
    }

    [Fact]
    public void Pinning_the_supervisor_puts_every_rung_on_one_model_and_the_ladder_puts_them_back()
    {
        var pinned = ModelPlan.Default.PinnedTo("claude-opus-5-5");

        Assert.Equal("claude-opus-5-5", pinned.Pinned);
        Assert.Null(ModelPlan.Default.Pinned);
        Assert.Equal(ModelPlan.Default with { Worker = pinned.Worker }, pinned.OnTheLadder());
    }

    // ---- /effort in a running chair ----------------------------------------------------------------

    private static (SisyphosHost Host, FakeHands Hands, ModelSwitch Switch) Switchboard(TestWorkspace space, bool onScreen = true)
    {
        var host = space.Host;
        var hands = new FakeHands();
        host.Seat(ChairKind.Worker);
        if (onScreen)
        {
            host.AttachWindow(ChairKind.Worker, new ChairWindow(0x101, 7, "SISYPHOS Worker #1", "CASCADIA_HOSTING_WINDOW_CLASS"));
        }

        return (host, hands, new ModelSwitch(host, new Courier(host, hands)));
    }

    [Fact]
    public void A_level_is_typed_once_and_not_again()
    {
        using var space = TestWorkspace.Create();
        var (host, hands, models) = Switchboard(space);

        var first = models.EnsureEffort(ChairKind.Worker, "high");
        var second = models.EnsureEffort(ChairKind.Worker, "high");

        Assert.True(first.Asked);
        Assert.False(second.Asked);
        Assert.Equal("/effort high", Assert.Single(hands.Sent).Text);
        Assert.Equal("high", host.Worker.Effort);
    }

    [Fact]
    public void Going_back_to_the_default_is_typed_as_auto()
    {
        using var space = TestWorkspace.Create();
        var (_, hands, models) = Switchboard(space);

        models.EnsureEffort(ChairKind.Worker, "max");
        models.EnsureEffort(ChairKind.Worker, null);

        Assert.Equal(["/effort max", "/effort auto"], hands.Sent.Select(s => s.Text));
    }

    [Fact]
    public void A_chair_nobody_asked_about_is_not_told_the_default_at_every_restart()
    {
        using var space = TestWorkspace.Create();
        var (_, hands, models) = Switchboard(space);

        var put = models.EnsureEffort(ChairKind.Worker, null);

        Assert.False(put.Asked);
        Assert.Empty(hands.Sent);
    }

    // ---- every way a window opens ------------------------------------------------------------------

    [Fact]
    public void A_rotations_successor_opens_on_the_chairs_model_at_the_effort_in_force_with_the_brake()
    {
        // ⚠️ The bug this replaces: the successor opened with no command at all — the default model, no
        // effort, no SISYPHOS_STOP_FILE — while the host still believed the chair was on the model the
        // ladder had asked for, so nothing ever switched it back.
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, clock, new FileChairMemory(paths));
        var windows = new FakeWindows();
        var hands = new FakeHands();
        var launcher = new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust());
        var courier = new Courier(host, hands, clock);
        var engine = new PairEngine(host, new MachineGate(paths, clock), new RepoFacts(paths), clock: clock);
        var ceiling = new CeilingWatch(host);
        var rotation = new ChairRotation(host, ceiling, launcher, courier, engine, new RepoFacts(paths), paths);
        var home = Path.Combine(space.Root, "home");

        (PairConfig.Default with { Effort = new EffortPlan(null, "xhigh") }).Write(paths);

        host.Seat(ChairKind.Worker);
        host.AttachWindow(ChairKind.Worker, new ChairWindow(0x101, 7, "SISYPHOS Worker #1", "cls"));
        windows.OnScreen.Add(host.Worker.Window!);
        host.SetModel(ChairKind.Worker, "claude-opus-5-5");

        var folder = ContextMeter.FolderFor(paths.RepositoryRoot, home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, $"{Guid.NewGuid():N}.jsonl"),
            "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":300000}}}");
        ceiling.Trail.Learn(ChairKind.Worker, host.Worker.Current!, home);

        rotation.Step(ChairKind.Worker);
        rotation.NoteFrom(ChairKind.Worker, "worker-1", "The retry loop is where I stopped.");
        var done = rotation.Step(ChairKind.Worker);

        Assert.Equal(RotationOutcome.Rotated, done.Outcome);
        var script = Assert.Single(windows.Launched).Script;
        Assert.Contains("--model claude-opus-5-5", script, StringComparison.Ordinal);
        Assert.Contains("--effort xhigh", script, StringComparison.Ordinal);
        Assert.Contains("SISYPHOS_STOP_FILE=", script, StringComparison.Ordinal);
        Assert.Equal("xhigh", host.Worker.Effort);
    }

    [Fact]
    public void A_chair_brought_back_after_a_power_cut_resumes_on_the_model_and_effort_in_force()
    {
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, clock, new FileChairMemory(paths));
        var windows = new FakeWindows();
        var launcher = new PairLauncher(host, windows, new ChairLaunchPlanner(paths), space.Trust());
        var recovery = new CrashRecovery(host, launcher, new CeilingWatch(host), new Courier(host, new FakeHands(), clock), paths);
        var home = Path.Combine(space.Root, "home");

        (PairConfig.Default with { Models = ModelPlan.Default with { Worker = "claude-sonnet-5" }, Effort = new EffortPlan(null, "low") }).Write(paths);
        host.Seat(ChairKind.Worker);

        var id = Guid.NewGuid().ToString("D");
        var folder = ContextMeter.FolderFor(paths.RepositoryRoot, home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".jsonl"),
            "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":1000}}}");

        recovery.Recover(ChairKind.Worker, home);

        Assert.Contains(
            $"claude --resume {id} --dangerously-skip-permissions --model claude-sonnet-5 --effort low",
            Assert.Single(windows.Launched).Script,
            StringComparison.Ordinal);
    }

    // ---- the bridge reads it at every turn ------------------------------------------------------------

    [Fact]
    public async Task A_model_and_effort_changed_while_the_pair_runs_reach_the_worker_at_its_next_mission()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var hands = new FakeHands();
        var courier = new Courier(space.Host, hands);

        await using var bridge = new BridgeServer(
            space.Host,
            new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths)),
            new Interview(paths),
            new QuotaWatch(paths),
            courier,
            new ModelSwitch(space.Host, courier),
            pair: () => PairConfig.ReadOr(paths, PairConfig.Default));
        bridge.Start();

        space.Host.Seat(ChairKind.Worker);
        space.Host.AttachWindow(ChairKind.Worker, new ChairWindow(0x101, 7, "SISYPHOS Worker #1", "CASCADIA_HOSTING_WINDOW_CLASS"));
        space.Host.SetModel(ChairKind.Worker, ModelPlan.Default.Worker);

        using var http = new HttpClient { BaseAddress = new Uri(bridge.Endpoint + "/") };
        http.DefaultRequestHeaders.Add("X-Sisyphos-Token", bridge.Token);
        var ct = TestContext.Current.CancellationToken;

        // Changed in the window while the bridge is up — the bridge never restarts.
        (PairConfig.Default with { Models = ModelPlan.Default with { Worker = "claude-opus-5-5" }, Effort = new EffortPlan(null, "max") }).Write(paths);

        var sent = await http.PostAsJsonAsync("mission", new { chair = "worker", text = "Build the export." }, ct);
        sent.EnsureSuccessStatusCode();

        var typed = hands.Sent.Select(s => s.Text).ToList();
        Assert.Contains("/model claude-opus-5-5", typed);
        Assert.Contains("/effort max", typed);
        Assert.True(typed.IndexOf("/effort max") < typed.FindIndex(t => t.Contains("Build the export.", StringComparison.Ordinal)));
    }
}
