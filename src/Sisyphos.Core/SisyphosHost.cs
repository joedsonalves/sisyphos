using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core;

/// <summary>
/// The single object the window, the bridge and the CLI all talk to.
/// </summary>
/// <remarks>
/// One shared instance behind one coarse lock, rather than a service graph. The invariants that
/// matter here are invariants of the <i>whole</i> state, not of one component:
///
/// <list type="bullet">
///   <item>a turn never closes twice;</item>
///   <item>a chair never rotates while the other chair is rotating.</item>
/// </list>
///
/// Neither of them can be held inside a <c>Chair</c> or a <c>Turn</c>, because each spans things
/// those types cannot see. A lock per component would be several locks, none of which is holding
/// the thing that actually needs holding. A coarse lock states that honestly. The critical
/// sections are short — the long work, launching a window and running a gate, happens outside it.
///
/// ⚠️ Violations throw rather than returning false, and that is deliberate. Every one of them
/// means the loop is in a state its own design says is impossible, and the loop runs at night
/// with nobody watching. A refusal that returns a value is a refusal some caller ignores; the
/// only failure worse than a crash at 3am is a pair that kept going with two sessions in one
/// chair and a journal that reads as if all was well.
///
/// ⚠️ Nothing here can mark a turn accepted. Acceptance needs a machine reading, and the only
/// path to it will be <c>PairEngine.CloseTurnAsync</c>. This type holds the seats and the moves;
/// it deliberately owns no verdict for anyone to set without a gate having run.
/// </remarks>
public sealed class SisyphosHost
{
    private readonly Lock _gate = new();
    private readonly Chair _supervisor = new(ChairKind.Supervisor);
    private readonly Chair _worker = new(ChairKind.Worker);
    private readonly Dictionary<string, Turn> _turns = new(StringComparer.Ordinal);
    private readonly List<Turn> _closed = [];
    private readonly TimeProvider _clock;
    private readonly IChairMemory? _memory;
    private Rotation? _rotation;
    private int _cycle = 1;
    private int _turnsOpened;
    private int _rotationsBegun;

    public SisyphosHost(SisyphosPaths paths, TimeProvider? clock = null, IChairMemory? memory = null)
    {
        Paths = paths;
        _clock = clock ?? TimeProvider.System;
        _memory = memory;
        Paths.EnsureCreated();
        KeptOutOfHistory = ProtectTheStateRoot();

        // ⚠️ Picked up before anything else runs. A process that starts counting turns again from
        // one names its next turn after the one still open, and puts the night back in cycle 1.
        var progress = _memory?.ReadProgress() ?? Progress.None;
        _turnsOpened = progress.TurnsOpened;
        _cycle = progress.Cycle;
    }

    /// <summary>What was done to keep the state root out of the pointed project's history.</summary>
    public string? KeptOutOfHistory { get; }

    /// <summary>
    /// The clock this host stamps everything with.
    /// </summary>
    /// <remarks>
    /// ⚠️ Exposed so that nothing else has to be handed a second one. A watch given its own clock
    /// while the host kept another produced a turn that had "run 575 minutes" thirty milliseconds
    /// after it opened — every duration in the product is a subtraction between two stamps, and two
    /// clocks make every one of those subtractions meaningless in a way that looks like data.
    /// </remarks>
    public TimeProvider Clock => _clock;

    /// <summary>
    /// Makes sure <c>.sisyphos/</c> can never be committed by the project it is sitting in.
    /// </summary>
    /// <remarks>
    /// ⚠️ Found by running a whole cycle in a fresh repository: the dossier listed
    /// <c>.sisyphos/bridge.json</c> among the files that changed, which means the first accepted
    /// cycle in any new project would have committed and pushed <b>the bridge token in clear
    /// text</b>, along with chair state and transcripts.
    ///
    /// It goes in the tracked <c>.gitignore</c> rather than in <c>.git/info/exclude</c>, and the
    /// difference matters here more than anywhere else: "this must never be published" has to hold
    /// for every clone and every push, not only for the machine that happened to create the file.
    /// That is precisely the authorisation the operator gave — <i>"imagina se por ventura no
    /// processo ele cria um arquivo que não deve ser de conhecimento público e precisa pushar"</i>.
    ///
    /// Done at construction because construction is the moment SISYPHOS starts working in a folder,
    /// and there is no later moment that is still early enough.
    /// </remarks>
    private string? ProtectTheStateRoot()
    {
        var result = RepoIgnore.MustNotBePublished(
            Paths.RepositoryRoot,
            "/" + Path.GetFileName(Paths.StateRoot) + "/",
            "SISYPHOS's own state: the bridge token in clear text, chair state, and transcripts");

        return result.Where is IgnoredIn.GitIgnore ? result.Said : null;
    }

