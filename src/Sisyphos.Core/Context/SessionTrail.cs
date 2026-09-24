using System.Text.Json;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Context;

/// <param name="SessionId">The chair's session, as SISYPHOS names it.</param>
/// <param name="Transcript">The file Claude Code writes for it.</param>
/// <param name="Learned">When the two were tied together.</param>
public sealed record Trail(string SessionId, string Transcript, DateTimeOffset Learned);

/// <param name="SessionId">The session being watched for a transcript.</param>
/// <param name="SinceUtc">
/// When the watching started, on the <b>operating system's</b> clock.
/// </param>
/// <remarks>
/// ⚠️ The OS clock deliberately, and it is the one place in this codebase that does not use the
/// injected one. This value is compared against file creation times, which come from the OS — and
/// mixing an injected clock with filesystem stamps is the same mistake that once produced a turn
/// which had "run 575 minutes" thirty milliseconds after it opened. A comparison is only meaningful
/// inside one frame of reference, and this comparison lives in the filesystem's.
/// </remarks>
public sealed record Watching(string SessionId, DateTime SinceUtc);

/// <summary>
/// Which transcript belongs to which chair.
/// </summary>
/// <remarks>
/// ⚠️ <b>This exists because "the newest transcript" is the wrong answer, and it was the answer
/// until now.</b> With two chairs open on one project, the newest file belongs to whichever spoke
/// last — so the worker's ceiling could be checked against the supervisor's window, and a rotation
/// fired on that reading would replace the wrong session, throwing away a chair that was fine and
/// leaving the full one running.
///
/// The tie is learned rather than asked for, because neither side can say it: SISYPHOS does not
/// know the session id Claude Code picks, and the session does not know its own transcript path —
/// the launcher washes the environment that would have told it. What SISYPHOS does know is
/// <b>when</b> it seated the chair, so the chair's transcript is the file that appeared after that.
///
/// ⚠️ It is a heuristic, and the failure mode is worth naming: two chairs seated within the same
/// half-minute could be tied to each other's transcripts. A file already tied to the other chair is
/// excluded, which narrows it rather than closing it. If it is ever wrong, the symptom is a chair
/// rotating at the wrong moment — visible on the live view, which is where it would be caught.
/// </remarks>
public sealed class SessionTrail(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>One reader or writer of the two files at a time, across every trail in the process.</summary>
    /// <remarks>
    /// ⚠️ <b>Measured 24/09/2026, in a live run:</b> the bridge's rotation timer and its sweep both
    /// read and rewrite <c>transcripts.json</c>, each on its own thread, and one of them lost —
    /// "the process cannot access the file because it is being used by another process". Caught and
    /// logged, so it looked like noise; what it cost was that tick's rotation step, and on a full chair
    /// that is the rotation that was due. A read-modify-write can also lose the other thread's tie
    /// without any error at all. Static, because each <c>CeilingWatch</c> builds its own trail and
    /// the bridge has more than one.
    /// </remarks>
    private static readonly Lock Files = new();

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string File => Path.Combine(paths.StateRoot, "transcripts.json");

    /// <summary>Every transcript this project has, newest first.</summary>
    public static IReadOnlyList<FileInfo> Transcripts(string projectRoot, string? home = null)
    {
        var folder = ContextMeter.FolderFor(projectRoot, home);

        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*.jsonl").Select(f => new FileInfo(f)).OrderByDescending(f => f.CreationTimeUtc)]
            : [];
    }

    /// <summary>
    /// Ties a chair to the transcript that appeared after its session was seated.
    /// </summary>
    /// <remarks>
    /// ⚠️ By <b>when the session started</b> rather than by a snapshot taken at launch, and that
    /// difference is what makes it work at all. A session has no transcript until it has spoken, so
    /// the tie cannot be made at the moment the window opens — it has to be retried, and a
    /// before-and-after snapshot is gone by the second attempt. An instant survives every retry and
    /// a restart of the tool.
    ///
    /// ⚠️ Files already tied to the other chair are excluded, so two chairs opened close together
    /// cannot end up pointing at each other's transcript.
    ///
    /// <returns>What was learned, or null when nothing new has appeared yet.</returns>
    /// </remarks>
    public Trail? Learn(ChairKind chair, Session session, string? home = null)
    {
        lock (Files)
        {
            return LearnAlone(chair, session, home);
        }
    }

    private Trail? LearnAlone(ChairKind chair, Session session, string? home)
    {
        var taken = Read()
            .Where(pair => pair.Key != chair.ToString())
            .Select(pair => pair.Value.Transcript)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The first call for a session records when the watching began; later ones use it. That is
        // what lets the tie be retried until the session speaks, without keeping anything in memory.
        //
        // ⚠️ The anchor falls back to when the SESSION was seated, not to now. Measured 07/09/2026:
        // the chairs were opened by one process and served by another, so the serving process only
        // began watching two minutes later — after the worker had already spoken. Every transcript
        // was then "too old" to be its own, the tie was never made, and the ceiling for that chair
        // could never fire. It failed safe and it failed permanently, which is the combination that
        // does not announce itself.
        var watching = StartWatching(chair, session.Id, session.StartedAt.UtcDateTime);

        // A little slack: the file is created when the session first speaks, and file times and
        // wall-clock reads on the same machine still disagree by a second or two.
        var after = watching.SinceUtc.AddSeconds(-30);

        // ⚠️ Most recently written, and only for ONE chair on its own — a chair being re-tied wants
        // the file that is alive, because a session whose transcript forks (a resume does this)
        // leaves a stale file behind that is older and would win on creation order.
        //
        // When BOTH chairs are unknown this rule is wrong and looks right: whichever chair is asked
        // first takes whichever file spoke last, which is the other chair's about as often as its
        // own. That case goes through LearnPair, which matches seating order to creation order
        // instead of picking greedily.
        var appeared = Transcripts(paths.RepositoryRoot, home)
            .Where(f => f.CreationTimeUtc >= after && !taken.Contains(f.FullName))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (appeared is null)
        {
            // Not an error: a session that has not spoken yet has no transcript. Until it does, the
            // ceiling for that chair does not fire — the same safe direction as everywhere else.
            return null;
        }

        var trail = new Trail(session.Id, appeared.FullName, _clock.GetUtcNow());
        var all = Read();
        all[chair.ToString()] = trail;
        Save(all);

        return trail;
    }

    /// <summary>
    /// Ties both chairs at once, matching seating order to creation order.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Together, because one at a time is wrong and looks right.</b> Measured 07/09/2026,
    /// twice: learning per chair is greedy, so whichever chair is asked first takes the earliest
    /// untied transcript — and the sweep asks the supervisor first, while the worker is the one that
    /// was seated first. The two chairs came out holding each other's files, which is worse than
    /// holding none: the ceiling then measures each chair against the other's window, and a rotation
    /// on that reading replaces the chair that was fine.
    ///
    /// Sorting both sides and pairing them off is the whole fix. A session's file appears when that
    /// session first speaks, and sessions start in the order they were opened, so creation order
    /// follows seating order.
    /// </remarks>
    public void LearnPair(IReadOnlyList<(ChairKind Chair, Session Session)> seats, string? home = null)
    {
        lock (Files)
        {
            LearnPairAlone(seats, home);
        }
    }

    private void LearnPairAlone(IReadOnlyList<(ChairKind Chair, Session Session)> seats, string? home)
    {
        if (seats.Count == 0)
        {
            return;
        }

        var taken = Read().Values.Select(t => t.Transcript).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inOrder = seats.OrderBy(s => s.Session.StartedAt).ToList();

        // The earliest seat sets the floor, with the same slack as a single tie: a file is created
        // when its session first speaks, and file times and wall-clock reads disagree by a second
        // or two on the same machine.
        var floor = inOrder[0].Session.StartedAt.UtcDateTime.AddSeconds(-30);

        var candidates = Transcripts(paths.RepositoryRoot, home)
            .Where(f => f.CreationTimeUtc >= floor && !taken.Contains(f.FullName))
            .OrderBy(f => f.CreationTimeUtc)
            .ToList();

        var all = Read();

        foreach (var (seat, file) in inOrder.Zip(candidates))
        {
            StartWatching(seat.Chair, seat.Session.Id, seat.Session.StartedAt.UtcDateTime);
            all[seat.Chair.ToString()] = new Trail(seat.Session.Id, file.FullName, _clock.GetUtcNow());
        }

        Save(all);
    }

    /// <summary>The transcript tied to a chair's current session, or null.</summary>
    /// <remarks>
    /// Checked against the session id, so a stale tie from a previous session is treated as no tie
    /// rather than as the wrong one. A rotation is exactly when that matters: the outgoing session's
    /// transcript must not be read as the successor's, or the new chair would look full the moment
    /// it opened and rotate again immediately.
    /// </remarks>
    public string? TranscriptFor(ChairKind chair, string sessionId)
    {
        Trail? trail;
        lock (Files)
        {
            if (!Read().TryGetValue(chair.ToString(), out trail))
            {
                return null;
            }
        }

        return string.Equals(trail.SessionId, sessionId, StringComparison.Ordinal) && System.IO.File.Exists(trail.Transcript)
            ? trail.Transcript
            : null;
    }

    private string WatchFile => Path.Combine(paths.StateRoot, "transcript-watch.json");

    private Watching StartWatching(ChairKind chair, string sessionId, DateTime? seatedAt = null)
    {
        var all = ReadWatching();

        if (all.TryGetValue(chair.ToString(), out var already) &&
            string.Equals(already.SessionId, sessionId, StringComparison.Ordinal))
        {
            return already;
        }

        // Seating is an OS-clock instant too — it is stamped by whichever process opened the chair
        // and read back off disk — so this stays inside the filesystem's frame of reference.
        var fresh = new Watching(sessionId, seatedAt ?? DateTime.UtcNow);
        all[chair.ToString()] = fresh;

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(WatchFile, JsonSerializer.Serialize(all, Json));

        return fresh;
    }

    private Dictionary<string, Watching> ReadWatching()
    {
        if (!System.IO.File.Exists(WatchFile))
        {
            return new Dictionary<string, Watching>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Watching>>(System.IO.File.ReadAllText(WatchFile), Json)
                ?? new Dictionary<string, Watching>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, Watching>(StringComparer.Ordinal);
        }
    }

    /// <summary>Forgets a chair's tie. Called when its session ends.</summary>
    public void Forget(ChairKind chair)
    {
        lock (Files)
        {
            var all = Read();
            if (all.Remove(chair.ToString()))
            {
                Save(all);
            }
        }
    }

    private Dictionary<string, Trail> Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return new Dictionary<string, Trail>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Trail>>(System.IO.File.ReadAllText(File), Json)
                ?? new Dictionary<string, Trail>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, Trail>(StringComparer.Ordinal);
        }
    }

    private void Save(Dictionary<string, Trail> all)
    {
        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(all, Json));
    }
}
