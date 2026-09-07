using System.Text.Json;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Handoff;

/// <summary>What happened when a chair tried to change hands.</summary>
public enum RotationOutcome
{
    /// <summary>The ceiling has not been reached, or could not be read. Nothing was done.</summary>
    NotYet,

    /// <summary>The outgoing session was asked for its note and has not answered yet.</summary>
    WaitingForTheNote,

    /// <summary>A new session is in the chair and has been briefed.</summary>
    Rotated,

    /// <summary>The other chair is already rotating. One at a time, always.</summary>
    TheOtherChairIsRotating,

    /// <summary>Something failed and the rotation was called off. The old session still holds the seat.</summary>
    CalledOff,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Says">What to tell the operator.</param>
/// <param name="From">The session that left, when one did.</param>
/// <param name="To">The session that arrived.</param>
public sealed record RotationResult(RotationOutcome Outcome, string Says, string? From = null, string? To = null);

/// <summary>
/// Rotates a chair when its window is full: collects the note, swaps the session, briefs the successor.
/// </summary>
/// <remarks>
/// ⚠️ <b>The note is collected before the swap, while the session that has the context still
/// exists.</b> That is a lesson already paid for in RolloutLoud's relay, and it is the whole
/// difference between a handoff and a restart: after the swap there is nobody left to ask.
///
/// ⚠️ <b>An empty note does not block the rotation.</b> A session too drowned to write one is
/// exactly the session that most needs replacing, and refusing to rotate without a note would keep
/// the worst case running longest. It waits, once, for a bounded time, and then goes.
///
/// ⚠️ <b>Anything that fails calls the rotation off rather than leaving it half-done.</b> A chair
/// stuck mid-handoff takes no turns and blocks the other chair from rotating too — the loop goes
/// quiet with everything apparently fine, which is the failure this product exists to not have.
/// </remarks>
public sealed class ChairRotation(
    SisyphosHost host,
    CeilingWatch ceiling,
    PairLauncher launcher,
    Mail.Courier courier,
    PairEngine engine,
    RepoFacts repo,
    SisyphosPaths paths)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>How long a session gets to write its note before the chair changes hands anyway.</summary>
    /// <remarks>
    /// Long enough for a session to finish the thought it was in the middle of, short enough that a
    /// session which has stopped answering does not hold the chair all night. It is a wait, not a
    /// requirement.
    /// </remarks>
    public TimeSpan NoteDeadline { get; init; } = TimeSpan.FromMinutes(5);

    private string NoteFile(ChairKind chair) =>
        Path.Combine(paths.ChairsDirectory, $"{chair.ToString().ToLowerInvariant()}-note.json");

    private sealed record PendingNote(string SessionId, string Text, string AskedAt);

    /// <summary>A session writes what it knows and did not write down. Called by <c>sisyphos handoff</c>.</summary>
    public void NoteFrom(ChairKind chair, string sessionId, string note)
    {
        Directory.CreateDirectory(paths.ChairsDirectory);
        File.WriteAllText(
            NoteFile(chair),
            JsonSerializer.Serialize(new PendingNote(sessionId, note.Trim(), host.Clock.GetUtcNow().ToString("O")), Json));
    }

    /// <summary>
    /// Checks the ceiling and, if it has been reached, moves the chair one step along.
    /// </summary>
    /// <remarks>
    /// One step per call rather than all of it at once: the first call asks for the note, a later
    /// one does the swap. That keeps the caller a timer rather than a thread that sleeps for five
    /// minutes holding everything else up — and it means a rotation interrupted by a restart picks
    /// up where it was, because every step's state is on disk or in the host.
    /// </remarks>
    public RotationResult Step(ChairKind chair)
    {
        if (host.RotationInFlight is { } running)
        {
            return running.Chair == chair
                ? Finish(chair, running)
                : new RotationResult(
                    RotationOutcome.TheOtherChairIsRotating,
                    $"The {running.Chair} chair is changing hands. One at a time, with the other one alive.");
        }

        // ⚠️ The tie between chair and transcript is attempted here, not left to whatever timer
        // happens to be running. A step that checked a ceiling it had not tried to learn would
        // answer "window unknown" for ever in any caller that is not the one timer — including the
        // operator asking by hand, which is exactly when they want a real answer.
        ceiling.Learn(chair);

        var check = ceiling.Check(chair);
        if (!check.Reached)
        {
            return new RotationResult(RotationOutcome.NotYet, check.Says);
        }

        // The ceiling is reached. Ask for the note first — while the session that has the context
        // still exists — and begin the rotation so nothing else starts one.
        var session = host.ChairFor(chair).Current;
        if (session is null)
        {
            return new RotationResult(RotationOutcome.NotYet, $"The {chair} chair is empty.");
        }

        var rotation = host.BeginRotation(chair, check.Says);

        courier.Send(
            chair,
            chair,
            "Your context window is full and this chair is changing hands. Nothing has gone wrong." +
            Environment.NewLine + Environment.NewLine +
            "Write down what you know and never wrote down — why an approach was abandoned, which " +
            "test is slow for a silly reason, which file is generated. Your successor reads it and " +
            "so does every session after that." +
            Environment.NewLine + Environment.NewLine +
            "  sisyphos handoff --note \"...\"" +
            Environment.NewLine + Environment.NewLine +
            $"You have about {NoteDeadline.TotalMinutes:F0} minutes. An empty note is allowed and is " +
            "itself worth knowing.",
            Mail.LetterKind.FromTool);

        return new RotationResult(
            RotationOutcome.WaitingForTheNote,
            $"The {chair} chair reached its ceiling ({check.Reading.Window:N0} of {check.Ceiling:N0}). " +
            "Its note has been asked for; the swap happens once it answers or the wait runs out.",
            session.Id);
    }

