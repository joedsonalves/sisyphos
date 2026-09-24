using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Sessions;

/// <summary>
/// One session as the operator's list shows it, read from disk and from nothing else.
/// </summary>
/// <param name="Name">The project's folder name.</param>
/// <param name="Root">The project.</param>
/// <param name="Objective">What the operator asked for, as the charter keeps it. Null with no charter.</param>
/// <param name="Publication">Where accepted work goes.</param>
/// <param name="PublicationChosen">False when it is what SISYPHOS always did, because nobody chose.</param>
/// <param name="Stopped">The stop in force, if any.</param>
/// <param name="Supervisor">The session sitting in the supervisor's chair, if any.</param>
/// <param name="Worker">The session sitting in the worker's chair, if any.</param>
/// <param name="OpenTurn">The worker's turn in flight, if any.</param>
/// <param name="Cycle">How many cycles this pair has turned.</param>
/// <param name="LastActivity">The last time anything under <c>.sisyphos</c> was written.</param>
/// <param name="PendingOrders">Orders given that the supervisor has not been handed yet.</param>
public sealed record SessionSummary(
    string Name,
    string Root,
    string? Objective,
    Publication Publication,
    bool PublicationChosen,
    StopRecord? Stopped,
    string? Supervisor,
    string? Worker,
    string? OpenTurn,
    int Cycle,
    DateTimeOffset? LastActivity,
    int PendingOrders)
{
    /// <summary>Reads one session.</summary>
    /// <remarks>
    /// ⚠️ <b>Reads only, and it matters more than it looks.</b> The host this could have been built
    /// on creates the state folders when it is constructed, and the list refreshes every few seconds:
    /// a session the operator had just deleted would have been re-created by the next refresh, empty,
    /// and shown again — a delete that undoes itself while the operator watches. Nothing here writes.
    /// </remarks>
    public static SessionSummary Read(string root)
    {
        var paths = new SisyphosPaths(root);
        var memory = new FileChairMemory(paths);
        var publication = new PublicationStore(paths);

        return new SessionSummary(
            NameOf(paths.RepositoryRoot),
            paths.RepositoryRoot,
            ObjectiveOf(paths),
            publication.Read(),
            publication.Chosen,
            new StopSign(paths).Current(),
            memory.Last(ChairKind.Supervisor)?.Id,
            memory.Last(ChairKind.Worker)?.Id,
            memory.OpenTurnFor(ChairKind.Worker)?.Id,
            Directory.Exists(paths.ChairsDirectory) ? memory.ReadProgress().Cycle : 0,
            LastWritten(paths),
            new OperatorOrders(paths).Pending().Count);
    }

    /// <summary>The folder's name, which is what the operator calls the project.</summary>
    public static string NameOf(string root) =>
        Path.GetFileName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : root;

    private static string? ObjectiveOf(SisyphosPaths paths)
    {
        // Parsed without CharterStore.Read, which brings superseded clauses up to date by writing the
        // file. A list is not the place to change a charter.
        if (!File.Exists(paths.CharterFile))
        {
            return null;
        }

        try
        {
            return Charter.Parse(File.ReadAllText(paths.CharterFile)).Objective is { Length: > 0 } objective ? objective : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static DateTimeOffset? LastWritten(SisyphosPaths paths)
    {
        // The state root and the folders that move with the pair. Not recursively: .sisyphos\bin can
        // hold a whole copy of the tool, and a list that refreshes every few seconds should not walk it.
        var latest = new[] { paths.StateRoot, paths.ChairsDirectory, paths.TurnsDirectory, Path.Combine(paths.StateRoot, "orders") }
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder))
            .Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();

        return latest == DateTime.MinValue ? null : new DateTimeOffset(latest, TimeSpan.Zero);
    }
}
