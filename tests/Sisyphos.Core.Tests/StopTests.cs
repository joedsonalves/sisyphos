using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Timing;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Clause I3: the operator can stop everything, at any moment, and the stop is immediate.
/// </summary>
/// <remarks>
/// ⚠️ Until these existed, I3 was an immutable clause with no code behind it — the only one of the
/// six. A pair that wakes itself on the hour and trades is the wrong thing to leave running on a
/// sentence.
/// </remarks>
public sealed class StopTests
{
    private static readonly DateTimeOffset Night = new(2026, 9, 24, 3, 12, 0, TimeSpan.Zero);

    [Fact]
    public void Anybody_may_stop_the_pair_and_the_record_says_who_and_why()
    {
        using var space = TestWorkspace.Create();
        var sign = new StopSign(space.Host.Paths, new FakeClock(Night));

        sign.Raise("the worker chair", "the daily loss limit was hit");
        var stop = sign.Current();

        Assert.True(sign.InForce);
        Assert.Equal("the worker chair", stop!.By);
        Assert.Equal("the daily loss limit was hit", stop.Why);
        Assert.Equal(Night, stop.At);
    }

    [Theory]
    [InlineData("")]
    [InlineData("parem tudo, volto amanhã")]
    [InlineData("{ not json")]
    public void A_STOP_written_by_hand_is_still_a_stop_whatever_it_says(string content)
    {
        // ⚠️ The file is the brake that works when nothing else does — from another machine through a
        // synced folder, with a text editor, with `echo > STOP`. A brake that needs the right paperwork
        // to work is not a brake.
        using var space = TestWorkspace.Create();
        var sign = new StopSign(space.Host.Paths);
        File.WriteAllText(sign.File, content);

        var stop = sign.Current();

        Assert.NotNull(stop);
        Assert.Equal("somebody, by hand", stop.By);
    }

    [Fact]
    public void Only_an_act_about_resuming_starts_the_pair_again()
    {
        using var space = TestWorkspace.Create();
        var sign = new StopSign(space.Host.Paths);
        sign.Raise("the operator", "looking at something");

        Assert.Throws<ArgumentException>(() => sign.Lift(OperatorAct.Clicked("c1", "the window")));
        Assert.True(sign.InForce);

        sign.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the window"));

        Assert.False(sign.InForce);
        Assert.Null(sign.Current());
    }

    [Fact]
    public void Lifting_leaves_a_record_that_tells_it_apart_from_a_file_that_vanished()
    {
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Night);
        var sign = new StopSign(space.Host.Paths, clock);
        var stop = sign.Raise("the operator", "x");

        Assert.False(sign.LiftedSince(stop.At));

        sign.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the window", clock));

        Assert.True(sign.LiftedSince(stop.At));
        Assert.False(sign.LiftedSince(stop.At.AddMinutes(1)));
    }

    [Fact]
    public void The_sentence_to_resume_is_its_own_and_not_a_promotion()
    {
        Assert.Equal("yes, resume the pair", OperatorAct.PhraseFor(OperatorAct.TheResume));
        Assert.Equal("yes, promote c7", OperatorAct.PhraseFor("c7"));

        Assert.Equal(OperatorAct.TheResume, OperatorAct.Typed(OperatorAct.TheResume, "yes, resume the pair").About);
        Assert.Throws<ArgumentException>(() => OperatorAct.Typed(OperatorAct.TheResume, "yes, promote resume"));
    }

    [Fact]
    public void What_a_chair_is_told_is_to_close_its_envelope_and_stop_its_bots()
    {
        var notice = StopSign.Notice(new StopRecord("the operator", "checking the exchange", Night));

        Assert.StartsWith("STOP — the operator stopped the pair at 2026-09-24 03:12:00 UTC", notice, StringComparison.Ordinal);
        Assert.Contains("`sisyphos turn`", notice, StringComparison.Ordinal);
        Assert.Contains("a bot that keeps trading after a STOP", notice, StringComparison.Ordinal);
        Assert.Contains("do not remove the STOP file", notice, StringComparison.Ordinal);
    }
}

