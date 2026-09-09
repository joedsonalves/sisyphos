using Sisyphos.Core.Gate;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Git;

/// <param name="Path">Repository-relative path.</param>
/// <param name="Added">Lines added.</param>
/// <param name="Removed">Lines removed.</param>
public sealed record ChangedFile(string Path, int Added, int Removed)
{
    public int Net => Added - Removed;
}

/// <param name="Files">What actually changed on disk, measured.</param>
/// <param name="Branch">Which branch the work happened on.</param>
/// <param name="HeadCommit">Where HEAD was when this was read.</param>
/// <param name="Since">
/// The commit this was measured from, or null when it was measured against HEAD alone.
/// </param>
public sealed record RepoReading(
    IReadOnlyList<ChangedFile> Files,
    string Branch,
    string HeadCommit,
    string? Since = null)
{
    public static RepoReading Nothing { get; } = new([], "unknown", "unknown");

    /// <summary>True when the turn put commits on the branch, rather than only dirtying the tree.</summary>
    public bool Committed => Since is not null && !string.Equals(Since, HeadCommit, StringComparison.Ordinal);

    public int Added => Files.Sum(f => f.Added);

    public int Removed => Files.Sum(f => f.Removed);

    public int Net => Added - Removed;

    /// <summary>True when the turn deleted materially more than it wrote.</summary>
    /// <remarks>
    /// A fact, not a judgement. Whether a large deletion is right depends on the mission, and the
    /// supervisor is who knows that — this only makes sure nobody has to notice it by reading a
    /// diff.
    /// </remarks>
    public bool DeletedMoreThanItWrote(int threshold = 50) => Net < -threshold;

    /// <summary>True when a file with a test in its name or path was touched.</summary>
    public bool TouchedATest => Files.Any(f =>
        f.Path.Contains("test", StringComparison.OrdinalIgnoreCase) ||
        f.Path.Contains("spec", StringComparison.OrdinalIgnoreCase));

    public string Render() =>
        Files.Count == 0
            ? "[SISYPHOS measured] nothing changed during this turn" +
              (Since is null ? " (working tree)." : $", measured from {Since} to {HeadCommit}.")
            : $"[SISYPHOS measured] {Files.Count} file(s), +{Added} -{Removed} on {Branch} at {HeadCommit}" +
              (Since is null ? string.Empty : $", since {Since}{(Committed ? " (commits included)" : string.Empty)}") +
              Environment.NewLine +
              string.Join(
                  Environment.NewLine,
                  Files.OrderByDescending(f => f.Added + f.Removed)
                      .Take(20)
                      .Select(f => $"  +{f.Added,-5} -{f.Removed,-5} {f.Path}"));
}

/// <summary>
/// What the repository says happened, as opposed to what the session says happened.
/// </summary>
/// <remarks>
/// ⚠️ The point of this type is the gap it exposes. The worker lists the files it touched in its
/// envelope; git lists the files that changed. When those two disagree, that is not a formatting
/// difference — it is either a session that lost track of what it did, or a session that did
/// something it did not mention. Both are worth the supervisor's attention, and neither is visible
/// without measuring.
/// </remarks>
public sealed class RepoFacts(SisyphosPaths paths)
{
    /// <summary>Where HEAD is now, short. What a turn records when it opens.</summary>
    public string Head() =>
        Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git"))
            ? Git("rev-parse --short HEAD").Trim() is { Length: > 0 } head ? head : "unknown"
            : "unknown";

