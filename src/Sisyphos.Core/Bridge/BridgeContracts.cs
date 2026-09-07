namespace Sisyphos.Core.Bridge;

/// <summary>Where the bridge is and what opens it. Written to disk for anything that has to find it.</summary>
/// <param name="Endpoint">Always <c>http://127.0.0.1:PORT</c>.</param>
/// <param name="Port">The port in force.</param>
/// <param name="Token">32 bytes, hex. Required on every call but <c>/health</c>.</param>
/// <param name="Root">The project SISYPHOS is pointed at, so a client can tell it is the right one.</param>
public sealed record Handshake(string Endpoint, int Port, string Token, string Root);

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
public sealed record VerdictRequest(string TurnId, bool Accept, string Why, string? Next, string? Rung = null);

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
