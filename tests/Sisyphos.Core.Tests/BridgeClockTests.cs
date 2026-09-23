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
using Sisyphos.Core.Timing;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The clock through the bridge: a chair asks to sleep, and the tool wakes it — or holds the next
/// mission until the moment the supervisor chose.
/// </summary>
/// <remarks>
/// Real HTTP on loopback and a clock the test moves by hand, so every "at 16:00:05" here is asserted
/// rather than waited for.
/// </remarks>
public sealed class BridgeClockTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Afternoon = new(2026, 9, 23, 15, 2, 10, TimeSpan.Zero);

    private TestWorkspace _space = null!;
    private FakeClock _clock = null!;
    private FakeHands _hands = null!;
    private QuotaWatch _quota = null!;
    private PairEngine _engine = null!;
    private BridgeServer _bridge = null!;
    private HttpClient _http = null!;

    private SisyphosHost Host => _space.Host;

    private AlarmClock Alarms => _bridge.Alarms;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _clock = new FakeClock(Afternoon);
        _space = TestWorkspace.Create(_clock);
        _hands = new FakeHands();

        var paths = Host.Paths;
        _quota = new QuotaWatch(paths, _clock);
        _engine = new PairEngine(Host, new MachineGate(paths), new RepoFacts(paths));

        _bridge = new BridgeServer(
            Host,
            _engine,
            new Interview(paths),
            _quota,
            new Courier(Host, _hands, _clock));

        _bridge.Start();
        _http = new HttpClient { BaseAddress = new Uri(_bridge.Endpoint + "/") };
        _http.DefaultRequestHeaders.Add("X-Sisyphos-Token", _bridge.Token);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _bridge.DisposeAsync();
        _space.Dispose();
    }

    private void OnScreen(params ChairKind[] chairs)
    {
        foreach (var chair in chairs)
        {
            _ = Host.Resume(chair) ?? Host.Seat(chair);
            Host.AttachWindow(chair, new ChairWindow(0x100 + (int)chair, 999, $"SISYPHOS {chair} #1", "CASCADIA_HOSTING_WINDOW_CLASS"));
        }
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> Post(string route, object body)
    {
        var response = await _http.PostAsJsonAsync(route, body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    // ---- asking to sleep -------------------------------------------------------------------------

    [Fact]
    public async Task A_chair_asks_for_the_next_H1_close_and_is_told_exactly_when_by_the_tool()
    {
        var (status, body) = await Post("sleep", new { chair = "worker", candle = "h1", why = "read the closed candle" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("2026-09-23T16:00:05.0000000Z", body.GetProperty("wakeAtUtc").GetString());
        Assert.Equal("57 min 55 s", body.GetProperty("in").GetString());
        Assert.Contains("Stop now", body.GetProperty("says").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sleeping_without_saying_what_for_is_refused()
    {
        // The reason is the first thing the call reminds the chair of, and a session woken an hour
        // later does not remember what it meant to do.
        var (status, _) = await Post("sleep", new { chair = "worker", candle = "H1" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(Alarms.All());
    }

    [Fact]
    public async Task A_nap_is_once_and_a_rhythm_is_asked_for_by_its_own_name()
    {
        var (status, body) = await Post("sleep", new { chair = "worker", every = "30m", why = "keep checking" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("cadence", body.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_candle_nobody_can_read_is_refused_with_how_to_write_one()
    {
        var (status, body) = await Post("sleep", new { chair = "worker", candle = "hourly-ish", why = "x" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("H1", body.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fast_rhythm_is_allowed_and_what_it_costs_is_said_out_loud()
    {
        // ⚠️ Not refused — the operator may want it — but a chair woken 1,440 times a day is 1,440
        // turns somebody pays for, and it is told so in the same breath.
        var (status, body) = await Post("cadence", new { chair = "worker", candle = "M1", why = "every minute" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("1,440 calls a day", body.GetProperty("says").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rhythm_stops_when_the_chair_says_so()
    {
        await Post("cadence", new { chair = "worker", candle = "H1", why = "evaluate" });
        Assert.NotNull(Alarms.CadenceOf(ChairKind.Worker));

        var (status, body) = await Post("cadence", new { chair = "worker", stop = true });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("stopped").GetBoolean());
        Assert.Null(Alarms.CadenceOf(ChairKind.Worker));
    }

    // ---- being woken ---------------------------------------------------------------------------

    [Fact]
    public async Task The_chair_is_woken_at_its_moment_and_the_call_starts_with_the_time()
    {
        OnScreen(ChairKind.Worker);
        await Post("sleep", new { chair = "worker", @in = "10m", why = "look at the CI run" });

        Assert.Empty(_bridge.WakeDue());

        _clock.Advance(TimeSpan.FromMinutes(10));
        var said = Assert.Single(_bridge.WakeDue());

        Assert.Contains("woken", said, StringComparison.Ordinal);
        var call = Assert.Single(_hands.Sent).Text;
        Assert.StartsWith("[SISYPHOS measured, about the Worker chair", call, StringComparison.Ordinal);
        Assert.Contains("It is 2026-09-23 15:12:10 UTC", call, StringComparison.Ordinal);
        Assert.Contains("look at the CI run", call, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_called_while_the_pair_is_parked_and_the_call_comes_late_after()
    {
        // ⚠️ A chair woken into an allowance wall answers with the wall, and the call is lost for the
        // price of a refusal. It waits with the pair, and says it is late when it comes.
        OnScreen(ChairKind.Worker);
        await Post("sleep", new { chair = "worker", @in = "10m", why = "evaluate" });
        await Post("quota", new { phrase = "5-hour limit reached", chair = "worker" });

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(_bridge.WakeDue());
        Assert.Empty(_hands.Sent);

        _clock.Advance(_quota.Last()!.Until - _clock.GetUtcNow() + TimeSpan.FromMinutes(1));
        Assert.Single(_bridge.WakeDue());

        Assert.Contains("late", Assert.Single(_hands.Sent).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_with_no_window_to_type_into_is_kept_for_another_try()
    {
        _ = Host.Seat(ChairKind.Worker);
        await Post("sleep", new { chair = "worker", @in = "10m", why = "evaluate" });

        _clock.Advance(TimeSpan.FromMinutes(10));
        var said = Assert.Single(_bridge.WakeDue());

        Assert.Contains("no window", said, StringComparison.Ordinal);
        Assert.True(Assert.Single(Alarms.All()).Retrying);
    }

    [Fact]
    public async Task A_mission_wakes_a_sleeping_chair_so_the_old_call_never_arrives_in_the_middle()
    {
        OnScreen(ChairKind.Worker);
        await Post("sleep", new { chair = "worker", @in = "30m", why = "later" });

        var (status, body) = await Post("mission", new { chair = "worker", text = "do this now" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("a0001", body.GetProperty("wokeFromNap").GetString());
        Assert.Null(Alarms.NapOf(ChairKind.Worker));
    }

    // ---- the verdict that waits for the close ----------------------------------------------------

    private async Task<string> AClosedWorkerTurn()
    {
        OnScreen(ChairKind.Worker, ChairKind.Supervisor);
        await Post("mission", new { chair = "worker", text = "place the H1 order if the signal holds" });

        var (_, closed) = await Post("turn", new
        {
            chair = "worker",
            did = "Evaluate the 15:00 candle and place no order",
            why = "the signal did not hold",
            claims = "nothing to claim",
            unsure = "whether the spread was stale",
            next = "evaluate the 16:00 candle",
        });

        return closed.GetProperty("turnId").GetString()!;
    }

    [Fact]
    public async Task A_verdict_can_hold_the_next_mission_until_the_close_and_the_worker_hears_nothing_until_then()
    {
        var judged = await AClosedWorkerTurn();
        var typedBefore = _hands.Sent.Count;

        var (status, body) = await Post("verdict", new
        {
            turnId = judged,
            accept = true,
            why = "No signal, no order, and the log says why.",
            next = "Evaluate the 16:00 candle.",
            rung = "Reading",
            candle = "H1",
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Object, body.GetProperty("held").ValueKind);
        Assert.Equal(string.Empty, body.GetProperty("nextTurn").GetString());
        Assert.Null(Host.Worker.OpenTurn);
        Assert.Equal(typedBefore, _hands.Sent.Count);

        _clock.Advance(new DateTimeOffset(2026, 9, 23, 16, 0, 5, TimeSpan.Zero) - _clock.GetUtcNow());
        Assert.Single(_bridge.WakeDue());

        Assert.NotNull(Host.Worker.OpenTurn);
        var letter = _hands.Sent[^1].Text;
        Assert.StartsWith("ACCEPTED. No signal, no order", letter, StringComparison.Ordinal);
        Assert.Contains("Next: Evaluate the 16:00 candle.", letter, StringComparison.Ordinal);
        Assert.Contains("[SISYPHOS clock] The supervisor held this", letter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hold_with_no_next_mission_refuses_the_whole_verdict()
    {
        // Recorded and then delivered at once would be exactly what the supervisor asked not to happen.
        var judged = await AClosedWorkerTurn();

        var (status, _) = await Post("verdict", new { turnId = judged, accept = true, why = "fine", candle = "H1" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Null(_engine.VerdictFor(judged));
    }

    [Fact]
    public async Task A_hold_that_cannot_be_read_refuses_the_whole_verdict()
    {
        var judged = await AClosedWorkerTurn();

        var (status, _) = await Post("verdict", new { turnId = judged, accept = true, why = "fine", next = "go on", candle = "soonish" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Null(_engine.VerdictFor(judged));
        Assert.Null(Alarms.Held());
    }

    [Fact]
    public async Task The_rung_the_supervisor_spent_is_what_gets_recorded()
    {
        // ⚠️ The CLI never sent --rung, so every dossier recorded its floor and the gap §11 asks
        // about was always zero. Through the bridge it has always been read; this pins that it is.
        var judged = await AClosedWorkerTurn();

        await Post("verdict", new { turnId = judged, accept = true, why = "fine", next = "go on", rung = "Audit" });

        Assert.Equal(Sisyphos.Core.Triage.Rung.Audit, _engine.DossierFor(judged)!.RungUsed);
    }

    [Fact]
    public async Task The_state_says_who_is_asleep_and_until_when()
    {
        await Post("sleep", new { chair = "supervisor", candle = "H4", why = "review the 16:00 close" });

        var state = JsonDocument.Parse(await _http.GetStringAsync("state", Ct)).RootElement;
        var supervisor = state.GetProperty("chairs").EnumerateArray().First(c => c.GetProperty("chair").GetString() == "Supervisor");

        Assert.Contains("2026-09-23 16:00:05 UTC", supervisor.GetProperty("asleepUntil").GetString(), StringComparison.Ordinal);
    }
}