    /// <summary>Does the swap, once the note has arrived or the wait has run out.</summary>
    private RotationResult Finish(ChairKind chair, Rotation rotation)
    {
        var note = ReadNote(chair, rotation.RetiringSessionId);
        var waited = host.Clock.GetUtcNow() - rotation.StartedAt;

        if (note is null && waited < NoteDeadline)
        {
            return new RotationResult(
                RotationOutcome.WaitingForTheNote,
                $"Still waiting for the {chair} chair's note — {(NoteDeadline - waited).TotalMinutes:F0} " +
                "minutes left before the chair changes hands without one.",
                rotation.RetiringSessionId);
        }

        try
        {
            // 1. The old window goes. The transcript survives a hard close, which the probe checked.
            launcher.Close(chair);
            ceiling.Trail.Forget(chair);

            // 2. The seat changes hands. The successor's ordinal comes from the chair's memory, so
            //    it is right even across a restart.
            var successor = host.CompleteRotation(rotation.Id);

            // 3. The new window opens on the same model the chair was already on: a rotation is not
            //    a reason to change what the operator is paying for.
            var opened = launcher.Open(chair, new Dictionary<string, string>
            {
                ["SISYPHOS_CHAIR"] = chair.ToString().ToLowerInvariant(),
                ["SISYPHOS_SESSION"] = successor.Id,
                ["SISYPHOS_ROOT"] = paths.RepositoryRoot,
            });

            if (!opened.Opened)
            {
                return new RotationResult(
                    RotationOutcome.CalledOff,
                    $"The successor's window did not open: {opened.Outcome}. The seat is taken by " +
                    $"{successor.Id} with no window, which the live view shows. The launcher it was " +
                    $"given is at {opened.Plan.LauncherPath} and is the whole account of what was asked for.",
                    rotation.RetiringSessionId,
                    successor.Id);
            }

            // 4. And it reads what its predecessor left, inside the fence, after the charter.
            courier.Send(chair, chair, Briefing(chair, successor, note ?? string.Empty), Mail.LetterKind.FromTool);

            ClearNote(chair);

            return new RotationResult(
                RotationOutcome.Rotated,
                $"The {chair} chair changed hands: {rotation.RetiringSessionId} → {successor.Id}" +
                (note is null ? ", with no note — it was too full to write one, which is itself worth knowing." : "."),
                rotation.RetiringSessionId,
                successor.Id);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            // ⚠️ Called off rather than left half-done. A chair stuck mid-handoff takes no turns and
            // blocks the other chair from rotating, and the loop goes quiet with everything looking
            // fine.
            host.CancelRotation(rotation.Id);

            return new RotationResult(
                RotationOutcome.CalledOff,
                $"The rotation was called off and {rotation.RetiringSessionId} still holds the seat: {e.Message}",
                rotation.RetiringSessionId);
        }
    }

    private string Briefing(ChairKind chair, Session successor, string note)
    {
        var open = host.ChairFor(chair).OpenTurn;
        var history = engine.History()
            .TakeLast(SuccessorBriefing.CyclesFor(chair))
            .Select(SuccessorBriefing.OneLine)
            .ToList();

        var reading = repo.Read();

        return SuccessorBriefing.Compose(new HandoffPacket(
            chair,
            successor.Ordinal,
            note,
            new CharterStore(paths).Read().Charter,
            open is null
                ? string.Empty
                : $"Turn {open.Id}, opened {open.OpenedAt:u} by {open.SessionId}. It is yours to close.",
            history,
            $"{reading.Branch} at {reading.HeadCommit}, {reading.Files.Count} file(s) dirty (+{reading.Added} -{reading.Removed})",
            open is null ? string.Empty : reading.Render()));
    }

    private string? ReadNote(ChairKind chair, string sessionId)
    {
        var file = NoteFile(chair);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            var pending = JsonSerializer.Deserialize<PendingNote>(File.ReadAllText(file), Json);

            // A note from a session that is not the one leaving is a note from a previous handoff,
            // and handing it on would give the successor somebody else's account of a different day.
            return pending is not null && string.Equals(pending.SessionId, sessionId, StringComparison.Ordinal)
                ? pending.Text
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void ClearNote(ChairKind chair)
    {
        try
        {
            File.Delete(NoteFile(chair));
        }
        catch (IOException)
        {
            // A leftover note is checked against the session id anyway, so it cannot be handed to
            // the wrong successor.
        }
    }
}
