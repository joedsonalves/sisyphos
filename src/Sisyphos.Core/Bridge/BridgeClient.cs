using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Bridge;

/// <param name="Ok">Whether the bridge accepted it.</param>
/// <param name="Status">The HTTP status, for a caller that wants to branch on it.</param>
/// <param name="Body">The raw JSON, so nothing is lost on the way to a human reading it.</param>
public sealed record BridgeReply(bool Ok, int Status, string Body)
{
    public T? As<T>()
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Body, BridgeClient.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// How the CLI reaches the running SISYPHOS.
/// </summary>
/// <remarks>
/// It looks in two places, in this order, and the order matters:
///
/// 1. <b>The environment</b> — <c>SISYPHOS_BRIDGE</c> and <c>SISYPHOS_TOKEN</c>, set by the chair
///    launcher. A session launched by SISYPHOS is talking to the SISYPHOS that launched it, and
///    nothing on disk should be able to redirect it.
/// 2. <b>The handshake file</b> — for a terminal the operator opened by hand, and for a session
///    whose launcher predates the current run.
///
/// ⚠️ Its absence is a contract. No handshake and no environment means <b>nothing is running</b>,
/// and every caller relies on that: a client that invented a default port would send a turn into
/// whatever else happens to be listening there.
/// </remarks>
public sealed class BridgeClient
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(20) };

    private BridgeClient(string endpoint, string token)
    {
        Endpoint = endpoint;
        _http.BaseAddress = new Uri(endpoint.TrimEnd('/') + "/");
        _http.DefaultRequestHeaders.Add("X-Sisyphos-Token", token);
    }

    public string Endpoint { get; }

    /// <summary>Finds the running bridge, or null when there is none.</summary>
    public static BridgeClient? Find(SisyphosPaths paths)
    {
        var endpoint = Environment.GetEnvironmentVariable("SISYPHOS_BRIDGE");
        var token = Environment.GetEnvironmentVariable("SISYPHOS_TOKEN");

        if (!string.IsNullOrWhiteSpace(endpoint) && !string.IsNullOrWhiteSpace(token))
        {
            return new BridgeClient(endpoint, token);
        }

        if (!File.Exists(paths.BridgeHandshakeFile))
        {
            return null;
        }

        try
        {
            var handshake = JsonSerializer.Deserialize<Handshake>(File.ReadAllText(paths.BridgeHandshakeFile), Json);
            return handshake is null || string.IsNullOrWhiteSpace(handshake.Token)
                ? null
                : new BridgeClient(handshake.Endpoint, handshake.Token);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public BridgeReply Get(string path) => Send(() => _http.GetAsync(path));

    /// <remarks>
    /// ⚠️ Always sends a body, even when there is nothing to say. http.sys answers a POST with no
    /// Content-Length itself, with 411, in HTML, before the server sees it — so the caller gets a
    /// web page where it expected JSON and cannot read the error.
    /// </remarks>
    public BridgeReply Post(string path, object? body = null) =>
        Send(() => _http.PostAsJsonAsync(path, body ?? new { }, Json));

    private BridgeReply Send(Func<Task<HttpResponseMessage>> call)
    {
        try
        {
            using var response = call().GetAwaiter().GetResult();
            var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return new BridgeReply(response.IsSuccessStatusCode, (int)response.StatusCode, text);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // A dead endpoint is the ordinary case after a rebuild, and the message says so plainly
            // rather than leaving an agent to guess from a stack trace.
            return new BridgeReply(false, 0, $"{{\"ok\":false,\"message\":\"No SISYPHOS answered at {Endpoint}: {e.Message}\"}}");
        }
    }
}
