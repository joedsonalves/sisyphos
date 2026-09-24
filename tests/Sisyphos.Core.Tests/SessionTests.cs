using System.Net;
using System.Net.Sockets;
using System.Text.Json;

using Xunit;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Machine;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Sessions;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The sessions the operator picks from in the window: which are listed, what each one shows, and
/// whether its bridge is really there.
/// </summary>
/// <remarks>
/// Asked for on 24/09/2026: "I should be able to click that session after start.bat and decide
/// whether I continue or delete it" — instead of a flag at the next start deciding for them.
/// </remarks>
public sealed class SessionTests
{
    // ---- the list ---------------------------------------------------------------------------

    [Fact]
    public void A_project_started_here_is_listed_and_a_folder_with_no_state_is_not()
    {
        using var space = TestWorkspace.Create();
        var registry = new SessionRegistry(Path.Combine(space.Root, "machine-state"));
        var bare = Directory.CreateDirectory(Path.Combine(space.Root, "never served")).FullName;

        registry.Remember(space.Host.Paths.RepositoryRoot);
        registry.Remember(bare);

        Assert.Equal(new[] { space.Host.Paths.RepositoryRoot }, registry.Roots());
    }

    [Fact]
    public void The_same_folder_written_two_ways_is_one_session()
    {
        using var space = TestWorkspace.Create();
        var registry = new SessionRegistry(Path.Combine(space.Root, "machine-state"));

        registry.Remember(space.Host.Paths.RepositoryRoot);
        registry.Remember(space.Host.Paths.RepositoryRoot.ToUpperInvariant() + Path.DirectorySeparatorChar);

        Assert.Single(registry.Roots());
    }

    [Fact]
    public void A_pair_that_ran_before_the_list_existed_is_found_where_the_machine_knew_it()
    {
        // ⚠️ EMBERWAKE ran on 09/09/2026, before this list existed. A list of only what registered
        // itself would open empty on the morning the operator came to decide about that very pair.
        using var space = TestWorkspace.Create();
        var machine = new MachineKnowledge(Path.Combine(space.Root, "machine"));
        machine.Register(new KnownProject("EMBERWAKE", space.Host.Paths.RepositoryRoot, null, "the game"));

        var registry = new SessionRegistry(Path.Combine(space.Root, "machine-state"), machine);

        Assert.Equal(new[] { space.Host.Paths.RepositoryRoot }, registry.Roots());
    }

    [Fact]
    public void A_session_whose_state_is_gone_leaves_the_list_even_when_the_machine_knows_the_project()
    {
        using var space = TestWorkspace.Create();
        var machine = new MachineKnowledge(Path.Combine(space.Root, "machine"));
        machine.Register(new KnownProject("EMBERWAKE", space.Host.Paths.RepositoryRoot, null, "the game"));
        var registry = new SessionRegistry(Path.Combine(space.Root, "machine-state"), machine);
        registry.Remember(space.Host.Paths.RepositoryRoot);

        Directory.Delete(space.Host.Paths.StateRoot, recursive: true);

        Assert.Empty(registry.Roots());
    }

    [Fact]
    public void Forgetting_takes_it_off_the_list_and_leaves_the_folder_alone()
    {
        using var space = TestWorkspace.Create();
        var registry = new SessionRegistry(Path.Combine(space.Root, "machine-state"));
        registry.Remember(space.Host.Paths.RepositoryRoot);

        registry.Forget(space.Host.Paths.RepositoryRoot);

        Assert.Empty(registry.Roots());
        Assert.True(Directory.Exists(space.Host.Paths.StateRoot));
    }

    // ---- one session ------------------------------------------------------------------------

    [Fact]
    public void The_summary_is_what_the_pair_left_on_disk()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        new CharterStore(paths).EnsureSeeded("Finish EMBERWAKE: the whole PRD.");
        host.Seat(ChairKind.Supervisor);
        host.Seat(ChairKind.Worker);
        host.OpenTurn(ChairKind.Worker);
        new StopSign(paths).Raise("the operator", "going to bed");

        var summary = SessionSummary.Read(paths.RepositoryRoot);

