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
    private readonly Dictionary<string, HashSet<string>> _commandsSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _alreadyReported = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = host.Clock;
    private DateTimeOffset? _gateBrokenSince;

    /// <summary>Raised the first time a wire is touched in a turn.</summary>
    public event Action<ChairKind, TripwireHit>? Tripped;

    /// <summary>
    /// When a chair last showed a sign of life that nobody had to report — its transcript being
    /// written. Null when it cannot be read.
    /// </summary>
    /// <remarks>
    /// ⚠️ Without this, silence was the age of the turn: nothing in production ever recorded
    /// activity, so <c>gone-quiet</c> reported "nothing for 360 minutes" about a worker that had
    /// committed thirty seconds earlier. Right by arithmetic accident on the night it was measured,
    /// and a wire that is right by accident is indistinguishable from one that measures — until the
    /// afternoon it shouts five times over a chair that is working.
    /// </remarks>
    public Func<ChairKind, DateTimeOffset?>? Heartbeat { get; init; }

    /// <summary>When the tool has promised to wake a chair, if it is asleep on purpose.</summary>
    /// <remarks>
    /// Read from the alarm clock, which only a chair's own request fills. It silences the two wires
    /// that would otherwise read a declared sleep as a chair gone dead, and nothing else.
    /// </remarks>
    public Func<ChairKind, DateTimeOffset?>? AsleepUntil { get; init; }

    /// <summary>Whether the operator keeps this project on this machine, so publishing it is a wire.</summary>
    public Func<bool>? KeptLocal { get; init; }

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
            _commandsSeen[chair.ToString()] = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Takes the commands the tool read out of a chair's own transcript.
    /// </summary>
    /// <remarks>
    /// ⚠️ Read, not reported, and that is the whole reason this exists beside
    /// <see cref="CommandRun"/>. A chair typing <c>git reset --hard</c> in its own shell used to be
    /// caught only if it decided to say so — the clause that protects the operator's ability to
    /// undo anything was, on the watching side, resting on the word of the one being watched.
    ///
    /// The transcript tail is re-read on every sweep, so the same command arrives many times; each
    /// counts once. A command issued before the turn opened belongs to the previous turn and is not
    /// charged to this one.
    /// </remarks>
    public void Saw(ChairKind chair, IEnumerable<SeenCommand> commands)
    {
        var opened = host.ChairFor(chair).OpenTurn?.OpenedAt;
        if (opened is null)
        {
            return;
        }

        lock (_gate)
        {
            var key = chair.ToString();
            if (!_commandsSeen.TryGetValue(key, out var seen))
            {
                seen = new HashSet<string>(StringComparer.Ordinal);
                _commandsSeen[key] = seen;
            }

            if (!_commands.TryGetValue(key, out var list))
            {
                list = [];
                _commands[key] = list;
            }

            foreach (var command in commands.Where(c => c.At >= opened))
            {
                if (!seen.Add($"{command.At:O}|{command.Command}"))
                {
                    continue;
                }

                list.Add(command.Command);

                if (!_lastActivity.TryGetValue(key, out var last) || command.At > last)
                {
                    _lastActivity[key] = command.At;
                }
            }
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
        var beat = Beat(chair);
        var asleep = Asleep(chair, now);
        var local = Local();

        lock (_gate)
        {
            // Quiet is counted from the LATEST sign of life, whichever kind it was: something the
            // tool was told, the transcript being written, or the turn itself opening. Taking the
            // first that happened to exist is how the age of a turn got reported as silence.
            var since = Latest(
                _lastActivity.TryGetValue(chair.ToString(), out var last) ? last : (DateTimeOffset?)null,
                beat,
                seat.OpenTurn?.OpenedAt) ?? now;

            return new WatchState(
                chair,
                seat.OpenTurn,
                seat.OpenTurn is { } open ? now - open.OpenedAt : TimeSpan.Zero,
                since < now ? now - since : TimeSpan.Zero,
                repo.Read(),
                _commands.TryGetValue(chair.ToString(), out var ran) ? [.. ran] : [],
                _gateBrokenSince is { } broken ? now - broken : null,
                Tripwires.MedianOf(host.ClosedTurns),
                _mission.TryGetValue(chair, out var mentioned) ? mentioned : [],
                asleep,
                local);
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

    private DateTimeOffset? Beat(ChairKind chair)
    {
        try
        {
            return Heartbeat?.Invoke(chair);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A beat that cannot be read is no beat, never a reason to lose the sweep.
            return null;
        }
    }

    private DateTimeOffset? Asleep(ChairKind chair, DateTimeOffset now)
    {
        try
        {
            return AsleepUntil?.Invoke(chair) is { } until && until > now ? until : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool Local()
    {
        try
        {
            return KeptLocal?.Invoke() ?? false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static DateTimeOffset? Latest(params DateTimeOffset?[] stamps)
    {
        DateTimeOffset? latest = null;

        foreach (var stamp in stamps)
        {
            if (stamp is { } value && (latest is null || value > latest))
            {
                latest = value;
            }
        }

        return latest;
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
