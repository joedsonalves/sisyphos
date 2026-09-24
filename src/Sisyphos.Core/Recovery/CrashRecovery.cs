using Sisyphos.Core.Context;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Recovery;

/// <summary>What was done for one chair after the tool came back.</summary>
public enum RecoveryOutcome
{
    /// <summary>Nobody has ever sat here, or the window survived. Either way, nothing to do.</summary>
    NothingToDo,

    /// <summary>The window is back and the same Claude Code session is in it, with its context.</summary>
    Resumed,

    /// <summary>The window is back with a new session, because the old one could not be brought back.</summary>
    ReopenedFresh,

    /// <summary>The window did not come back. The seat is still recorded, and the operator can see why.</summary>
    CouldNotReopen,
}

/// <param name="Chair">The chair this is about.</param>
/// <param name="Outcome">What was done.</param>
/// <param name="Says">What to tell the operator.</param>
/// <param name="Resumed">The Claude Code session id that was brought back, when one was.</param>
public sealed record RecoveryResult(ChairKind Chair, RecoveryOutcome Outcome, string Says, string? Resumed = null);

/// <summary>
/// Puts the pair back on screen after the power went, or the operator closed everything.
/// </summary>
/// <remarks>
/// ⚠️ <b>Measured 07/09/2026 by killing the process mid-turn.</b> What came back was the seat and
/// nothing else: the chair read <c>worker-2</c> with <c>openTurn: null</c>, both chairs read as
/// idle, no window was on screen, and nothing reopened one. The turn that was in flight was
/// orphaned — nobody owed a verdict, nobody mid-anything. The loop did not resume badly; it simply
/// did not resume.
///
/// Three separate things are lost in a power cut, and they are lost for different reasons:
///
/// <list type="bullet">
///   <item><b>The move</b> — which chair owed what. It lived only in the running process. Now it is
///   written down as it opens, and comes back with the seat.</item>
///   <item><b>The windows.</b> They are gone and nothing missed them. Now they are reopened.</item>
///   <item><b>The session's own head</b> — everything it had worked out and not written down. This
///   is the one that looks unrecoverable, and is not: Claude Code writes its transcript
///   continuously, the file is named after the session, and <c>claude --resume &lt;id&gt;</c> puts
///   that session back with its context intact. SISYPHOS already knows which transcript belongs to
///   which chair, so it knows the id to resume.</item>
/// </list>
///
/// ⚠️ <b>A session at its ceiling is not resumed.</b> Bringing back a nearly-full window means
/// paying to reload it and then paying again to rotate it minutes later. When it is full it hands
/// over instead, which is what it was about to do anyway.
///
/// ⚠️ <b>A resumed session does not know it was interrupted.</b> It comes back mid-thought, in a
/// world where files may have moved and hours may have passed, so it is told — by the tool, as a
/// fact from the tool, never dressed up as the other chair speaking.
/// </remarks>
public sealed class CrashRecovery(
    SisyphosHost host,
    PairLauncher launcher,
    CeilingWatch ceiling,
    Courier courier,
    SisyphosPaths paths)
{
    /// <summary>Both chairs, supervisor first.</summary>
    public IReadOnlyList<RecoveryResult> Sweep(string? home = null) =>
        [.. new[] { ChairKind.Supervisor, ChairKind.Worker }.Select(chair => Recover(chair, home))];

    public RecoveryResult Recover(ChairKind chair, string? home = null)
    {
        if (host.Resume(chair) is not { } session)
        {
            return new RecoveryResult(chair, RecoveryOutcome.NothingToDo, $"Nobody has sat in the {chair} chair yet.");
        }

        // The ordinary case on a mere restart of the tool: the windows are still there. Adopting
        // them is not recovery, it is the tool finding its own pair again.
        if (launcher.Adopt(chair) is { } alive)
        {
            return new RecoveryResult(
                chair,
                RecoveryOutcome.NothingToDo,
                $"{session.Id} is still on screen as \"{alive.Title}\". Nothing was lost.");
        }

        var resumable = ResumableSessionId(chair, session, home);
        var full = resumable is not null && ceiling.Check(chair).Reached;

        // The model and effort in force, read now: a process that just came back believes nothing
        // about what any window was running.
        var config = PairConfig.ReadOr(paths, PairConfig.Default);
        var model = config.LaunchModelFor(chair);
        var effort = config.Effort.For(chair);

        var opened = launcher.Open(
            chair,
            new Dictionary<string, string>
            {
                ["SISYPHOS_CHAIR"] = chair.ToString().ToLowerInvariant(),
                ["SISYPHOS_SESSION"] = session.Id,
                ["SISYPHOS_ROOT"] = paths.RepositoryRoot,

                // ⚠️ The same brake a chair opened by `start` carries. Until 24/09/2026 a chair brought
                // back from a power cut opened without it, and a bot it started afterwards had no
                // SISYPHOS_STOP_FILE to watch: the operator's STOP would have reached every process
                // but the one trading.
                ["SISYPHOS_STOP_FILE"] = new StopSign(paths).File,
            },
            command: ChairLaunchPlanner.CommandFor(model, effort, resume: resumable is null || full ? null : resumable));

        if (!opened.Opened)
        {
            return new RecoveryResult(
                chair,
                RecoveryOutcome.CouldNotReopen,
                $"The {chair} chair did not come back: {opened.Says}");
        }

        host.SetModel(chair, model);
        host.SetEffort(chair, effort ?? Effort.Automatic);

        var brought = resumable is not null && !full;
        courier.Send(chair, chair, WhatHappened(chair, session, brought, full), LetterKind.FromTool);

        return brought
            ? new RecoveryResult(
                chair,
                RecoveryOutcome.Resumed,
                $"{session.Id} is back in the {chair} chair with the context it had, resumed from {resumable}.",
                resumable)
            : new RecoveryResult(
                chair,
                RecoveryOutcome.ReopenedFresh,
                $"The {chair} chair is back with a new Claude Code session in it. " +
                (full
                    ? "Its predecessor was at its ceiling, so reloading it would have bought a window that was " +
                      "about to be handed over anyway."
                    : "Nothing was tied to its predecessor, so there was nothing to resume."));
    }

    /// <summary>
    /// The Claude Code session id to bring back, or null.
    /// </summary>
    /// <remarks>
    /// ⚠️ The transcript's file name <i>is</i> the session id — checked on this machine, where every
    /// file carries the same uuid inside it as in its name. That is what makes the tie SISYPHOS
    /// already keeps enough to recover with.
    /// </remarks>
    private string? ResumableSessionId(ChairKind chair, Session session, string? home)
    {
        // The tie may not have been learned before the crash, and it can be learned now: the dead
        // session's transcript is still on disk, which is the whole point.
        ceiling.Learn(chair, home);

        return ceiling.Trail.TranscriptFor(chair, session.Id) is { } transcript
            ? Path.GetFileNameWithoutExtension(transcript)
            : null;
    }

    private string WhatHappened(ChairKind chair, Session session, bool resumed, bool full)
    {
        var open = host.ChairFor(chair).OpenTurn;

        var lines = new List<string>
        {
            "SISYPHOS stopped without warning — the machine lost power, or everything was closed at " +
            "once — and has just come back. Nothing has gone wrong with your work.",
            string.Empty,
            resumed
                ? "You are the same session, resumed. Everything you had worked out is still here. What " +
                  "is NOT still here is the window you were typing in, so anything you were part-way " +
                  "through running was killed mid-flight: check the disk before trusting your last step."
                : full
                    ? $"You are a new session in this chair. Your predecessor, {session.Id}, was at its " +
                      "context ceiling when the power went, so it was not brought back — it was about to " +
                      "hand over anyway. It left no handoff note, because nothing got to ask it for one."
                    : $"You are a new session in this chair. Your predecessor, {session.Id}, could not be " +
                      "brought back, and it left no handoff note, because nothing got to ask it for one.",
            string.Empty,
        };

        if (open is not null)
        {
            lines.Add(
                $"Turn {open.Id} is still open and it is still yours. It was opened {open.OpenedAt:u} by " +
                $"{open.SessionId}. Close it with `sisyphos turn` when you get there — an interruption is " +
                "not an excuse to leave it open, and it is not a reason to claim more than you did.");
        }
        else
        {
            lines.Add("No turn is open. Wait for your next mission rather than inventing one.");
        }

        lines.Add(string.Empty);
        lines.Add(
            "⚠️ Time passed that you cannot see from in here. Re-read anything you were about to act on " +
            "rather than acting on what you remember it saying.");

        return string.Join(Environment.NewLine, lines);
    }
}
