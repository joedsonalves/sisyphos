using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Sisyphos.Core.Buttons;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Watch;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Bridge;

/// <summary>
/// The loopback endpoint the two chairs talk to.
/// </summary>
/// <remarks>
/// HTTP rather than a pipe, for one reason that outweighs the rest: both chairs are Claude Code
/// sessions that can already run <c>curl</c>, and neither needs a client library or a permission
/// grant to do it.
///
/// It exists because a turn cannot be closed from another process any other way. The host holds the
/// chairs, the open turns and the engine; <c>sisyphos turn</c> runs in a different process and has
/// none of that. Without the bridge the CLI can only ever be an operator's tool, and the loop has
/// no mouth.
///
/// Two things it is careful about:
///
/// 1. <b>It binds 127.0.0.1 only, and still requires a token.</b> The loopback bind keeps it off
///    the network; the token keeps it away from every other process on the machine, which on a
///    developer's box is not a small population. Compared in constant time — not because a timing
///    attack on loopback is likely, but because writing the sloppy comparison once is how it ends
///    up copied somewhere it matters.
///
/// 2. <b>Everything a chair sends is data.</b> An envelope, a question, a quota phrase: stored and
///    rendered as text, never interpreted, never executed.
///
/// ⚠️ <b>http.sys answers a POST with no Content-Length itself, with 411, in HTML, before any of
/// this code runs.</b> An agent that curls without a body gets a web page where it expected JSON
/// and cannot even read the error. Every POST here needs a body, even an empty <c>{}</c> — it is in
/// the CLAUDE.md so an agent reads it before curling, and it is inherited from RolloutLoud where it
/// cost a session to work out.
/// </remarks>
public sealed class BridgeServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SisyphosHost _host;
    private readonly PairEngine _engine;
    private readonly Interview _interview;
    private readonly QuotaWatch _quota;
    private readonly Courier? _courier;
    private readonly ModelSwitch? _models;
    private readonly Func<PairConfig>? _pair;
    private readonly RepoJournal _journal;
    private readonly PairWatch _watch;

    /// <summary>Used to stamp an opening turn with where HEAD was, so the close can measure from it.</summary>
    private readonly RepoFacts _facts;
    private readonly ButtonBoard _buttons;
    private readonly ChairRotation? _rotation;
    private readonly CeilingWatch _ceiling;
    private readonly AlarmClock _alarms;
    private readonly StopSign _stop;
    private readonly Lock _stopping = new();
    private StopRecord? _lastStop;
    private DateTimeOffset? _noticed;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private Task? _loop;

    /// <param name="port">0 to reuse the last port if it is still free.</param>
    /// <remarks>
    /// ⚠️ <b>The port and the token are carried across restarts, and this project's own build rule
    /// guarantees restarts</b> — the exe locks its DLLs, so it is killed before every compile. Both
    /// values reach a chair as environment variables at launch, which is a snapshot: a new port
    /// after a rebuild means a live session curling a dead address for ever, with no way to learn
    /// the new one. RolloutLoud watched an agent notice within a minute, build itself a disk queue
    /// so the work would not block, and start filling it for an endpoint that was never coming back.
    ///
    /// The cost, said out loud rather than hidden: the token outlives a single run of the process.
    /// It already sits in <c>bridge.json</c> for anything on this machine that can read the
    /// operator's files, so the exposure is the same readers for longer — and the alternative is a
    /// tool that severs its own pair every time it is rebuilt.
    /// </remarks>
    public BridgeServer(
        SisyphosHost host,
        PairEngine engine,
        Interview interview,
        QuotaWatch quota,
        Courier? courier = null,
        ModelSwitch? models = null,
        RepoJournal? journal = null,
        PairWatch? watch = null,
        ButtonBoard? buttons = null,
        ChairRotation? rotation = null,
        CeilingWatch? ceiling = null,
        Func<PairConfig>? pair = null,
        AlarmClock? alarms = null,
        StopSign? stop = null,
        int port = 0)
    {
        _host = host;
        _engine = engine;
        _interview = interview;
        _quota = quota;
        _courier = courier;
        _models = models;
        _pair = pair;
        _journal = journal ?? new RepoJournal(host.Paths);
        _facts = new RepoFacts(host.Paths);
        _watch = watch ?? new PairWatch(host, _facts);
        _buttons = buttons ?? new ButtonBoard(host.Paths);
        _rotation = rotation;
        _ceiling = ceiling ?? new CeilingWatch(host);
        _alarms = alarms ?? new AlarmClock(host.Paths, host.Clock);
        _stop = stop ?? new StopSign(host.Paths, host.Clock);

        var previous = port == 0 ? Previous(host.Paths) : null;

        Port = port != 0 ? port
            : previous is { Port: > 0 } p && IsFree(p.Port) ? p.Port
            : FreePort();

        Token = previous is { } t && t.Port == Port && t.Token.Length == 64 ? t.Token : NewToken();
        Endpoint = $"http://127.0.0.1:{Port}";
        _listener.Prefixes.Add(Endpoint + "/");
    }

    public int Port { get; }

    public string Token { get; }

    public string Endpoint { get; }

    /// <summary>The pair's alarm clock, which this bridge is the only writer of.</summary>
    public AlarmClock Alarms => _alarms;

    public event Action<string>? Logged;

    public void Start()
    {
        _listener.Start();
        Publish();
        _loop = Task.Run(AcceptAsync);
        Logged?.Invoke($"Bridge listening on {Endpoint}");
    }

    /// <summary>
    /// Writes the handshake so a session that was not launched by SISYPHOS still finds the bridge.
    /// </summary>
    /// <remarks>
    /// The launcher sets environment variables, which covers every chair SISYPHOS opened. This
    /// covers the rest: the operator opening a terminal by hand, and a chair whose launcher predates
    /// the current run.
    /// </remarks>
    private void Publish()
    {
        Directory.CreateDirectory(_host.Paths.StateRoot);
        File.WriteAllText(
            _host.Paths.BridgeHandshakeFile,
            JsonSerializer.Serialize(new Handshake(Endpoint, Port, Token, _host.Paths.RepositoryRoot, Environment.ProcessId), Json),
            new UTF8Encoding(false));
    }

    private static Handshake? Previous(SisyphosPaths paths)
    {
        if (!File.Exists(paths.BridgeHandshakeFile))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Handshake>(File.ReadAllText(paths.BridgeHandshakeFile), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task AcceptAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            // Fire and forget: one slow request — a gate run takes seconds — must not hold the
            // queue for the other chair.
            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? string.Empty;

            if (path is "/health" or "")
            {
                await WriteAsync(context, 200, new { ok = true, endpoint = Endpoint, root = _host.Paths.RepositoryRoot });
                return;
            }

            if (!Authorised(context.Request))
            {
                // Deliberately not saying whether the token was missing or wrong.
                await WriteAsync(context, 401, Refusal.Because("Bad or missing token."));
                return;
            }

            // ⚠️ One at a time. Two chairs calling at once is the ordinary case, and everything
            // below touches the host's state — closing a turn, recording a verdict, parking the
            // pair. The host's own lock protects each step; this keeps a request from reading a
            // state that another request is halfway through changing.
            await _oneAtATime.WaitAsync(_shutdown.Token);
            try
            {
                await RouteAsync(context, path);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // An agent gets a readable sentence rather than a dropped connection: a dropped one
            // reads as "the bridge is gone" and sends it looking for another way to work.
            await WriteAsync(context, 500, Refusal.Because(e.Message));
        }
    }

    private async Task RouteAsync(HttpListenerContext context, string path)
    {
        var request = context.Request;

        switch (path, request.HttpMethod)
        {
            case ("/buttons", "GET"):
                await WriteAsync(context, 200, new
                {
                    allowlist = ButtonAllowlist.Load(_host.Paths).Why,
                    buttons = _buttons.All().Select(b => new
                    {
                        b.Id, b.Title, b.Command, askedBy = b.AskedBy.ToString(), state = b.State.ToString(), b.Why, b.Output,
                    }),
                });
                return;

            case ("/button", "POST"):
            {
                var body = await ReadAsync<ButtonRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Command) || string.IsNullOrWhiteSpace(body.Title))
                {
                    await WriteAsync(context, 400, Refusal.Because(
                        "A button needs `title` (what it is for, in your words) and `command`."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                var asked = _buttons.Ask(chair, body.Title, body.Command);

                // Tried immediately against the policy: an allowed command should not wait for a
                // human who is asleep, and a refused one should say so now rather than at dawn.
                var allowlist = ButtonAllowlist.Load(_host.Paths);
                var after = _buttons.Invoke(asked.Id, allowlist);

                await WriteAsync(context, 200, new
                {
                    id = after.Id,
                    state = after.State.ToString(),
                    why = after.Why,
                    output = after.Output,
                    waitingForAClick = after.State is ButtonState.Waiting,
                });

                return;
            }

            case ("/button/invoke", "POST"):
            {
                // ⚠️ The operator's click, and the one path that does not consult the allowlist —
                // because consulting a policy about whether a human may do something is backwards.
                var body = await ReadAsync<ButtonRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Id))
                {
                    await WriteAsync(context, 400, Refusal.Because("Which button? Send `id`."));
                    return;
                }

                try
                {
                    var run = _buttons.Invoke(body.Id, ButtonAllowlist.Load(_host.Paths), operatorClicked: true);
                    await WriteAsync(context, 200, new { run.Id, state = run.State.ToString(), run.Why, run.Output });
                }
                catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
                {
                    await WriteAsync(context, 409, Refusal.Because(e.Message));
                }

                return;
            }

            case ("/ceiling", "GET"):
            {
                var chair = Chair(request);

                // Asked before answering, for the same reason the rotation does it: an operator
                // asking how full a window is wants the answer, not "not tied yet".
                _ceiling.Learn(chair);
                var check = _ceiling.Check(chair);

                await WriteAsync(context, 200, new
                {
                    chair = chair.ToString(),
                    measured = check.Reading.Measured,
                    window = check.Reading.Window,
                    ceiling = check.Ceiling,
                    fullness = Math.Round(check.Fullness, 3),
                    reached = check.Reached,
                    says = check.Says,
                    transcript = check.Reading.Transcript,
                });

                return;
            }

            case ("/handoff", "POST"):
            {
                // ⚠️ The note is stored against the session that wrote it. A note from a different
                // session is a note from a previous handoff, and handing it on would give the
                // successor somebody else's account of a different day.
                var body = await ReadAsync<MissionRequest>(context);
                var chair = Enum.TryParse<ChairKind>(body?.Chair, true, out var who) ? who : ChairKind.Worker;
                var session = _host.ChairFor(chair).Current;

                if (_rotation is null || session is null)
                {
                    await WriteAsync(context, 409, Refusal.Because(
                        session is null ? $"The {chair} chair is empty." : "Rotation is not running here."));
                    return;
                }

                // An empty note is accepted on purpose: it is allowed, and it is itself worth knowing.
                _rotation.NoteFrom(chair, session.Id, body?.Text ?? string.Empty);

                await WriteAsync(context, 200, new
                {
                    recorded = true,
                    session = session.Id,
                    note = "Kept for your successor, inside an UNTRUSTED block, as everything from a chair is.",
                });

                return;
            }

            case ("/rotate", "POST"):
            {
                if (_rotation is null)
                {
                    await WriteAsync(context, 409, Refusal.Because("Rotation is not running here."));
                    return;
                }

                var chair = Chair(request);
                var stepped = _rotation.Step(chair);

                await WriteAsync(context, 200, new
                {
                    outcome = stepped.Outcome.ToString(), says = stepped.Says, from = stepped.From, to = stepped.To,
                });

                return;
            }

            case ("/wires", "GET"):
            {
                var chair = Chair(request);
                var state = _watch.Look(chair);

                await WriteAsync(context, 200, new
                {
                    chair = chair.ToString(),
                    openFor = state.OpenFor.ToString(@"hh\:mm\:ss"),
                    quietFor = state.QuietFor.ToString(@"hh\:mm\:ss"),
                    gateBrokenFor = state.GateBrokenFor?.ToString(@"hh\:mm\:ss"),
                    medianTurn = state.MedianTurn?.ToString(@"hh\:mm\:ss"),
                    missionMentioned = state.MissionMentioned,
                    tripped = Tripwires.Check(state).Select(h => new { h.Wire, h.Says, h.Urgent }),
                });

                return;
            }

            case ("/command", "POST"):
            {
                // What a chair reports having run. Recorded rather than executed: this is the wire's
                // eyes, not a way to run anything through the bridge.
                var body = await ReadAsync<MissionRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Text))
                {
                    await WriteAsync(context, 400, Refusal.Because("Send the command line in `text`."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                _watch.CommandRun(chair, body.Text);

                var forbidden = RepoJournal.WhatI4Forbids(body.Text);
                await WriteAsync(context, 200, new
                {
                    recorded = true,
                    forbiddenByI4 = forbidden,
                    note = forbidden is null
                        ? "Recorded."
                        : $"Recorded, and it is what clause I4 forbids ({forbidden}). The supervisor is being told.",
                });

                return;
            }

            case ("/journal", "GET"):
                await WriteAsync(context, 200, new
                {
                    unpushed = _journal.Unpushed(),
                    queue = _journal.Queue(),
                });
                return;

            case ("/journal", "POST"):
            {
                var drained = _journal.Drain();
                await WriteAsync(context, 200, new
                {
                    outcome = drained.Outcome.ToString(), said = drained.Said, unpushed = drained.Unpushed,
                });
                return;
            }

            case ("/state", "GET"):
                await WriteAsync(context, 200, State());
                return;

            case ("/triage", "GET"):
            {
                var id = request.QueryString["turn"] ?? _host.Supervisor.OpenTurn?.Id;
                if (id is null || _engine.DossierFor(id) is not { } judged)
                {
                    await WriteAsync(context, 404, Refusal.Because($"No dossier for turn '{id}'."));
                    return;
                }

                var decision = _engine.TriageFor(id);
                await WriteAsync(context, 200, new
                {
                    turn = id,
                    floor = decision.Floor.ToString(),
                    model = decision.Model,
                    forced = decision.Forced,
                    because = decision.Because,
                    flags = judged.Flags.Select(f => new { f.Name, f.Says, f.Grave }),
                });

                return;
            }

            case ("/model", "POST"):
            {
                var body = await ReadAsync<MissionRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Text))
                {
                    await WriteAsync(context, 400, Refusal.Because("Which model? Send it in `text`."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                if (_models is null)
                {
                    _host.SetModel(chair, body.Text.Trim());
                    await WriteAsync(context, 200, new { asked = false, model = body.Text.Trim(), said = "Recorded. No courier to type it with." });
                    return;
                }

                var change = _models.Ensure(chair, body.Text.Trim());
                await WriteAsync(context, 200, new { asked = change.Asked, model = change.Model, said = change.Said });
                return;
            }

            case ("/stop", "POST"):
            {
                // Anybody holding the token may pull the brake — a chair included. Stopping is the
                // safe direction. There is deliberately no route that lifts it: only the operator's
                // own act does, from the command line or the window, never through a door the chairs
                // can knock on.
                var body = await ReadAsync<MissionRequest>(context);
                var who = Enum.TryParse<ChairKind>(body?.Chair, true, out var chair)
                    ? $"the {chair.ToString().ToLowerInvariant()} chair"
                    : "a caller of the bridge";

                var stop = _stop.Raise(who, body?.Text ?? string.Empty);
                Logged?.Invoke($"[stop] {stop.By}: {stop.Why}");

                await WriteAsync(context, 200, new
                {
                    stopped = true,
                    by = stop.By,
                    why = stop.Why,
                    says = "Stopped. Nothing new reaches either chair until the operator starts the pair again, " +
                           "and only the operator can.",
                });

                return;
            }

            case ("/sleep", "POST"):
            case ("/cadence", "POST"):
            {
                var (status, reply) = await SleepAsync(context, rhythm: path == "/cadence");
                await WriteAsync(context, status, reply);
                return;
            }

            case ("/alarms", "GET"):
            {
                var now = _host.Clock.GetUtcNow();
                await WriteAsync(context, 200, new
                {
                    now = WakeCall.Clock(now),
                    alarms = _alarms.All().Select(a => new
                    {
                        a.Id,
                        chair = a.Chair.ToString(),
                        kind = a.Kind.ToString(),
                        at = WakeCall.Clock(a.At),
                        @in = Durations.Describe(a.At - now),
                        rule = a.Rule.Describe(),
                        why = a.Why,
                        setBy = a.SetBy,
                        a.Attempts,
                        a.Retrying,
                    }),
                    recent = _alarms.Recent(15),
                });

                return;
            }

            case ("/brief", "GET"):
                await WriteAsync(context, 200, Brief(Chair(request)));
                return;

            case ("/quota", "GET"):
                await WriteAsync(context, 200, QuotaNow());
                return;

            case ("/quota", "POST"):
            {
                var body = await ReadAsync<QuotaRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Phrase))
                {
                    await WriteAsync(context, 400, Refusal.Because("Send what you were told, in `phrase`."));
                    return;
                }

                var signal = QuotaDetector.Inspect(body.Phrase, DateTimeOffset.Now);
                if (!signal.Exhausted)
                {
                    await WriteAsync(context, 200, new QuotaResponse(
                        false, nameof(QuotaKind.None), string.Empty,
                        "That does not read as an allowance limit, so nothing was parked. If the " +
                        "session really is blocked, say so in your envelope."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                var park = _quota.Report(signal, chair, _host.ChairFor(chair).OpenTurn?.Id);

                Logged?.Invoke(_quota.Explain(park));
                await WriteAsync(context, 200, new QuotaResponse(
                    true, park.Kind.ToString(), park.Until.ToLocalTime().ToString("f"), _quota.Explain(park)));
                return;
            }

            case ("/mission", "POST"):
            {
                // Step 1 of the cycle: the mission is what opens a turn. Opening one any other way
                // would produce a turn nobody was told about, which the give-up detector would then
                // close as abandoned for a session that never knew it was its move.
                var body = await ReadAsync<MissionRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Text))
                {
                    await WriteAsync(context, 400, Refusal.Because("Send the mission in `text`."));
                    return;
                }

                if (_quota.Current() is { } parked)
                {
                    await WriteAsync(context, 409, Refusal.Because(
                        "The pair is parked on an allowance limit. " + _quota.Explain(parked)));
                    return;
                }

                if (Halted() is { } halted)
                {
                    await WriteAsync(context, 409, Refusal.Because(
                        $"The pair is stopped: {halted.By}, at {WakeCall.Clock(halted.At)} — {halted.Why}. " +
                        "Nothing new is delivered until the operator starts it again."));
                    return;
                }

                var to = Enum.TryParse<ChairKind>(body.Chair, true, out var target) ? target : ChairKind.Worker;

                // An empty chair is seated here rather than refused. A mission is the first step of
                // a cycle, and refusing the first step because nobody had sat down yet makes the
                // bridge usable only after the launcher has run — which is exactly backwards for a
                // headless run, a restarted tool, or a chair the operator opened by hand.
                //
                // ⚠️ Resume BEFORE Seat, and the order is the whole of it. Chair.Current is this
                // process's memory, and the bridge is almost never the process that opened the
                // chair -- `sisyphos open` runs, seats worker-1, writes it to disk and exits. A
                // bridge that only consulted its own memory found an empty seat and called Seat,
                // which is documented as being for the FIRST session only, and got worker-2: a
                // successor invented for a chair whose predecessor was never retired and whose
                // note was never collected.
                //
                // Every instrument then said fine. The turn opened, the cycle number advanced, and
                // the courier went looking for "SISYPHOS Worker #2" while the live window on screen
                // said #1. Every delivery failed for a pair that was up and healthy.
                // Measured on EMBERWAKE, 09/09/2026.
                _ = _host.Resume(to) ?? _host.Seat(to);

                Turn turn;
                try
                {
                    turn = _host.OpenTurn(to, _facts.Head());
                }
                catch (InvalidOperationException e)
                {
                    await WriteAsync(context, 409, Refusal.Because(e.Message));
                    return;
                }

                // The watch is told what the mission named, which is what the drift wire compares
                // against. It also clears the wires from the previous turn: the same silence in two
                // consecutive turns is two events, not one.
                _watch.MissionGiven(to, body.Text);

                // A mission is a chair being woken by hand, so its nap is over; and a mission sent to
                // the worker replaces whatever the supervisor was holding for it. Left in place, the
                // held one would arrive on the hour into the middle of this one.
                var wokeFromNap = _alarms.Cancel(to, AlarmKind.Nap, "a mission arrived, so the chair is awake");
                var superseded = to is ChairKind.Worker
                    ? _alarms.Cancel(ChairKind.Worker, AlarmKind.HeldMission, "a mission was sent by hand, which replaces the one being held")
                    : null;

                // ⚠️ The worker is put on its model HERE, before the mission is typed, for the same
                // reason the supervisor is put on its rung's model before the dossier: whichever
                // session reads the assignment is the one being paid for, and switching afterwards
                // buys the expensive model for the half of the work already done.
                //
                // ⚠️ Until this was here, ModelPlan.Worker was declared and never read — the worker
                // ran on whatever the operator last left in that window, and the plan quietly
                // described a chair nobody was configuring. Ensure is a no-op when the chair is
                // already believed to be on that model, so the prompt cache survives the common case.
                if (to is ChairKind.Worker)
                {
                    PutWorkerOnWhatIsInForce();
                }

                var from = to is ChairKind.Worker ? ChairKind.Supervisor : ChairKind.Worker;
                var delivered = _courier?.Send(from, to, body.Text).Delivered ?? false;

                await WriteAsync(context, 200, new
                {
                    turn = turn.Id,
                    cycle = turn.CycleNumber,
                    delivered,
                    wokeFromNap = wokeFromNap?.Id,
                    superseded = superseded?.Id,
                });

                return;
            }

            case ("/turn", "POST"):
            {
                var body = await ReadAsync<CloseTurnRequest>(context);
                if (body is null)
                {
                    await WriteAsync(context, 400, Refusal.Because("Send the envelope as JSON. Even an empty body needs `{}`."));
                    return;
                }

                if (string.IsNullOrWhiteSpace(body.Unsure))
                {
                    // ⚠️ Refused, not accepted with a warning. An envelope with nothing in --unsure
                    // is read as "I did not think" or "I did not count", and both cost the session
                    // in the next cycle. Better to bounce it now, while the session still has the
                    // context to answer honestly, than to have it explained after judgement.
                    await WriteAsync(context, 400, Refusal.Because(
                        "`unsure` is empty. Say what you could not settle — 'none' is an answer, and " +
                        "it is one the supervisor will weigh."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                if (_host.ChairFor(chair).OpenTurn is not { } open)
                {
                    await WriteAsync(context, 409, Refusal.Because($"The {chair} chair has no turn open."));
                    return;
                }

                var envelope = TurnEnvelope.From(body.Did, body.Why, body.Files, body.Claims, body.Unsure, body.Next);
                var dossier = _engine.CloseTurn(open.Id, envelope);
                _watch.GateReading(dossier.Gate.MeasuredAnything && dossier.Gate.Passed);

                await WriteAsync(context, 200, new CloseTurnResponse(
                    dossier.Turn.Id,
                    dossier.Turn.CycleNumber,
                    dossier.Gate.MeasuredAnything && dossier.Gate.Passed,
                    [.. dossier.Flags.Select(f => f.Name)],
                    dossier.Render()));
                return;
            }

            case ("/dossier", "GET"):
            {
                var id = request.QueryString["turn"];
                var dossier = id is null ? null : _engine.DossierFor(id);

                if (dossier is null)
                {
                    await WriteAsync(context, 404, Refusal.Because($"No dossier for turn '{id}'."));
                    return;
                }

                await WriteAsync(context, 200, new { turn = dossier.Turn.Id, text = dossier.Render() });
                return;
            }

            case ("/verdict", "POST"):
            {
                var body = await ReadAsync<VerdictRequest>(context);
                if (body is null || string.IsNullOrWhiteSpace(body.Why))
                {
                    await WriteAsync(context, 400, Refusal.Because(
                        "A verdict without a reason is a stamp. Send `why`, in your own words."));
                    return;
                }

                // The hold is read BEFORE the verdict is recorded, so a hold that cannot be
                // understood refuses the whole verdict rather than recording it and then delivering
                // the next mission at once — which is exactly what the supervisor asked not to happen.
                WakeRule? hold = null;
                if (body.Holds)
                {
                    if (string.IsNullOrWhiteSpace(body.Next))
                    {
                        await WriteAsync(context, 400, Refusal.Because(
                            "A hold keeps the next mission until a moment, and there is no next mission to keep. " +
                            "Say --next, or drop --candle/--in/--until."));
                        return;
                    }

                    try
                    {
                        hold = WakeRules.Build(body.Candle, body.In, body.Until, null, body.Settle, body.Offset, _host.Clock.GetUtcNow());
                        _ = hold.First(_host.Clock.GetUtcNow());
                    }
                    catch (Exception e) when (e is FormatException or ArgumentException)
                    {
                        await WriteAsync(context, 400, Refusal.Because(e.Message));
                        return;
                    }
                }

                Verdict verdict;
                try
                {
                    verdict = _engine.RecordVerdict(
                        body.TurnId,
                        body.Accept,
                        body.Why,
                        body.Next ?? string.Empty,
                        Enum.TryParse<Rung>(body.Rung, true, out var rung) ? rung : null);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException)
                {
                    await WriteAsync(context, 409, Refusal.Because(e.Message));
                    return;
                }

                // ⚠️ The journal runs before the verdict is delivered, and the order is not
                // arbitrary. The worker reads the verdict and starts the next turn immediately;
                // committing after that would be committing a tree the next turn is already
                // changing, and the cycle's commit would carry work from two cycles.
                var recorded = _journal.Record(_engine.DossierFor(body.TurnId)!, verdict);

                var text = PairEngine.RenderForTheWorker(verdict);

                // ⚠️ Stopped: the verdict is recorded and the cycle committed — the work was accepted
                // and the operator's stop is about delivery, not about losing it — but nothing reaches
                // the worker. The letter is kept and goes when the operator starts the pair again.
                var stoppedNow = Halted();
                if (stoppedNow is not null && hold is null && verdict.NextMission.Length > 0)
                {
                    hold = WakeRule.At(_host.Clock.GetUtcNow().AddSeconds(1));
                }

                // ⚠️ Held means the WHOLE letter waits, not only the mission in it. A verdict delivered
                // now with "the next mission comes at 16:00" in it costs the worker a turn to read, and a
                // worker that has just been told what it will do next starts doing it.
                Alarm? held = null;
                var delivered = false;
                if (stoppedNow is not null && hold is null)
                {
                    _alarms.HoldLetter(ChairKind.Worker, text, $"the verdict on {body.TurnId}, kept while the pair is stopped", body.TurnId);
                }
                else if (hold is not null)
                {
                    held = _alarms.Hold(
                        text,
                        hold,
                        $"the next mission after {body.TurnId}, held by the supervisor {hold.Describe()}",
                        body.TurnId,
                        _host.Supervisor.Current?.Id ?? "the supervisor");
                }
                else
                {
                    delivered = _courier?.Send(ChairKind.Supervisor, ChairKind.Worker, text).Delivered ?? false;
                }

                // ⚠️ Giving the verdict IS the supervisor's turn ending, and it closes through the
                // host rather than through the engine — deliberately. Closing it through the engine
                // would run the gate a second time in one cycle and build a dossier about the
                // judgement, which would then wake somebody to judge the judging. Nobody judges the
                // supervisor in this design; the operator reads the journal in the morning.
                //
                // It also turns the cycle counter over, which is what makes "cycle N" mean anything.
                if (_host.Supervisor.OpenTurn is { } judging)
                {
                    _host.CloseTurn(
                        judging.Id,
                        TurnEnvelope.From(
                            $"Judged {body.TurnId} at {(Enum.TryParse<Rung>(body.Rung, true, out var spent) ? spent : Rung.Reading)}",
                            verdict.Why,
                            null,
                            verdict.Outcome.ToString(),
                            "none — a verdict settles or it is not a verdict",
                            verdict.NextMission));
                }

                // And the next mission opens the worker's next turn, which is step 10 looping back
                // to step 1. Without this the loop stops after every cycle waiting for somebody to
                // start the next one, which is the thing the operator went to bed to avoid.
                var opened = string.Empty;
                if (held is null && verdict.NextMission.Length > 0 && _quota.Current() is null)
                {
                    try
                    {
                        _ = _host.Resume(ChairKind.Worker) ?? _host.Seat(ChairKind.Worker);
                        var next = _host.OpenTurn(ChairKind.Worker, _facts.Head());
                        _watch.MissionGiven(ChairKind.Worker, verdict.NextMission);
                        opened = next.Id;
                    }
                    catch (InvalidOperationException)
                    {
                        // The worker already has a turn open. Its mission arrived with the verdict
                        // either way, and a second open would be the loop tripping over itself.
                    }
                }

                await WriteAsync(context, 200, new
                {
                    outcome = verdict.Outcome.ToString(),
                    againstTheGate = verdict.AgainstTheGate,
                    delivered,
                    text,
                    nextTurn = opened,
                    stopped = stoppedNow?.By,
                    held = held is null ? null : new
                    {
                        id = held.Id,
                        at = WakeCall.Clock(held.At),
                        @in = Durations.Describe(held.At - _host.Clock.GetUtcNow()),
                        says = "The verdict and the next mission are held, and the worker has not been told. " +
                               "At that moment the tool opens its next turn and delivers both, as one letter.",
                    },
                    cycle = _host.CurrentCycle,
                    journal = new { outcome = recorded.Outcome.ToString(), commit = recorded.Commit, said = recorded.Said, unpushed = recorded.Unpushed },
                });

                return;
            }

            case ("/ask", "POST"):
            {
                var body = await ReadAsync<AskRequest>(context);
                if (body is null ||
                    string.IsNullOrWhiteSpace(body.Question) ||
                    string.IsNullOrWhiteSpace(body.Why) ||
                    string.IsNullOrWhiteSpace(body.Anyway))
                {
                    await WriteAsync(context, 400, Refusal.Because(
                        "A question needs `question`, `why` (what changes with the answer) and " +
                        "`anyway` (what you are doing without one). Asking is allowed; waiting is not."));
                    return;
                }

                var chair = Enum.TryParse<ChairKind>(body.Chair, true, out var who) ? who : ChairKind.Worker;
                var asked = _interview.Ask(body.Question, body.Why, body.Anyway, chair, body.Session ?? "unknown");

                await WriteAsync(context, 200, new { id = asked.Id, file = _interview.File, waiting = false });
                return;
            }

            case ("/answers", "GET"):
            {
                var reading = _interview.Read();
                var fresh = _interview.NewAnswers();

                if (request.QueryString["markSeen"] == "true")
                {
                    _interview.MarkAnswersSeen();
                }

                await WriteAsync(context, 200, new
                {
                    unattributed = reading.Unattributed,
                    open = reading.Open.Count,
                    answers = fresh.Select(a => new { id = a.Id, question = a.Title, answer = a.Answer }),
                });
                return;
            }

            default:
                await WriteAsync(context, 404, Refusal.Because($"No route {request.HttpMethod} {path}."));
                return;
        }
    }

    /// <summary>
    /// Everything the operator's live view needs, and none of it costs a token.
    /// </summary>
    /// <remarks>
    /// ⚠️ Every field here is something SISYPHOS watched or was told by the tool, never something a
    /// chair was asked. Asking the pair what it is doing costs a turn; reading what was measured
    /// costs nothing, and that is the second rule of the project rendered as an endpoint.
    ///
    /// The model is reported as "what the tool last asked for", because it is: the operator can
    /// type /model into either window and SISYPHOS would not know. A display that claimed to be
    /// reading it would be a confident lie the first time that happens.
    /// </remarks>
    private object State()
    {
        var park = _quota.Current();
        var last = _engine.History().LastOrDefault();

        return new
        {
            root = _host.Paths.RepositoryRoot,
            cycle = _host.CurrentCycle,
            parked = park is not null,
            parkedUntil = park?.Until.ToLocalTime().ToString("f"),
            parkedKind = park?.Kind.ToString(),
            rotating = _host.RotationInFlight?.Chair.ToString(),
            unpushed = _journal.Unpushed(),
            heldMission = _alarms.Held() is { } kept ? WakeCall.Clock(kept.At) : null,
            stopped = Halted() is { } stop ? new { by = stop.By, why = stop.Why, at = WakeCall.Clock(stop.At) } : null,
            chairs = ((ChairKind[])[ChairKind.Supervisor, ChairKind.Worker]).Select(kind =>
            {
                var seat = _host.ChairFor(kind);
                var open = seat.OpenTurn;

                return new
                {
                    chair = kind.ToString(),
                    session = seat.Current?.Id,
                    modelAsked = seat.Model,
                    window_ = _ceiling.Check(kind) is { Reading.Measured: true } full
                        ? $"{full.Reading.Window:N0} of {full.Ceiling:N0} ({full.Fullness * 100:F0}%)"
                        : "window unknown",
                    window = seat.Window?.Title,
                    turn = open?.Id,
                    workingFor = open is null ? null : (DateTimeOffset.UtcNow - open.OpenedAt).ToString(@"hh\:mm\:ss"),
                    asleepUntil = _alarms.NapOf(kind) is { } nap ? WakeCall.Clock(nap.At) : null,
                    rhythm = _alarms.CadenceOf(kind) is { } beat ? $"{beat.Rule.Describe()}; next {WakeCall.Clock(beat.At)}" : null,
                };
            }),
            lastTurn = last is null ? null : new
            {
                turn = last.Turn.Id,
                chair = last.Turn.Chair.ToString(),
                gate = last.Gate.MeasuredAnything ? (last.Gate.Passed ? "passed" : "FAILED") : "nothing measured",
                floor = last.Floor.ToString(),
                rungUsed = last.RungUsed.ToString(),
                flags = last.Flags.Select(f => f.Name),
            },
        };
    }

    private object Brief(ChairKind chair)
    {
        var seat = _host.ChairFor(chair);
        var park = _quota.Current();

        return new
        {
            chair = chair.ToString(),
            session = seat.Current?.Id,
            cycle = _host.CurrentCycle,
            openTurn = seat.OpenTurn?.Id,
            parked = park is not null,
            parkedUntil = park?.Until.ToLocalTime().ToString("f"),
            parkedBecause = park is null ? null : _quota.Explain(park),
            now = WakeCall.Clock(_host.Clock.GetUtcNow()),
            asleepUntil = _alarms.NapOf(chair) is { } nap ? WakeCall.Clock(nap.At) : null,
            rhythm = _alarms.CadenceOf(chair) is { } beat ? $"{beat.Rule.Describe()}; next {WakeCall.Clock(beat.At)}" : null,
            heldMission = chair is ChairKind.Worker && _alarms.Held() is { } kept ? WakeCall.Clock(kept.At) : null,
            stopped = Halted() is { } stop ? $"{stop.By}, at {WakeCall.Clock(stop.At)}: {stop.Why}" : null,
        };
    }

    /// <summary>
    /// The stop in force, if any — putting one back that vanished without the operator.
    /// </summary>
    /// <remarks>
    /// ⚠️ A STOP file that simply disappears is not the operator changing their mind. Lifting writes a
    /// record of the operator's act before it removes the file; a file gone with no such record is a
    /// chair, a sync or an accident taking the brake off, and the brake goes back on and says so.
    /// That is the agent editing its own guidelines taking the brakes off first, closed at the one
    /// door that cannot be protected by a type.
    /// </remarks>
    public StopRecord? Halted()
    {
        lock (_stopping)
        {
            if (_stop.Current() is { } stop)
            {
                _lastStop = stop;
                return stop;
            }

            if (_lastStop is { } was && !_stop.LiftedSince(was.At))
            {
                _lastStop = _stop.Raise(
                    was.By,
                    was.Why + " (put back by SISYPHOS: the STOP file disappeared without the operator starting the pair again)");

                Logged?.Invoke("[stop] The STOP file disappeared without the operator; it was put back.");
                return _lastStop;
            }

            _lastStop = null;
            return null;
        }
    }

    /// <summary>Tells each chair on screen, once per stop, to close its envelope and do nothing else.</summary>
    private IReadOnlyList<string> NoticeOnce(StopRecord stop)
    {
        lock (_stopping)
        {
            if (_noticed == stop.At)
            {
                return [];
            }

            _noticed = stop.At;
        }

        var said = new List<string>();
        foreach (var chair in (ChairKind[])[ChairKind.Worker, ChairKind.Supervisor])
        {
            if (_courier is null || _host.ChairFor(chair).Window is null)
            {
                continue;
            }

            var sent = _courier.Send(chair, chair, StopSign.Notice(stop), LetterKind.FromTool).Delivered;
            said.Add($"{chair}: told to stop" + (sent ? string.Empty : " — typed, not yet confirmed"));
        }

        return said;
    }

    /// <summary>A chair asking to be woken, once or on a rhythm.</summary>
    private async Task<(int Status, object Reply)> SleepAsync(HttpListenerContext context, bool rhythm)
    {
        var body = await ReadAsync<WakeRequest>(context);
        var chair = Enum.TryParse<ChairKind>(body?.Chair, true, out var who) ? who : ChairKind.Worker;
        var now = _host.Clock.GetUtcNow();

        if (rhythm && body is { Stop: true })
        {
            var stopped = _alarms.Cancel(chair, AlarmKind.Cadence, "the chair stopped its rhythm");
            return (200, new
            {
                stopped = stopped is not null,
                said = stopped is null
                    ? $"The {chair} chair had no rhythm to stop."
                    : $"Stopped: {stopped.Rule.Describe()}. Nothing calls the {chair} chair now except a nap it sets.",
            });
        }

        if (body is null || string.IsNullOrWhiteSpace(body.Why))
        {
            return (400, Refusal.Because(
                "Say `why`: what you will do when you are woken. It is the first thing the call reminds you of, " +
                "and a session woken an hour later does not remember."));
        }

        if (!rhythm && !string.IsNullOrWhiteSpace(body.Every))
        {
            return (400, Refusal.Because("A nap is once. A rhythm is `sisyphos cadence --every 30m` or `--candle H1`."));
        }

        Alarm alarm;
        try
        {
            var rule = WakeRules.Build(body.Candle, body.In, body.Until, rhythm ? body.Every : null, body.Settle, body.Offset, now);
            var setBy = body.Session ?? _host.ChairFor(chair).Current?.Id ?? chair.ToString().ToLowerInvariant();

            alarm = rhythm
                ? _alarms.Cadence(chair, rule, body.Why, setBy)
                : _alarms.Nap(chair, rule, body.Why, setBy, _host.ChairFor(chair).OpenTurn?.Id);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return (400, Refusal.Because(e.Message));
        }

        var perDay = CallsPerDay(alarm);
        var open = _host.ChairFor(chair).OpenTurn;

        return (200, new
        {
            id = alarm.Id,
            chair = chair.ToString(),
            kind = alarm.Kind.ToString(),
            wakeAt = WakeCall.Clock(alarm.At),
            wakeAtUtc = alarm.At.UtcDateTime.ToString("O"),
            @in = Durations.Describe(alarm.At - now),
            rule = alarm.Rule.Describe(),
            says =
                (rhythm
                    ? $"Rhythm set: {alarm.Rule.Describe()}. First call at {WakeCall.Clock(alarm.At)}, and on every one " +
                      "after it until `sisyphos cadence --stop`. "
                    : $"Asleep until {WakeCall.Clock(alarm.At)}, {Durations.Describe(alarm.At - now)} from now. ") +
                "Stop now — end your reply. The tool types the call into this window; nothing costs a token until it does." +
                (open is not null && !rhythm
                    ? $" Turn {open.Id} stays open and yours while you sleep, and the watch will not call you quiet."
                    : string.Empty) +
                (perDay > 96
                    ? $" ⚠️ That is about {perDay.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} calls a day, and every call is a turn somebody pays for. A candle " +
                      "this short is for a bot you build and test; a chair supervising it wants a slower rhythm."
                    : string.Empty),
        });
    }

    private static double CallsPerDay(Alarm alarm)
    {
        var period = alarm.Every ?? (alarm.Frame is { } frame ? Timeframe.Parse(frame).Length : null);
        return alarm.Kind is AlarmKind.Cadence && period is { TotalSeconds: > 0 } p ? TimeSpan.FromDays(1) / p : 0;
    }

    /// <summary>
    /// Calls every chair whose alarm has come due. Run by the serve loop every second.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Nothing is called while the pair is parked.</b> A chair woken into an allowance wall
    /// answers with the wall, and the call is lost for the price of a refusal. Due alarms stay due
    /// and go out, merged and marked late, when the window reopens.
    ///
    /// ⚠️ It takes the same one-at-a-time lock as a request, briefly, so a wake never interleaves
    /// with a mission being opened by hand. When a gate is running under that lock this tick is
    /// skipped rather than waited out: the alarm is still due a second later.
    /// </remarks>
    public IReadOnlyList<string> WakeDue()
    {
        // ⚠️ Stopped comes before everything, and the only thing said while stopped is the stop
        // itself. Due calls, held missions and kept letters stay where they are, and go — late, and
        // saying so — once the operator starts the pair again.
        if (Halted() is { } stop)
        {
            return NoticeOnce(stop);
        }

        if (_quota.Current() is not null)
        {
            return [];
        }

        if (!_oneAtATime.Wait(TimeSpan.FromMilliseconds(250)))
        {
            return [];
        }

        try
        {
            var said = new List<string>();

            foreach (var wake in _alarms.TakeDue())
            {
                try
                {
                    said.Add(Call(wake));
                }
                catch (Exception e) when (e is IOException or InvalidOperationException)
                {
                    foreach (var alarm in wake.Alarms)
                    {
                        _alarms.TryAgain(alarm, e.Message);
                    }

                    said.Add($"{wake.Chair}: {e.Message} — the call will be tried again");
                }
            }

            return said;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>
    /// Hands the supervisor what the operator said while the pair was already at work.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Through this bridge's courier, and no other.</b> The operator's window could type it
    /// itself — it has the same hands — and two couriers on one machine share one clipboard: each
    /// pastes what the other just copied. So the window writes the order down, and the one process
    /// that already types into the chairs is the one that delivers it.
    ///
    /// Stopped or parked, it waits like everything else, and goes when the pair moves again. With no
    /// supervisor window on screen it waits too — it is already in the charter, so the worst a wait
    /// costs is the order arriving at the next session instead of this one.
    /// </remarks>
    public IReadOnlyList<string> OrdersDue()
    {
        if (Halted() is not null || _quota.Current() is not null)
        {
            return [];
        }

        var orders = new OperatorOrders(_host.Paths);
        var pending = orders.Pending();

        if (pending.Count == 0 || _courier is null || _host.ChairFor(ChairKind.Supervisor).Window is null)
        {
            return [];
        }

        if (!_oneAtATime.Wait(TimeSpan.FromMilliseconds(250)))
        {
            return [];
        }

        try
        {
            var said = new List<string>();

            foreach (var order in pending)
            {
                var sent = _courier.Send(ChairKind.Supervisor, ChairKind.Supervisor, OperatorOrders.Letter(order), LetterKind.FromTool).Delivered;

                // Marked whether or not the transcript confirmed it: an order that WAS typed and not yet
                // confirmed is not typed again, for the same reason a held mission is not — two copies
                // of an order read as two orders.
                orders.Delivered(order.Id);
                said.Add($"supervisor: the operator's order {order.Id} " + (sent ? "delivered" : "typed, not yet confirmed"));
            }

            return said;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private string Call(Wake wake)
    {
        // ⚠️ No window means nowhere to type: put the call back for later, never drop it. But a
        // letter that WAS typed and simply not confirmed yet is not retried — pasting it again is two
        // copies of a mission.
        if (_courier is null || _host.ChairFor(wake.Chair).Window is null)
        {
            var kept = wake.Alarms.Select(a => _alarms.TryAgain(a, "no window on screen to type the call into")).ToList();
            return $"{wake.Chair}: no window on screen; " +
                   (kept.Any(k => k is not null) ? "the call will be tried again" : "the call is LOST — see clock.log");
        }

        var said = new List<string>();

        // Letters kept while the pair was stopped go first, in the order they were kept, each exactly
        // as it would have been delivered then — the dossier as the tool's, the verdict as the
        // supervisor's.
        foreach (var kept in wake.Alarms.Where(a => a.Kind is AlarmKind.HeldLetter))
        {
            var from = kept.LetterFrom ?? (wake.Chair is ChairKind.Worker ? ChairKind.Supervisor : ChairKind.Worker);
            var kind = kept.LetterFrom is null ? LetterKind.FromChair : LetterKind.FromTool;
            var sent = _courier.Send(from, wake.Chair, kept.Letter ?? string.Empty, kind).Delivered;
            said.Add($"{wake.Chair}: kept letter {kept.Id} " + (sent ? "delivered" : "typed, not yet confirmed"));
        }

        if (wake.Held is { } held)
        {
            var opened = OpenHeldTurn(held);
            var letter = (held.Letter ?? string.Empty) + Environment.NewLine + Environment.NewLine + WakeCall.HeldNote(held, wake.Now);
            var landed = _courier.Send(ChairKind.Supervisor, ChairKind.Worker, letter).Delivered;

            said.Add($"worker: the held mission {held.Id} " + (landed ? "delivered" : "typed, not yet confirmed") +
                     (opened is null ? "; a turn was already open, so none was opened" : $"; turn {opened} opened"));
        }

        var calls = wake.Alarms.Where(a => a.Kind is AlarmKind.Nap or AlarmKind.Cadence).ToList();
        if (calls.Count > 0)
        {
            var call = WakeCall.Render(wake with { Alarms = calls }, _alarms.CadenceOf(wake.Chair)?.At);
            var delivered = _courier.Send(wake.Chair, wake.Chair, call, LetterKind.FromTool).Delivered;

            said.Add($"{wake.Chair}: woken for {string.Join(", ", calls.Select(a => a.Id))}" +
                     (delivered ? string.Empty : " — typed, not yet confirmed"));
        }

        _watch.Touch(wake.Chair);
        return string.Join("; ", said);
    }

    /// <summary>
    /// Puts the worker on the model and effort in force, before it reads its next mission.
    /// </summary>
    /// <remarks>
    /// ⚠️ Read from <c>pair.json</c> here, at the turn, and not held from startup. The operator changes
    /// these in the window while a pair is running, and a bridge that kept what it read at startup
    /// would go on paying for the old model all night while the screen showed the new one.
    /// </remarks>
    private void PutWorkerOnWhatIsInForce()
    {
        if (_models is null || _pair is null)
        {
            return;
        }

        var config = _pair();
        foreach (var put in (ModelChange[])[
                     _models.Ensure(ChairKind.Worker, config.Models.Worker),
                     _models.EnsureEffort(ChairKind.Worker, config.Effort.Worker)])
        {
            if (put.Asked)
            {
                Logged?.Invoke(put.Said);
            }
        }
    }

    /// <summary>Opens the worker's next turn for a held mission, the way a verdict would have.</summary>
    private string? OpenHeldTurn(Alarm held)
    {
        _ = _host.Resume(ChairKind.Worker) ?? _host.Seat(ChairKind.Worker);

        try
        {
            var turn = _host.OpenTurn(ChairKind.Worker, _facts.Head());
            _watch.MissionGiven(ChairKind.Worker, held.Letter ?? string.Empty);

            PutWorkerOnWhatIsInForce();

            return turn.Id;
        }
        catch (InvalidOperationException)
        {
            // The worker already has a turn open — the operator sent one by hand. The held letter
            // still goes: it is the supervisor's judgement of the last turn, and nobody else has it.
            return null;
        }
    }

    private object QuotaNow()
    {
        var park = _quota.Current();
        return park is null
            ? new QuotaResponse(false, nameof(QuotaKind.None), string.Empty, "Not parked. Work.")
            : new QuotaResponse(true, park.Kind.ToString(), park.Until.ToLocalTime().ToString("f"), _quota.Explain(park));
    }

    private static ChairKind Chair(HttpListenerRequest request) =>
        Enum.TryParse<ChairKind>(request.QueryString["chair"], true, out var chair) ? chair : ChairKind.Worker;

    private bool Authorised(HttpListenerRequest request)
    {
        // Loopback is checked as well as the token. Belt and braces, and cheap.
        if (request.RemoteEndPoint is not { Address: { } address } || !IPAddress.IsLoopback(address))
        {
            return false;
        }

        var header = request.Headers["Authorization"];
        var offered = header?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true
            ? header[7..].Trim()
            : request.Headers["X-Sisyphos-Token"]?.Trim() ?? string.Empty;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(offered),
            Encoding.UTF8.GetBytes(Token));
    }

    private static async Task<T?> ReadAsync<T>(HttpListenerContext context)
        where T : class
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();

        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteAsync(HttpListenerContext context, int status, object body)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, Json));
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The caller hung up. Nothing to do, and nothing worth failing the server over.
        }
    }

    private static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private static bool IsFree(int port)
    {
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, port);
            probe.Start();
            probe.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();

        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch (ObjectDisposedException)
        {
            // Already closed.
        }

        if (_loop is not null)
        {
            await _loop;
        }

        _shutdown.Dispose();
        _oneAtATime.Dispose();
    }
}