    /// <summary>Raised after a turn closes, outside the lock.</summary>
    /// <remarks>
    /// Outside on purpose: a handler writes the turn to disk, wakes the supervisor, or runs the
    /// gate, and any of those inside the lock would stall the other chair for as long as it takes.
    /// The turn is already closed by the time the handler sees it, so nothing it does can change
    /// what is being announced.
    /// </remarks>
    public event Action<Turn>? TurnClosed;

    /// <summary>Raised after a chair finishes rotating, outside the lock, for the same reason.</summary>
    public event Action<Session>? SessionSeated;

    public SisyphosPaths Paths { get; }

    public Chair Supervisor => _supervisor;

    public Chair Worker => _worker;

    /// <summary>The cycle in progress. A cycle is a worker turn and the supervisor turn judging it.</summary>
    public int CurrentCycle
    {
        get
        {
            lock (_gate)
            {
                return _cycle;
            }
        }
    }

    /// <summary>The rotation in flight, or null. Never more than one across both chairs.</summary>
    public Rotation? RotationInFlight
    {
        get
        {
            lock (_gate)
            {
                return _rotation;
            }
        }
    }

    /// <summary>Every turn that has closed, oldest first.</summary>
    public IReadOnlyList<Turn> ClosedTurns
    {
        get
        {
            lock (_gate)
            {
                return [.. _closed];
            }
        }
    }

    public Chair ChairFor(ChairKind kind) => kind is ChairKind.Supervisor ? _supervisor : _worker;

    /// <summary>
    /// Seats the first session of a chair.
    /// </summary>
    /// <remarks>
    /// Only the first. Every session after it arrives through <see cref="CompleteRotation"/>,
    /// which is what guarantees the predecessor was retired and its note collected. A second way
    /// in would be a way to replace a live session without a handoff.
    /// </remarks>
    public Session Seat(ChairKind kind)
    {
        Session seated;

        lock (_gate)
        {
            var chair = ChairFor(kind);
            if (chair.Current is not null)
            {
                throw new InvalidOperationException(
                    $"The {kind} chair already holds session '{chair.Current.Id}'. A chair takes a " +
                    "new session only through a rotation.");
            }

            seated = NewSession(chair);
            chair.Current = seated;
        }

        SessionSeated?.Invoke(seated);
        return seated;
    }

    /// <summary>
    /// Puts the chair's last recorded session back in its seat, for a process that did not open it.
    /// </summary>
    /// <remarks>
    /// Not a second <see cref="Seat"/>: nothing new is created, no ordinal is consumed, and no
    /// <see cref="SessionSeated"/> is announced, because nobody sat down — this is recovering a
    /// name that was written to disk by whoever did. It is what lets `sisyphos close` in a fresh
    /// process know which window belongs to the worker.
    /// </remarks>
    /// <returns>The session now in the seat, or null when the chair has no memory to resume.</returns>
    public Session? Resume(ChairKind kind)
    {
        lock (_gate)
        {
            var chair = ChairFor(kind);
            if (chair.Current is { } live)
            {
                return live;
            }

            chair.Current = _memory?.Last(kind);

            // ⚠️ The move comes back with the seat, and into _turns as well as onto the chair — a
            // restored turn that the host cannot find by id is a turn nobody can ever close.
            if (chair.Current is not null && _memory?.OpenTurnFor(kind) is { } open)
            {
                _turns[open.Id] = open;
                chair.OpenTurn = open;
            }

            return chair.Current;
        }
    }

    /// <summary>Records the window a chair is on screen as.</summary>
    /// <remarks>
    /// Under the same lock as everything else, because "which window is the worker" is read by the
    /// courier while the launcher is writing it — the ordinary case the moment a chair rotates.
    /// </remarks>
    public void AttachWindow(ChairKind kind, ChairWindow window)
    {
        lock (_gate)
        {
            ChairFor(kind).Window = window;
        }
    }

    /// <summary>Records which model a chair was asked to run.</summary>
    public void SetModel(ChairKind kind, string model)
    {
        lock (_gate)
        {
            ChairFor(kind).Model = model;
        }
    }

