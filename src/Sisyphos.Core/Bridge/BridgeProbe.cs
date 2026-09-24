using System.Text.Json;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Bridge;

/// <summary>What asking a project's bridge whether it is there found.</summary>
public enum BridgeLife
{
    /// <summary>No handshake: nothing was ever served here, or it was stopped and cleaned up after itself.</summary>
    None,

    /// <summary>A handshake with nobody behind it — the bridge died without taking its file with it.</summary>
    Stale,

    /// <summary>It answered, and it is serving this project.</summary>
    Up,
}

/// <summary>
/// Whether a project's bridge is really up, asked of the bridge rather than of the file it left.
/// </summary>
/// <remarks>
/// ⚠️ <b><c>bridge.json</c> outlives its bridge.</b> A bridge that is killed rather than stopped — a
/// closed console, <c>taskkill</c>, a power cut — leaves the file behind with the port and token of a
/// process that is gone. Measured 24/09/2026 on this machine: EMBERWAKE and SISYPHOS both still carried
/// one from 09/09, fifteen days after anything last listened on those ports. A list that read
/// "running" from the file would offer the operator a pair to watch that nothing is serving, and would
/// hold back the one start that pair needed. So the file says where to ask, and <c>/health</c> answers.
///
/// ⚠️ <b>The answer has to name this project.</b> Ports are reused: project A's stale file can point
/// at a port project B's bridge took later, and B answering is not A running.
/// </remarks>
public static class BridgeProbe
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The handshake on disk, or null when there is none or it does not read.</summary>
    public static Handshake? Read(SisyphosPaths paths)
    {
        if (!File.Exists(paths.BridgeHandshakeFile))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Handshake>(File.ReadAllText(paths.BridgeHandshakeFile), Json);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Asks. Blocks for at most <paramref name="timeout"/>, so keep it off a UI thread.</summary>
    public static BridgeLife Ask(SisyphosPaths paths, TimeSpan timeout)
    {
        if (Read(paths) is not { Endpoint: { Length: > 0 } endpoint })
        {
            return File.Exists(paths.BridgeHandshakeFile) ? BridgeLife.Stale : BridgeLife.None;
        }

        try
        {
            using var http = new HttpClient { Timeout = timeout };
            using var response = http.GetAsync(endpoint.TrimEnd('/') + "/health").GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return BridgeLife.Stale;
            }

            using var health = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return health.RootElement.TryGetProperty("root", out var root) &&
                   root.GetString() is { } served &&
                   SamePlace(served, paths.RepositoryRoot)
                ? BridgeLife.Up
                : BridgeLife.Stale;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or
                                      InvalidOperationException or UriFormatException)
        {
            return BridgeLife.Stale;
        }
    }

    private static bool SamePlace(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