        Assert.Equal(Path.GetFileName(paths.RepositoryRoot), summary.Name);
        Assert.Equal("Finish EMBERWAKE: the whole PRD.", summary.Objective);
        Assert.Equal("supervisor-1", summary.Supervisor);
        Assert.Equal("worker-1", summary.Worker);
        Assert.Equal("t0001-worker", summary.OpenTurn);
        Assert.Equal("going to bed", summary.Stopped!.Why);
        Assert.False(summary.PublicationChosen);
        Assert.Equal(PublishMode.Push, summary.Publication.Mode);
        Assert.NotNull(summary.LastActivity);
    }

    [Fact]
    public void Reading_a_session_writes_nothing_so_a_deleted_one_does_not_come_back()
    {
        // ⚠️ The list refreshes every few seconds. Anything in the read path that creates a folder
        // would re-create a session the operator had just deleted, empty, and list it again.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        new CharterStore(paths).EnsureSeeded("anything");
        Directory.Delete(paths.StateRoot, recursive: true);

        var summary = SessionSummary.Read(paths.RepositoryRoot);

        Assert.Null(summary.Objective);
        Assert.False(Directory.Exists(paths.StateRoot));
    }

    // ---- is the bridge there ----------------------------------------------------------------

    [Fact]
    public void No_handshake_means_nothing_was_served()
    {
        using var space = TestWorkspace.Create();

        Assert.Equal(BridgeLife.None, BridgeProbe.Ask(space.Host.Paths, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void A_handshake_left_by_a_dead_bridge_is_stale_not_running()
    {
        // ⚠️ Measured on this machine, 24/09/2026: EMBERWAKE and SISYPHOS both carried a bridge.json
        // from 09/09, and nothing had listened on either port for fifteen days.
        using var space = TestWorkspace.Create();
        var port = FreePort();
        File.WriteAllText(
            space.Host.Paths.BridgeHandshakeFile,
            JsonSerializer.Serialize(new Handshake($"http://127.0.0.1:{port}", port, new string('a', 64), space.Host.Paths.RepositoryRoot)));

        Assert.Equal(BridgeLife.Stale, BridgeProbe.Ask(space.Host.Paths, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task A_live_bridge_answers_for_its_own_project_and_writes_down_who_serves_it()
    {
        using var space = TestWorkspace.Create();
        await using var bridge = Bridge(space);
        bridge.Start();

        Assert.Equal(BridgeLife.Up, BridgeProbe.Ask(space.Host.Paths, TimeSpan.FromSeconds(5)));
        Assert.Equal(Environment.ProcessId, BridgeProbe.Read(space.Host.Paths)!.Pid);
    }

    [Fact]
    public async Task Another_projects_bridge_on_the_same_port_is_not_this_one_running()
    {
        // Ports are reused: a stale file can point where a different project's bridge listens now.
        using var serving = TestWorkspace.Create();
        using var stale = TestWorkspace.Create();
        await using var bridge = Bridge(serving);
        bridge.Start();

        File.WriteAllText(
            stale.Host.Paths.BridgeHandshakeFile,
            JsonSerializer.Serialize(new Handshake(bridge.Endpoint, bridge.Port, new string('b', 64), stale.Host.Paths.RepositoryRoot)));

        Assert.Equal(BridgeLife.Stale, BridgeProbe.Ask(stale.Host.Paths, TimeSpan.FromSeconds(5)));
    }

    // ---- deleting one ---------------------------------------------------------------------------

    [Fact]
    public void Deleting_a_session_takes_back_the_playbooks_and_nothing_of_the_operators()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        Playbooks.Install(paths);
        var mine = Path.Combine(Playbooks.Folder(paths), "my-own-skill");
        Directory.CreateDirectory(mine);
        File.WriteAllText(Path.Combine(mine, "SKILL.md"), "---\nname: my-own-skill\n---\nmine");

        var removed = Playbooks.Remove(paths);

        Assert.Equal(Playbooks.Names, removed);
        Assert.True(File.Exists(Path.Combine(mine, "SKILL.md")));
        Assert.All(Playbooks.Names, name => Assert.False(Directory.Exists(Path.Combine(Playbooks.Folder(paths), name))));
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static BridgeServer Bridge(TestWorkspace space)
    {
        var paths = space.Host.Paths;
        return new BridgeServer(
            space.Host,
            new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths)),
            new Interview(paths),
            new QuotaWatch(paths));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
