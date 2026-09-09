using System.Text.Json;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Pair;

/// <summary>
/// What a chair remembers across processes: how many sessions have sat in it.
/// </summary>
/// <remarks>
/// The ordinal has to outlive the process that assigned it, because it is not decoration. It names
/// the launcher file on disk and it is the last word of the window title, which is the only thing
/// identifying the chair on screen. A second process that starts counting from one opens a window
/// called exactly what the live one is called, and from that moment the courier has two candidates
/// and no way to choose.
/// </remarks>
public interface IChairMemory
{
    /// <summary>The highest ordinal ever seated in this chair, or 0 if none.</summary>
    int LastOrdinal(ChairKind chair);

    /// <summary>The last session recorded in this chair, or null if none.</summary>
    /// <remarks>
    /// What lets a second process talk about a chair it did not open. Without it the CLI can start
    /// a chair and then cannot close it, because a fresh process has an empty seat and no name to
    /// look for on screen.
    /// </remarks>
    Session? Last(ChairKind chair);

    /// <summary>Writes down that this session took the seat.</summary>
    void Record(Session session);

    /// <summary>Writes down that this chair has a move open right now.</summary>
    /// <remarks>
    /// ⚠️ Measured 07/09/2026 by killing the process mid-turn: the seat came back and the move did
    /// not. The chair said <c>worker-2</c> and <c>openTurn: null</c>, so the turn that was in flight
    /// was orphaned — nobody was mid-anything, nobody was owed a verdict, and both chairs read as
    /// idle. That is the shape a power cut has, and a loop meant to run overnight cannot have it.
    /// </remarks>
    void RecordOpenTurn(Turn turn);

    /// <summary>Forgets the open move, because it closed.</summary>
    void ForgetOpenTurn(ChairKind chair);

    /// <summary>The move this chair had open when the last process ended, or null.</summary>
    Turn? OpenTurnFor(ChairKind chair);

    /// <summary>How far the pair had got, so a restart does not start counting again.</summary>
    /// <remarks>
    /// ⚠️ Without this the turn counter restarts at one and the next turn is called <c>t0001</c>
    /// again — the same name as the one still open — and the cycle number goes back to 1 in every
    /// record that reads it. Both are silent: the journal simply reads as if the night began now.
    /// </remarks>
    Progress ReadProgress();

    void RecordProgress(Progress progress);
}

/// <param name="TurnsOpened">How many turns this pair has ever opened.</param>
/// <param name="Cycle">The cycle it is in.</param>
public sealed record Progress(int TurnsOpened, int Cycle)
{
    /// <summary>Nothing has happened yet: no turns, first cycle.</summary>
    public static Progress None { get; } = new(0, 1);
}

/// <summary>A chair's memory as one small JSON file per chair, under the git-ignored state root.</summary>
public sealed class FileChairMemory(SisyphosPaths paths) : IChairMemory
{
    private sealed record Seated(int Ordinal, string SessionId, string StartedAt);

    public int LastOrdinal(ChairKind chair) => Read(chair)?.Ordinal ?? 0;

    public Session? Last(ChairKind chair)
    {
        if (Read(chair) is not { } seated)
        {
            return null;
        }

        var started = DateTimeOffset.TryParse(seated.StartedAt, out var parsed) ? parsed : DateTimeOffset.MinValue;
        return new Session(seated.SessionId, chair, seated.Ordinal, started);
    }

    private string OpenTurnFile(ChairKind chair) =>
        Path.Combine(paths.ChairsDirectory, chair.ToString().ToLowerInvariant() + "-turn.json");

    private string ProgressFile => Path.Combine(paths.ChairsDirectory, "progress.json");

    /// <param name="OpenedAtCommit">
    /// Where HEAD was when the turn opened. Null in a record written before this field existed, and
    /// that reads as "unknown", never as "no commits" -- an older open turn recovered after a power
    /// cut falls back to measuring the working tree, which is what it would have done anyway.
    /// </param>
    private sealed record OpenMove(
        string Id,
        int CycleNumber,
        string SessionId,
        string OpenedAt,
        string? OpenedAtCommit = null);

    public void RecordOpenTurn(Turn turn)
    {
        Directory.CreateDirectory(paths.ChairsDirectory);
        File.WriteAllText(
            OpenTurnFile(turn.Chair),
            JsonSerializer.Serialize(
                new OpenMove(
                    turn.Id,
                    turn.CycleNumber,
                    turn.SessionId,
                    turn.OpenedAt.ToString("O"),
                    turn.OpenedAtCommit),
                Options));
    }

    public void ForgetOpenTurn(ChairKind chair)
    {
        try
        {
            File.Delete(OpenTurnFile(chair));
        }
        catch (IOException)
        {
            // A leftover file is read back against the chair it names and re-closed harmlessly;
            // failing a close because a delete did not land would be the worse trade.
        }
    }

    public Turn? OpenTurnFor(ChairKind chair)
    {
        var file = OpenTurnFile(chair);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            if (JsonSerializer.Deserialize<OpenMove>(File.ReadAllText(file), Options) is not { } move)
            {
                return null;
            }

            var opened = DateTimeOffset.TryParse(move.OpenedAt, out var parsed) ? parsed : DateTimeOffset.MinValue;
            return new Turn(move.Id, chair, move.CycleNumber, move.SessionId, opened, move.OpenedAtCommit);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Progress ReadProgress()
    {
        if (!File.Exists(ProgressFile))
        {
            return Progress.None;
        }

        try
        {
            return JsonSerializer.Deserialize<Progress>(File.ReadAllText(ProgressFile), Options) ?? Progress.None;
        }
        catch (JsonException)
        {
            return Progress.None;
        }
    }

    public void RecordProgress(Progress progress)
    {
        Directory.CreateDirectory(paths.ChairsDirectory);
        File.WriteAllText(ProgressFile, JsonSerializer.Serialize(progress, Options));
    }

    public void Record(Session session)
    {
        var seated = new Seated(session.Ordinal, session.Id, session.StartedAt.ToString("O"));
        Directory.CreateDirectory(paths.ChairsDirectory);
        File.WriteAllText(FileFor(session.Chair), JsonSerializer.Serialize(seated, Options));
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private string FileFor(ChairKind chair) =>
        paths.ChairFile(ChairFolderName.From(chair.ToString()));

    private Seated? Read(ChairKind chair)
    {
        var file = FileFor(chair);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Seated>(File.ReadAllText(file));
        }
        catch (JsonException)
        {
            // ⚠️ Unreadable memory reads as no memory, which restarts the count at one. That is
            // the safe direction only because the launcher refuses to open a title that is already
            // on screen: if the reused number belongs to a live chair, the launch is refused and
            // says so. Refusing to start at all because a small cache file is corrupt would stop
            // the loop over the least important file it writes.
            return null;
        }
    }
}
