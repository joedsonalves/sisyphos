namespace Sisyphos.Core.Workspace;

/// <summary>
/// Every path the tool writes to, derived from one anchor: the repository root.
/// </summary>
/// <remarks>
/// The anchor carries more than it looks. Both chairs are launched <i>in the repository SISYPHOS
/// is working on</i>, so "where is the repo" and "where does a session start" are the same
/// question, and deriving them from one value is what keeps them from drifting apart.
/// </remarks>
public sealed class SisyphosPaths
{
    public SisyphosPaths(string repositoryRoot)
    {
        RepositoryRoot = Path.GetFullPath(repositoryRoot);
        StateRoot = Path.Combine(RepositoryRoot, ".sisyphos");
    }

    /// <summary>Working directory of both chairs, and the root the watch counts changes under.</summary>
    public string RepositoryRoot { get; }

    /// <summary>Machine-local state. Git-ignored: it holds transcripts, tokens and screenshots.</summary>
    public string StateRoot { get; }

    /// <summary>What each session handed to its successor, per chair.</summary>
    public string ChairsDirectory => Path.Combine(StateRoot, "chairs");

    /// <summary>One file per closed turn: the envelope as written, and the gate reading beside it.</summary>
    public string TurnsDirectory => Path.Combine(StateRoot, "turns");

    /// <summary>
    /// The generated <c>.cmd</c> that opens a chair.
    /// </summary>
    /// <remarks>
    /// ⚠️ Each of these carries the bridge token in clear text on disk, which is why it lives
    /// under the git-ignored state root and is deleted when the chair closes.
    ///
    /// It is a file rather than a command line because the probe measured that
    /// <c>ProcessStartInfo.Environment</c> never reaches the session — <c>wt.exe -w new</c> hands
    /// the window to a <c>WindowsTerminal.exe</c> that was already running — and because the
    /// alternative pushes a token and a path containing spaces through two layers of shell
    /// quoting, on a machine whose project folder is called "MEU PROJETOS - PROGRAMAS".
    /// </remarks>
    public string LaunchDirectory => Path.Combine(StateRoot, "launch");

    /// <summary>The Charter of Delegation in force, as the operator last saved it.</summary>
    /// <remarks>
    /// Markdown rather than JSON because two of its three readers are people — the operator in the
    /// window, and whoever opens the repository — and the third is a language model that reads
    /// prose better than it reads a schema. It is the one file here that is written to be read.
    /// </remarks>
    public string CharterFile => Path.Combine(StateRoot, "charter.md");

    /// <summary>Paths that force the triage ladder up when a turn touches them.</summary>
    public string SensitiveFile => Path.Combine(StateRoot, "sensitive.json");

    /// <summary>Which buttons an agent may invoke by itself. Absent means none.</summary>
    public string AllowlistFile => Path.Combine(StateRoot, "allowlist.json");

    /// <summary>The ceiling each chair rotates at, and which model pays for which rung.</summary>
    /// <remarks>
    /// Absent means the built-in defaults, which is the ordinary case. Present and unreadable is
    /// refused rather than ignored: see <c>PairConfig</c> for why that direction is the safe one.
    /// </remarks>
    public string PairFile => Path.Combine(StateRoot, "pair.json");

    /// <summary>Port and token of the running bridge. Its absence means nothing is running.</summary>
    public string BridgeHandshakeFile => Path.Combine(StateRoot, "bridge.json");

    /// <summary>The operator's long memory of the product. Read by people, not written by the pair.</summary>
    public string VaultDirectory => Path.Combine(RepositoryRoot, "SISYPHOS-Vault");

    public string ChairFile(ChairFolderName chair) =>
        Path.Combine(ChairsDirectory, chair.Value + ".json");

    public string TurnFile(string turnId) => Path.Combine(TurnsDirectory, turnId + ".json");

    public string LauncherFile(string sessionId) =>
        Path.Combine(LaunchDirectory, sessionId + ".cmd");

    /// <summary>Whether a pair has ever sat here: some chair has a record on disk.</summary>
    /// <remarks>
    /// What separates a project SISYPHOS is resuming from one it is starting, and the defaults that
    /// are right for a new one are not always right for an old one — a project that has been pushing
    /// for weeks must not start opening pull requests because a restart found no choice written down.
    /// </remarks>
    public bool PairHasSatHere =>
        Directory.Exists(ChairsDirectory) && Directory.EnumerateFiles(ChairsDirectory, "*.json").Any();

    public void EnsureCreated()
    {
        Directory.CreateDirectory(ChairsDirectory);
        Directory.CreateDirectory(TurnsDirectory);
        Directory.CreateDirectory(LaunchDirectory);
    }

    /// <summary>
    /// Walks up from <paramref name="start"/> looking for the repository being worked on. Falls
    /// back to <paramref name="start"/> so the tool still runs outside a git checkout.
    /// </summary>
    public static SisyphosPaths Discover(string start)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(start));
        for (var probe = dir; probe is not null; probe = probe.Parent)
        {
            if (Directory.Exists(Path.Combine(probe.FullName, ".git")) ||
                Directory.Exists(Path.Combine(probe.FullName, ".sisyphos")))
            {
                return new SisyphosPaths(probe.FullName);
            }
        }

        return new SisyphosPaths(dir.FullName);
    }
}

/// <summary>
/// A chair name that is safe to use as a file name.
/// </summary>
/// <remarks>
/// A wrapper rather than a plain string because this value also reaches a shell as part of a
/// window title, and the title is the only part of the launch command line that can carry text
/// from outside the tool. The filter lives at the type, not at each call site, so there is one
/// place to read to know what can get through.
/// </remarks>
public readonly record struct ChairFolderName
{
    private ChairFolderName(string value) => Value = value;

    public string Value { get; }

    public static ChairFolderName From(string raw)
    {
        var kept = new string([.. raw.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')]);
        return kept.Length == 0
            ? throw new ArgumentException("A chair name has to keep at least one usable character.", nameof(raw))
            : new ChairFolderName(kept.ToLowerInvariant());
    }
}