    /// <summary>Records which effort a chair was asked to run at.</summary>
    public void SetEffort(ChairKind kind, string effort)
    {
        lock (_gate)
        {
            ChairFor(kind).Effort = effort;
        }
    }

    /// <summary>Forgets a chair's window. The seat stays; only the screen changed.</summary>
    public void DetachWindow(ChairKind kind)
    {
        lock (_gate)
        {
            ChairFor(kind).Window = null;
        }
    }

    /// <summary>Opens a chair's move in the current cycle.</summary>
    public Turn OpenTurn(ChairKind kind, string? atCommit = null)
    {
        lock (_gate)
        {
            var chair = ChairFor(kind);
            var session = chair.Current ?? throw new InvalidOperationException(
                $"The {kind} chair is empty. Nothing can take a turn in it.");

            if (session.State is SessionState.HandingOff)
            {
                throw new InvalidOperationException(
                    $"Session '{session.Id}' is writing its handoff note. A session that is on its " +
                    "way out does not start work its successor would have to inherit halfway.");
            }

            if (chair.OpenTurn is { } open)
            {
                throw new InvalidOperationException(
                    $"The {kind} chair already has turn '{open.Id}' open. One move at a time.");
            }

            var turn = new Turn(
                $"t{++_turnsOpened:D4}-{Name(kind)}",
                kind,
                _cycle,
                session.Id,
                _clock.GetUtcNow(),
                atCommit);

            _turns[turn.Id] = turn;
            chair.OpenTurn = turn;
            _memory?.RecordOpenTurn(turn);
            _memory?.RecordProgress(new Progress(_turnsOpened, _cycle));
            return turn;
        }
    }

    /// <summary>
    /// Closes a turn with what the session said about it. Once, and never again.
    /// </summary>
    /// <remarks>
    /// ⚠️ This is the first of the two invariants, and the reason it is worth a guard rather than
    /// a convention: a turn has two plausible closers — the session running <c>sisyphos turn</c>,
    /// and the give-up detector deciding the session never will. They race by construction. A
    /// second close would either overwrite an honest envelope with an empty abandoned one, or
    /// hand the supervisor the same work twice and bill the operator for judging it.
    /// </remarks>
    /// <param name="turnId">The turn to close.</param>
    /// <param name="envelope">What the session claims, or what the detector salvaged.</param>
    public Turn CloseTurn(string turnId, TurnEnvelope envelope)
    {
        Turn turn;

        lock (_gate)
        {
            if (!_turns.TryGetValue(turnId, out var found))
            {
                throw new KeyNotFoundException($"No turn '{turnId}'.");
            }

            turn = found;

            if (turn.State is TurnState.Closed)
            {
                throw new InvalidOperationException(
                    $"Turn '{turn.Id}' closed at {turn.ClosedAt:O}, by " +
                    $"{turn.Envelope?.ClosedBy.ToString() ?? "nobody"}. A turn closes once.");
            }

            var chair = ChairFor(turn.Chair);

            turn.State = TurnState.Closed;
            turn.ClosedAt = _clock.GetUtcNow();
            turn.Envelope = envelope;

            // The session closing a turn is not always the one that opened it: a chair can rotate
            // mid-turn, and the successor inherits the open move along with the seat. Recording
            // both ends is what lets the journal say who actually did the work.
            turn.ClosedBySessionId = chair.Current?.Id ?? turn.SessionId;

            chair.OpenTurn = null;
            _memory?.ForgetOpenTurn(turn.Chair);
            _closed.Add(turn);

            // The cycle turns over on the supervisor's move, because the supervisor's move is what
            // ends it: the verdict and the next mission. Counting on the worker instead would put
            // the judgement of cycle N into cycle N+1 in every record that reads the number.
            if (turn.Chair is ChairKind.Supervisor)
            {
                _cycle++;
            }

            _memory?.RecordProgress(new Progress(_turnsOpened, _cycle));
        }

        TurnClosed?.Invoke(turn);
        return turn;
    }