/// <summary>The stop, through the bridge the chairs talk to.</summary>
public sealed class BridgeStopTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Night = new(2026, 9, 24, 3, 12, 0, TimeSpan.Zero);

    private TestWorkspace _space = null!;
    private FakeClock _clock = null!;
    private FakeHands _hands = null!;
    private PairEngine _engine = null!;
    private StopSign _stop = null!;
    private BridgeServer _bridge = null!;
    private HttpClient _http = null!;

    private SisyphosHost Host => _space.Host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _clock = new FakeClock(Night);
        _space = TestWorkspace.Create(_clock);
        _hands = new FakeHands();

        var paths = Host.Paths;
        _engine = new PairEngine(Host, new MachineGate(paths), new RepoFacts(paths));
        _stop = new StopSign(paths, _clock);

        _bridge = new BridgeServer(
            Host,
            _engine,
            new Interview(paths),
            new QuotaWatch(paths, _clock),
            new Courier(Host, _hands, _clock),
            stop: _stop);

        _bridge.Start();
        _http = new HttpClient { BaseAddress = new Uri(_bridge.Endpoint + "/") };
        _http.DefaultRequestHeaders.Add("X-Sisyphos-Token", _bridge.Token);

        foreach (var chair in (ChairKind[])[ChairKind.Worker, ChairKind.Supervisor])
        {
            Host.Seat(chair);
            Host.AttachWindow(chair, new ChairWindow(0x200 + (int)chair, 999, $"SISYPHOS {chair} #1", "CASCADIA_HOSTING_WINDOW_CLASS"));
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _bridge.DisposeAsync();
        _space.Dispose();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> Post(string route, object body)
    {
        var response = await _http.PostAsJsonAsync(route, body, Ct);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone());
    }

    private void Resume() => _stop.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the test", _clock));

    [Fact]
    public async Task A_stopped_pair_refuses_a_mission_and_says_who_stopped_it()
    {
        _stop.Raise("the operator", "reading the night's log");

        var (status, body) = await Post("mission", new { chair = "worker", text = "keep going" });

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("the operator", body.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Null(Host.Worker.OpenTurn);
    }

    [Fact]
    public async Task A_chair_can_pull_the_brake_through_the_bridge_but_nothing_there_releases_it()
    {
        var (status, _) = await Post("stop", new { chair = "worker", text = "the daily loss limit was hit" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("the worker chair", _stop.Current()!.By);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsJsonAsync("go", new { }, Ct)).StatusCode);
    }

    [Fact]
    public void Each_chair_on_screen_is_told_once_and_nobody_is_called_while_stopped()
    {
        _bridge.Alarms.Nap(ChairKind.Worker, WakeRule.After(TimeSpan.FromMinutes(5)), "evaluate the close", "worker-1");
        _stop.Raise("the operator", "looking");
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(2, _bridge.WakeDue().Count);
        Assert.All(_hands.Sent, sent => Assert.Contains("STOP — the operator stopped the pair", sent.Text, StringComparison.Ordinal));

        Assert.Empty(_bridge.WakeDue());
        Assert.Equal(2, _hands.Sent.Count);
        Assert.NotNull(_bridge.Alarms.NapOf(ChairKind.Worker));
    }

    [Fact]
    public void When_the_operator_starts_it_again_the_due_call_goes_and_says_it_is_late()
    {
        _bridge.Alarms.Nap(ChairKind.Worker, WakeRule.After(TimeSpan.FromMinutes(5)), "evaluate the close", "worker-1");
        _stop.Raise("the operator", "looking");
        _clock.Advance(TimeSpan.FromMinutes(40));
        _bridge.WakeDue();

        Resume();
        Assert.Single(_bridge.WakeDue());

        var call = _hands.Sent[^1].Text;
        Assert.Contains("This is the call you asked for", call, StringComparison.Ordinal);
        Assert.Contains("late", call, StringComparison.Ordinal);
    }

    [Fact]
    public void A_STOP_that_vanishes_without_the_operator_is_put_back()
    {
        // ⚠️ A chair, a sync or an accident taking the brake off is not the operator changing their
        // mind. The bridge has seen the stop, so a missing file with no lift record goes back.
        _stop.Raise("the operator", "looking");
        Assert.NotNull(_bridge.Halted());

        File.Delete(_stop.File);

        var back = _bridge.Halted();
        Assert.NotNull(back);
        Assert.True(_stop.InForce);
        Assert.Contains("put back by SISYPHOS", back.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stop_the_operator_lifted_stays_lifted()
    {
        _stop.Raise("the operator", "looking");
        Assert.NotNull(_bridge.Halted());

        _clock.Advance(TimeSpan.FromMinutes(1));
        Resume();

        Assert.Null(_bridge.Halted());
        Assert.False(_stop.InForce);
    }

    [Fact]
    public async Task A_verdict_given_while_stopped_is_recorded_and_its_next_mission_waits_for_the_operator()
    {
        // Stopping is immediate for delivery and polite for work: the accepted turn is kept and
        // committed, and nothing reaches the worker until the operator starts the pair again.
        await Post("mission", new { chair = "worker", text = "evaluate the 03:00 candle" });
        var (_, closed) = await Post("turn", new
        {
            chair = "worker", did = "Skip the 03:00 candle", why = "no signal", claims = "nothing", unsure = "the spread", next = "the 04:00 one",
        });
        var judged = closed.GetProperty("turnId").GetString()!;

        _stop.Raise("the operator", "looking at the log");
        var before = _hands.Sent.Count;

        var (status, body) = await Post("verdict", new { turnId = judged, accept = true, why = "Fine.", next = "Evaluate the 04:00 candle." });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("the operator", body.GetProperty("stopped").GetString());
        Assert.NotNull(_engine.VerdictFor(judged));
        Assert.Null(Host.Worker.OpenTurn);

        _bridge.WakeDue();
        Assert.DoesNotContain(_hands.Sent.Skip(before), s => s.Text.Contains("Evaluate the 04:00 candle", StringComparison.Ordinal));

        Resume();
        _clock.Advance(TimeSpan.FromSeconds(2));
        _bridge.WakeDue();

        Assert.NotNull(Host.Worker.OpenTurn);
        Assert.Contains(_hands.Sent, s => s.Text.StartsWith("ACCEPTED. Fine.", StringComparison.Ordinal) &&
                                          s.Text.Contains("Next: Evaluate the 04:00 candle.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_state_says_it_is_stopped_and_by_whom()
    {
        _stop.Raise("the operator", "reading");

        var state = JsonDocument.Parse(await _http.GetStringAsync("state", Ct)).RootElement;

        Assert.Equal("the operator", state.GetProperty("stopped").GetProperty("by").GetString());
    }
}
