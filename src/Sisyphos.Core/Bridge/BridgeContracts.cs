namespace Sisyphos.Core.Bridge;

/// <summary>Where the bridge is and what opens it. Written to disk for anything that has to find it.</summary>
/// <param name="Endpoint">Always <c>http://127.0.0.1:PORT</c>.</param>
/// <param name="Port">The port in force.</param>
/// <param name="Token">32 bytes, hex. Required on every call but <c>/health</c>.</param>
/// <param name="Root">The project SISYPHOS is pointed at, so a client can tell it is the right one.</param>
/// <param name="Pid">
/// The process serving it, so the operator's window can end it when they delete the session. Null in
/// a handshake written before it was recorded.
/// </param>
public sealed record Handshake(string Endpoint, int Port, string Token, string Root, int? Pid = null);

/// <param name="Chair">Which chair gets the mission, and therefore whose turn opens.</param>
/// <param name="Text">The mission, delivered verbatim into that chair's window.</param>
public sealed record MissionRequest(string? Chair, string Text);

/// <param name="Chair">Which chair is asking.</param>
/// <param name="Did">What actually changed.</param>
/// <param name="Why">The reasoning.</param>
/// <param name="Files">Comma-separated, as typed on the command line.</param>
/// <param name="Claims">What the session believes now works.</param>
/// <param name="Unsure">What it could not settle. The field that matters.</param>
/// <param name="Next">What it would do next.</param>
public sealed record CloseTurnRequest(
    string Chair,
    string? Did,
    string? Why,
    string? Files,
    string? Claims,
    string? Unsure,
    string? Next);

/// <param name="TurnId">Which turn closed.</param>
/// <param name="Cycle">Which cycle it belonged to.</param>
/// <param name="GatePassed">What the machine measured. Told to the worker too, immediately.</param>
/// <param name="Flags">Names of what was flagged, so the worker knows what the supervisor will see.</param>
/// <param name="Dossier">The rendered dossier.</param>
public sealed record CloseTurnResponse(
    string TurnId,
    int Cycle,
    bool GatePassed,
    IReadOnlyList<string> Flags,
    string Dossier);

/// <param name="TurnId">Which turn is being judged.</param>
/// <param name="Accept">Accepted, or returned for rework.</param>
/// <param name="Why">The supervisor's reason. Required, and delivered verbatim.</param>
/// <param name="Next">The next mission.</param>
/// <param name="Rung">
/// How deep the supervisor actually went: Reading, Sample, Inspection or Audit. Recorded rather
/// than assumed, because the gap between the floor it was given and the rung it spent is the
/// number that says whether the ladder is working or has become a rubber stamp.
/// </param>
/// <param name="Candle">Hold the next mission until this candle's next close.</param>
/// <param name="In">Hold it this long: 15m, 2h.</param>
/// <param name="Until">Hold it until this moment.</param>
/// <param name="Settle">For a candle, how long after the close to deliver.</param>
/// <param name="Offset">For a candle, the exchange's offset from UTC.</param>
public sealed record VerdictRequest(
    string TurnId,
    bool Accept,
    string Why,
    string? Next,
    string? Rung = null,
    string? Candle = null,
    string? In = null,
    string? Until = null,
    string? Settle = null,
    string? Offset = null)
{
    /// <summary>True when the supervisor asked for the next mission to wait for a moment.</summary>
    public bool Holds =>
        !string.IsNullOrWhiteSpace(Candle) || !string.IsNullOrWhiteSpace(In) || !string.IsNullOrWhiteSpace(Until);
}

/// <summary>A chair asking the tool to wake it: once (sleep) or on a rhythm (cadence).</summary>
/// <param name="Chair">Who is going to sleep.</param>
/// <param name="Why">What it will do when woken. Required — it is what the call reminds it of.</param>
/// <param name="Candle">The next close of this candle: H1, M15, 1h, 4h, D1.</param>
/// <param name="In">After this long: 90s, 15m, 2h.</param>
/// <param name="Until">At this moment: ISO 8601, or HH:mm (the operator's time), or HH:mmZ (UTC).</param>
/// <param name="Every">A fixed rhythm, for a cadence: 30m.</param>
/// <param name="Settle">For a candle, how long after the close to land. Negative wakes before it.</param>
/// <param name="Offset">For a candle, where the exchange cuts it: +3, -05:00. Crypto is UTC and needs none.</param>
/// <param name="Session">Which session asked, for the record.</param>
/// <param name="Stop">For a cadence: stop the rhythm instead of setting one.</param>
public sealed record WakeRequest(
    string? Chair,
    string? Why,
    string? Candle = null,
    string? In = null,
    string? Until = null,
    string? Every = null,
    string? Settle = null,
    string? Offset = null,
    string? Session = null,
    bool Stop = false);

/// <param name="Outcome">Accepted or Returned.</param>
/// <param name="AgainstTheGate">True when an acceptance overrode a failed machine reading.</param>
/// <param name="Delivered">Whether it reached the other chair's window.</param>
/// <param name="Text">Exactly what was typed into that window.</param>
public sealed record VerdictResponse(string Outcome, bool AgainstTheGate, bool Delivered, string Text);

/// <param name="Question">What to ask the operator.</param>
/// <param name="Why">What changes with the answer.</param>
/// <param name="Anyway">What the session is doing without one. Required.</param>
/// <param name="Chair">Who is asking.</param>
/// <param name="Session">Which session.</param>
public sealed record AskRequest(string Question, string Why, string Anyway, string? Chair, string? Session);

/// <param name="Id">Which button, when clicking an existing one.</param>
/// <param name="Title">What it is for, in the chair's words. Displayed, never interpreted.</param>
/// <param name="Command">The command line, exactly as asked for.</param>
/// <param name="Chair">Who is asking.</param>
public sealed record ButtonRequest(string? Id, string? Title, string? Command, string? Chair);

/// <param name="Phrase">What the session was told when it hit the wall, verbatim.</param>
/// <param name="Chair">Which chair hit it.</param>
public sealed record QuotaRequest(string Phrase, string? Chair);

/// <param name="Parked">Whether the pair is now parked.</param>
/// <param name="Kind">Rolling window, weekly, or unrecognised.</param>
/// <param name="UntilLocal">When it may try again, in the operator's time.</param>
/// <param name="Explanation">What to show the operator and tell the resumed session.</param>
public sealed record QuotaResponse(bool Parked, string Kind, string UntilLocal, string Explanation);

/// <param name="Ok">False when something refused. The message says what.</param>
/// <param name="Message">Plain words, for an agent that will read them and act.</param>
public sealed record Refusal(bool Ok, string Message)
{
    public static Refusal Because(string message) => new(false, message);
}