    /// <summary>
    /// Starts a chair's handoff: the session stops taking new work and writes its note.
    /// </summary>
    /// <remarks>
    /// ⚠️ This is the second invariant. Rotating both chairs at once would erase, in the same
    /// instant, everything neither side had written down — the pair would come back with two
    /// sessions that have read notes and nobody who was there. So a rotation is refused while any
    /// rotation is in flight, including one in the other chair, and the message says which.
    ///
    /// An open turn does not block it. Hitting the ceiling mid-work is the ordinary case, and the
    /// successor inherits the open turn with the seat.
    /// </remarks>
    public Rotation BeginRotation(ChairKind kind, string reason)
    {
        lock (_gate)
        {
            if (_rotation is { } running)
            {
                throw new InvalidOperationException(
                    $"The {running.Chair} chair is already rotating ('{running.Id}'). One chair " +
                    "changes hands at a time, with the other one alive.");
            }

            var chair = ChairFor(kind);
            var session = chair.Current ?? throw new InvalidOperationException(
                $"The {kind} chair is empty. There is nothing to rotate out.");

            chair.Current = session with { State = SessionState.HandingOff };

            _rotation = new Rotation(
                $"r{++_rotationsBegun:D3}-{Name(kind)}",
                kind,
                session.Id,
                reason,
                _clock.GetUtcNow());

            return _rotation;
        }
    }

    /// <summary>Retires the outgoing session and seats its successor in the same chair.</summary>
    public Session CompleteRotation(string rotationId)
    {
        Session successor;

        lock (_gate)
        {
            var rotation = Running(rotationId);
            var chair = ChairFor(rotation.Chair);
            var retiring = chair.Current ?? throw new InvalidOperationException(
                $"The {rotation.Chair} chair lost its session mid-rotation.");

            chair.Retire(retiring, _clock.GetUtcNow());
            successor = NewSession(chair);
            chair.Current = successor;
            _rotation = null;
        }

        SessionSeated?.Invoke(successor);
        return successor;
    }

    /// <summary>
    /// Calls the rotation off and puts the session back to work.
    /// </summary>
    /// <remarks>
    /// Here because without it a chair that begins a rotation it cannot finish — a ceiling read
    /// that turns out to be wrong, a window that never opened — is stuck handing off forever,
    /// taking no turns and blocking the other chair from rotating too. The loop would go quiet
    /// with everything apparently fine, which is the failure this product is built to not have.
    /// </remarks>
    public Session CancelRotation(string rotationId)
    {
        lock (_gate)
        {
            var rotation = Running(rotationId);
            var chair = ChairFor(rotation.Chair);
            var session = chair.Current ?? throw new InvalidOperationException(
                $"The {rotation.Chair} chair lost its session mid-rotation.");

            chair.Current = session with { State = SessionState.Live };
            _rotation = null;
            return chair.Current;
        }
    }

    /// <summary>Reads one cycle back out of the turns that make it up.</summary>
    public Cycle CycleAt(int number)
    {
        lock (_gate)
        {
            var turns = _turns.Values.Where(t => t.CycleNumber == number).ToList();
            return new Cycle(
                number,
                turns.FirstOrDefault(t => t.Chair is ChairKind.Worker),
                turns.FirstOrDefault(t => t.Chair is ChairKind.Supervisor));
        }
    }

    private Rotation Running(string rotationId) =>
        _rotation is { } rotation && string.Equals(rotation.Id, rotationId, StringComparison.Ordinal)
            ? rotation
            : throw new InvalidOperationException(
                _rotation is null
                    ? $"No rotation is in flight, so '{rotationId}' cannot be finished."
                    : $"Rotation '{rotationId}' is not the one in flight ('{_rotation.Id}').");

    // Numbered off the retired list rather than off how many have sat here, because during a
    // rotation the outgoing session has been retired and is still the current one for another
    // line or two. Counting both would skip an ordinal, and the ordinal is what the window title
    // shows and what the launcher file is named after.
    //
    // ⚠️ And never below what the chair's memory has already handed out. Without that, a second
    // process — the CLI, an app restarted after a crash — starts counting at one and opens a
    // window with the same title as the live chair. Two windows with one name is the state the
    // courier cannot resolve, and its way of not resolving it is to deliver to the wrong one.
    private Session NewSession(Chair chair)
    {
        var ordinal = Math.Max(chair.Retired.Count, _memory?.LastOrdinal(chair.Kind) ?? 0) + 1;
        var session = new Session($"{Name(chair.Kind)}-{ordinal}", chair.Kind, ordinal, _clock.GetUtcNow());
        _memory?.Record(session);
        return session;
    }

    private static string Name(ChairKind kind) => kind is ChairKind.Supervisor ? "supervisor" : "worker";
}
