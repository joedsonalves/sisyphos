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
