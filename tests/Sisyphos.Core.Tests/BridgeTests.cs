using System.Net;
using System.Net.Http.Json;

using Xunit;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The bridge, which exists because a turn cannot be closed from another process any other way.
/// </summary>
public sealed class BridgeTests : IAsyncLifetime
{
    private TestWorkspace _space = null!;
    private BridgeServer _bridge = null!;
    private HttpClient _http = null!;

    public ValueTask InitializeAsync()
    {
        _space = TestWorkspace.Create();
        var paths = _space.Host.Paths;

        _bridge = new BridgeServer(
            _space.Host,
            new PairEngine(_space.Host, new MachineGate(paths), new RepoFacts(paths)),
            new Interview(paths),
            new QuotaWatch(paths));

        _bridge.Start();
        _http = new HttpClient { BaseAddress = new Uri(_bridge.Endpoint + "/") };
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _bridge.DisposeAsync();
        _space.Dispose();
    }

    /// <summary>The suite's own cancellation, so a hung request fails the test instead of the run.</summary>
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void WithToken() => _http.DefaultRequestHeaders.Add("X-Sisyphos-Token", _bridge.Token);

    [Fact]
    public async Task Health_answers_without_a_token_because_it_says_nothing()
    {
        var response = await _http.GetAsync("health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Everything_else_refuses_without_the_token()
    {
        // ⚠️ Loopback keeps it off the network; the token keeps it away from every other process on
        // the machine, which on a developer's box is not a small population.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("brief", Ct)).StatusCode);

        _http.DefaultRequestHeaders.Add("X-Sisyphos-Token", "0000000000000000000000000000000000000000000000000000000000000000");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("brief", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_handshake_is_written_so_a_session_nobody_launched_still_finds_it()
    {
        Assert.True(File.Exists(_space.Host.Paths.BridgeHandshakeFile));

        var found = BridgeClient.Find(_space.Host.Paths);

        Assert.NotNull(found);
        Assert.Equal(_bridge.Endpoint, found.Endpoint);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_mission_opens_the_turn_and_a_second_one_is_refused()
    {
        WithToken();
        _space.Host.Seat(ChairKind.Worker);

        var first = await _http.PostAsJsonAsync("mission", new { chair = "worker", text = "do the thing" }, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotNull(_space.Host.Worker.OpenTurn);

        var second = await _http.PostAsJsonAsync("mission", new { chair = "worker", text = "do another thing" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task An_envelope_with_nothing_unsure_is_bounced_while_the_session_can_still_answer()
    {
        // ⚠️ Refused rather than accepted with a warning: an empty --unsure reads as "I did not
        // think" or "I did not count", and it is cheaper to bounce it now than to explain it after
        // judgement, when the session has moved on.
        WithToken();
        _space.Host.Seat(ChairKind.Worker);
        await _http.PostAsJsonAsync("mission", new { chair = "worker", text = "do the thing" }, Ct);

        var response = await _http.PostAsJsonAsync("turn", new
        {
            chair = "worker", did = "did it", why = "asked to", claims = "works", unsure = "   ",
        }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(TurnState.Open, _space.Host.Worker.OpenTurn!.State);
    }

    [Fact]
    public async Task Closing_a_turn_with_no_turn_open_is_a_conflict_and_not_a_crash()
    {
        WithToken();
        _space.Host.Seat(ChairKind.Worker);

        var response = await _http.PostAsJsonAsync("turn", new
        {
            chair = "worker", did = "did it", why = "asked to", claims = "works", unsure = "none",
        }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_parked_pair_refuses_the_next_mission_and_says_why()
    {
        WithToken();
        _space.Host.Seat(ChairKind.Worker);

        var parked = await _http.PostAsJsonAsync("quota", new { phrase = "5-hour limit reached", chair = "worker" }, Ct);
        Assert.Equal(HttpStatusCode.OK, parked.StatusCode);

        var refused = await _http.PostAsJsonAsync("mission", new { chair = "worker", text = "keep going" }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("parked", await refused.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Text_that_is_not_an_allowance_limit_parks_nothing()
    {
        // Parking on "the build failed" would stop the loop for hours over a compile error.
        WithToken();

        var response = await _http.PostAsJsonAsync("quota", new { phrase = "the build failed with 3 errors" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("does not read as an allowance limit", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(new QuotaWatch(_space.Host.Paths).IsParked());
    }

    [Fact]
    public async Task A_question_needs_what_the_session_is_doing_without_an_answer()
    {
        WithToken();

        var refused = await _http.PostAsJsonAsync("ask", new { question = "which port?", why = "it changes the config" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var accepted = await _http.PostAsJsonAsync("ask", new
        {
            question = "which port?", why = "it changes the config", anyway = "using 8080 and saying so", chair = "worker",
        }, Ct);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Contains("waiting", await accepted.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_route_says_so_rather_than_hanging()
    {
        WithToken();

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("whatever", Ct)).StatusCode);
    }
}
