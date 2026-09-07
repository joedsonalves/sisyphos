using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Watch;

/// <summary>
/// Watches the pair continuously, for nothing, and wakes the supervisor only when it matters.
/// </summary>
/// <remarks>
/// ⚠️ <b>This is the second rule of the project, as a class.</b> Watching is continuous and costs
/// zero; judging happens once a turn and costs the turn. Everything here is read from the process,
/// the disk, the clock and the gate — never by asking a chair what it is doing, because asking is
/// judging with extra steps.
///
/// ⚠️ <b>A wire that has already been reported is not reported again.</b> The same silence at
/// minute twenty and minute twenty-one is one event, and a supervisor woken every minute by it
/// would cost more than the condition ever could. Each wire fires once per turn, and again only if
/// it clears and comes back.
///
/// ⚠️ It takes no clock of its own and reads the host's. Every duration here is a subtraction
/// between a stamp the host wrote and a reading taken now; two clocks make all of them nonsense
/// that still looks like data — measured once as a turn that had "run 575 minutes" thirty
/// milliseconds after it opened.
/// </remarks>
public sealed class PairWatch(SisyphosHost host, RepoFacts repo)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastActivity = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _alreadyReported = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = host.Clock;
    private DateTimeOffset? _gateBrokenSince;

    /// <summary>Raised the first time a wire is touched in a turn.</summary>
    public event Action<ChairKind, TripwireHit>? Tripped;

    /// <summary>Paths the current mission named, per chair. Empty means the mission named none.</summary>
    private readonly Dictionary<ChairKind, IReadOnlyList<string>> _mission = [];

    /// <summary>Records that a chair was given a mission, and what it mentioned.</summary>
    /// <remarks>
    /// The paths are pulled out of the mission text rather than declared separately, because a
    /// supervisor writing a mission writes file names in it naturally and would not fill in a
    /// second field. A mission that names nothing turns the drift wire off for that turn, which is
    /// correct: there is nothing to drift from.
    /// </remarks>
    public void MissionGiven(ChairKind chair, string mission)
    {
        lock (_gate)
        {
            _mission[chair] = MentionedPaths(mission);
            Touch(chair);

            foreach (var wire in _alreadyReported.Where(w => w.StartsWith(chair.ToString(), StringComparison.Ordinal)).ToList())
            {
                _alreadyReported.Remove(wire);
            }

            _commands[chair.ToString()] = [];
        }
    }

    /// <summary>Something happened: a file changed, a command ran, the window said something.</summary>
    public void Touch(ChairKind chair)
    {
        lock (_gate)
        {
            _lastActivity[chair.ToString()] = _clock.GetUtcNow();
        }
    }

    /// <summary>Records a command a chair ran, so the destructive-git wire can see it.</summary>
    public void CommandRun(ChairKind chair, string commandLine)
    {
        lock (_gate)
        {
            if (!_commands.TryGetValue(chair.ToString(), out var list))
            {
                list = [];
                _commands[chair.ToString()] = list;
            }

            list.Add(commandLine);
            _lastActivity[chair.ToString()] = _clock.GetUtcNow();
        }
    }

    /// <summary>Records whether the last machine reading was green, so the broken-build wire can time it.</summary>
    public void GateReading(bool passed)
    {
        lock (_gate)
        {
            _gateBrokenSince = passed ? null : _gateBrokenSince ?? _clock.GetUtcNow();
        }
    }

    /// <summary>What the tool can see about a chair right now.</summary>
    public WatchState Look(ChairKind chair)
    {
        var seat = host.ChairFor(chair);
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            var since = _lastActivity.TryGetValue(chair.ToString(), out var last) ? last : seat.OpenTurn?.OpenedAt ?? now;

            return new WatchState(
                chair,
                seat.OpenTurn,
                seat.OpenTurn is { } open ? now - open.OpenedAt : TimeSpan.Zero,
                now - since,
                repo.Read(),
                _commands.TryGetValue(chair.ToString(), out var ran) ? [.. ran] : [],
                _gateBrokenSince is { } broken ? now - broken : null,
                Tripwires.MedianOf(host.ClosedTurns),
                _mission.TryGetValue(chair, out var mentioned) ? mentioned : []);
        }
    }

    /// <summary>Checks every wire, and announces only what has not been announced this turn.</summary>
    public IReadOnlyList<TripwireHit> Sweep(ChairKind chair)
    {
        var seat = host.ChairFor(chair);
        if (seat.OpenTurn is null)
        {
            return [];
        }

        var fresh = new List<TripwireHit>();

        foreach (var hit in Tripwires.Check(Look(chair)))
        {
            var key = $"{chair}/{seat.OpenTurn.Id}/{hit.Wire}";

            lock (_gate)
            {
                if (!_alreadyReported.Add(key))
                {
                    continue;
                }
            }

            fresh.Add(hit);
        }

        foreach (var hit in fresh)
        {
            Tripped?.Invoke(chair, hit);
        }

        return fresh;
    }

    /// <summary>How a wire reaches the supervisor: as a measured fact, labelled as the tool's.</summary>
    public static string Render(ChairKind chair, TripwireHit hit) =>
        $"[SISYPHOS measured, about the {chair} chair] {hit.Wire}: {hit.Says}" +
        Environment.NewLine + Environment.NewLine +
        "This does not stop the work and nothing has been undone. You decide: let it run, send a " +
        "note, or interrupt.";

    /// <summary>
    /// Pulls file-ish words out of a mission.
    /// </summary>
    /// <remarks>
    /// Deliberately crude — anything containing a slash or a dot with an extension. A precise
    /// parser would need the mission to be structured, and a supervisor writing prose at 3am will
    /// not structure it. Missing a path only turns one wire off; inventing one would fire it on
    /// every turn until somebody switched the wire off for good.
    /// </remarks>
    private static IReadOnlyList<string> MentionedPaths(string mission) =>
        [.. mission
            .Split([' ', '\t', '\n', '\r', ',', ';', '"', '\'', '(', ')', '`'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('.', ':'))
            .Where(word => word.Length > 3 && (word.Contains('/') || word.Contains('\\') ||
                                               (word.Contains('.') && Path.HasExtension(word))))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
}
