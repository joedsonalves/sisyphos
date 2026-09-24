using Xunit;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Safety;

namespace Sisyphos.Core.Tests;

/// <summary>
/// What the operator says to a pair already at work: into the charter for every session to come,
/// and to the supervisor sitting in the chair now.
/// </summary>
public sealed class OperatorOrderTests
{
    private const string Objective = "Finish EMBERWAKE: the whole PRD, tested, with its art.";

    private static OperatorAct Click() => OperatorAct.Clicked(OperatorAct.TheOrder, "the SISYPHOS window");

    // ---- into the charter -------------------------------------------------------------------

    [Fact]
    public void An_order_joins_the_objective_and_nothing_else_in_the_charter_moves()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var store = new CharterStore(paths);
        var seeded = store.EnsureSeeded(Objective);

        // A section the supervisor added by hand: a re-render would drop it without a word.
        File.AppendAllText(paths.CharterFile, Environment.NewLine + "## Supervisor's notes" + Environment.NewLine + Environment.NewLine + "The ladder is the hard part." + Environment.NewLine);
        var before = File.ReadAllText(paths.CharterFile);

        new OperatorOrders(paths).Give("agora faça o modo escuro também", Click());

        var after = File.ReadAllText(paths.CharterFile);
        var read = store.Read();

        Assert.StartsWith(Objective, read.Charter!.Objective, StringComparison.Ordinal);
        Assert.Contains("agora faça o modo escuro também", read.Charter.Objective, StringComparison.Ordinal);
        Assert.Contains("The operator clicked it in the SISYPHOS window.", read.Charter.Objective, StringComparison.Ordinal);
        Assert.Equal(seeded.Prohibitions, read.Charter.Prohibitions);
        Assert.Contains("The ladder is the hard part.", after, StringComparison.Ordinal);
        Assert.False(read.WasTamperedWith);
        Assert.Equal(before, File.ReadAllText(Assert.Single(store.History())));
    }

    [Fact]
    public void An_order_with_headings_of_its_own_stays_whole()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var store = new CharterStore(paths);
        var seeded = store.EnsureSeeded(Objective);

        new OperatorOrders(paths).Give("Faça isto:\n## Requisitos\n- tema escuro\n- exportar CSV", Click());

        var read = store.Read().Charter!;

        Assert.Contains("- exportar CSV", read.Objective, StringComparison.Ordinal);
        Assert.Equal(seeded.DoneForACycle, read.DoneForACycle);
        Assert.Equal(seeded.OrderOfWork, read.OrderOfWork);
    }

    [Fact]
    public void There_is_no_order_to_add_before_there_is_a_charter()
    {
        // A first order is not an addition to anything: it is the objective, and start seeds with it.
        using var space = TestWorkspace.Create();

        Assert.Throws<InvalidOperationException>(() => new OperatorOrders(space.Host.Paths).Give("do it", Click()));
    }

    [Fact]
    public void An_empty_order_is_not_an_order()
    {
        using var space = TestWorkspace.Create();
        new CharterStore(space.Host.Paths).EnsureSeeded(Objective);

        Assert.Throws<ArgumentException>(() => new OperatorOrders(space.Host.Paths).Give("   ", Click()));
    }

    [Fact]
    public void Orders_wait_until_delivered_and_never_share_a_number()
    {
        using var space = TestWorkspace.Create();
        new CharterStore(space.Host.Paths).EnsureSeeded(Objective);
        var orders = new OperatorOrders(space.Host.Paths);

        var first = orders.Give("one", Click());
        var second = orders.Give("two", Click());
        orders.Delivered(first.Id);

        Assert.Equal("o0001", first.Id);
        Assert.Equal("o0002", second.Id);
        Assert.Equal(new[] { "o0002" }, orders.Pending().Select(o => o.Id));
        Assert.Equal(2, orders.All().Count);
    }

    // ---- to the supervisor, through the bridge ------------------------------------------------

    private sealed record Rig(TestWorkspace Space, BridgeServer Bridge, FakeHands Hands) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Bridge.DisposeAsync();
            Space.Dispose();
        }
    }

    private static Rig Build(bool supervisorOnScreen = true)
    {
        var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var hands = new FakeHands();
        var bridge = new BridgeServer(
            space.Host,
            new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths)),
            new Interview(paths),
            new QuotaWatch(paths),
            new Courier(space.Host, hands));

        new CharterStore(paths).EnsureSeeded(Objective);

        foreach (var chair in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
        {
            space.Host.Seat(chair);
            if (chair is ChairKind.Worker || supervisorOnScreen)
            {
                space.Host.AttachWindow(chair, new ChairWindow(0x100 + (int)chair, 999, $"SISYPHOS {chair} #1", "CASCADIA_HOSTING_WINDOW_CLASS"));
            }
        }

        return new Rig(space, bridge, hands);
    }

    [Fact]
    public async Task A_pending_order_goes_to_the_supervisor_once_and_never_to_the_worker()
    {
        await using var rig = Build();
        var orders = new OperatorOrders(rig.Space.Host.Paths);
        orders.Give("comece pelo modo escuro", Click());

        var said = rig.Bridge.OrdersDue();
        var again = rig.Bridge.OrdersDue();

        var (window, text) = Assert.Single(rig.Hands.Sent);
        Assert.Equal("SISYPHOS Supervisor #1", window.Title);
        Assert.Contains("comece pelo modo escuro", text, StringComparison.Ordinal);
        Assert.Single(said);
        Assert.Empty(again);
        Assert.Empty(orders.Pending());
    }

    [Fact]
    public async Task A_stopped_pair_keeps_the_order_and_hands_it_over_when_it_moves_again()
    {
        await using var rig = Build();
        var paths = rig.Space.Host.Paths;
        var orders = new OperatorOrders(paths);
        orders.Give("comece pelo modo escuro", Click());
        var stop = new StopSign(paths);
        stop.Raise("the operator", "not now");

        Assert.Empty(rig.Bridge.OrdersDue());
        Assert.Single(orders.Pending());

        stop.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the SISYPHOS window"));
        rig.Bridge.OrdersDue();

        Assert.Empty(orders.Pending());
        Assert.Contains(rig.Hands.Sent, s => s.Text.Contains("comece pelo modo escuro", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_supervisor_window_the_order_waits_rather_than_being_lost()
    {
        await using var rig = Build(supervisorOnScreen: false);
        var orders = new OperatorOrders(rig.Space.Host.Paths);
        orders.Give("comece pelo modo escuro", Click());

        Assert.Empty(rig.Bridge.OrdersDue());
        Assert.Single(orders.Pending());
        Assert.Empty(rig.Hands.Sent);
    }
}