    /// <summary>Everything this turn did, with line counts.</summary>
    /// <remarks>
    /// ⚠️ <b>The question is "what did this turn add to the branch", not "what is dirty".</b> Those
    /// two are the same answer only if work stays uncommitted until the turn ends, and the rule in
    /// this project is the opposite: one commit per delivered item, written as the item lands. A
    /// session that committed cleanly therefore left nothing dirty, and was measured as having
    /// changed no files while its envelope named eight -- which reaches the supervisor as
    /// <c>claimed-but-unchanged</c>, the shape of a session caught claiming what it did not do.
    /// Measured on t0001-worker, 07/09/2026.
    ///
    /// <paramref name="since"/> is where HEAD was when the turn opened. Diffing against it catches
    /// committed and uncommitted work in one pass, because <c>git diff &lt;base&gt;</c> compares
    /// that commit with the working tree -- not with HEAD.
    ///
    /// ⚠️ An unknown or vanished base falls back to HEAD rather than failing. Refusing to measure
    /// would be worse than measuring less: the fallback is exactly the old behaviour, and it is
    /// reported, because <see cref="RepoReading.Since"/> then comes back null.
    /// </remarks>
    /// <param name="since">Where HEAD was when the turn opened, or null to measure the tree alone.</param>
    public RepoReading Read(string? since = null)
    {
        if (!Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")))
        {
            return RepoReading.Nothing;
        }

        var branch = Git("rev-parse --abbrev-ref HEAD").Trim();
        var head = Git("rev-parse --short HEAD").Trim();

        // A base that git cannot resolve is no base at all. Asking it here, rather than letting the
        // diff fail, is what keeps a bad marker from being reported as an empty turn.
        var baseCommit = string.IsNullOrWhiteSpace(since) || since == "unknown" || !Resolves(since)
            ? null
            : since.Trim();

        var files = new Dictionary<string, ChangedFile>(StringComparer.Ordinal);

        // Tracked changes carry line counts. Against the turn's base when there is one, so commits
        // made during the turn are counted; against HEAD when there is not.
        foreach (var line in Lines(Git($"diff --numstat {baseCommit ?? "HEAD"}")))
        {
            var parts = line.Split('\t');
            if (parts.Length < 3)
            {
                continue;
            }

            // "-" instead of a number means a binary file. Counting it as zero lines is honest:
            // the file is listed as changed, and no line count is invented for it.
            _ = int.TryParse(parts[0], out var added);
            _ = int.TryParse(parts[1], out var removed);
            files[parts[2]] = new ChangedFile(parts[2], added, removed);
        }

        // Untracked files have no diff against HEAD and would otherwise be invisible — which is
        // precisely where a new file that nobody mentioned would hide.
        foreach (var path in Lines(Git("ls-files --others --exclude-standard")))
        {
            if (files.ContainsKey(path))
            {
                continue;
            }

            var full = Path.Combine(paths.RepositoryRoot, path);
            var lines = 0;
            try
            {
                lines = File.ReadLines(full).Count();
            }
            catch (IOException)
            {
                // A file being written while the gate reads it is ordinary. It is still listed.
            }

            files[path] = new ChangedFile(path, lines, 0);
        }

        return new RepoReading(
            [.. files.Values],
            branch.Length == 0 ? "unknown" : branch,
            head.Length == 0 ? "unknown" : head,
            baseCommit);
    }

    /// <summary>Whether git can resolve this as a commit that is actually here.</summary>
    private bool Resolves(string commit) =>
        Shell.Run(
            "git",
            $"cat-file -e {commit.Trim()}^{{commit}}",
            paths.RepositoryRoot,
            TimeSpan.FromSeconds(30)) is { Ok: true };

    /// <summary>Files the envelope claims that git did not see change, and the other way round.</summary>
    /// <remarks>
    /// ⚠️ Comparison by path, normalised for slashes only. Nothing here tries to be clever about
    /// renames: an over-eager matcher that decides two paths are "the same file" would hide exactly
    /// the discrepancy this exists to surface.
    /// </remarks>
    public static (IReadOnlyList<string> ClaimedNotChanged, IReadOnlyList<string> ChangedNotClaimed) Compare(
        IReadOnlyList<string> claimed,
        RepoReading measured)
    {
        var said = claimed.Select(Normalise).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var did = measured.Files.Select(f => Normalise(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return (
            [.. said.Where(s => !did.Contains(s)).OrderBy(s => s, StringComparer.Ordinal)],
            [.. did.Where(d => !said.Contains(d)).OrderBy(s => s, StringComparer.Ordinal)]);
    }

    /// <remarks>
    /// ⚠️ Only a leading <c>./</c> comes off, never the dot characters themselves. Trimming those
    /// turned <c>.gitignore</c> into <c>gitignore</c>, so a dotfile that changed without being
    /// mentioned was reported under a name that does not exist on disk — and a flag naming a file
    /// nobody can find is a flag the supervisor learns to skip.
    /// </remarks>
    private static string Normalise(string path)
    {
        var forward = path.Replace('\\', '/').Trim();
        return forward.StartsWith("./", StringComparison.Ordinal) ? forward[2..] : forward;
    }

    private static IEnumerable<string> Lines(string output) =>
        output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private string Git(string arguments) =>
        Shell.Run("git", arguments, paths.RepositoryRoot, TimeSpan.FromMinutes(1)) is { Ok: true } ran
            ? ran.Output
            : string.Empty;
}
