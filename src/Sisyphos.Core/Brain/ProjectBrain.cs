using System.Diagnostics;
using System.Text;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Brain;

/// <summary>How the vault was found, which decides what the tool is allowed to do next.</summary>
public enum VaultOrigin
{
    /// <summary>Named after the project, where it was expected.</summary>
    ByName,

    /// <summary>Found by its <c>.obsidian</c> folder under another name.</summary>
    ByObsidian,

    /// <summary>There is none yet.</summary>
    Missing,
}

/// <summary>Whether the pointed repository keeps the vault out of git.</summary>
public enum BackupStatus
{
    /// <summary>Git-ignored there. It has no backup, and the operator has to be told once.</summary>
    Ignored,

    /// <summary>Tracked there. It rides along in the cycle's commits.</summary>
    Tracked,

    /// <summary>Not a git repository at all.</summary>
    NoRepository,
}

/// <param name="Directory">Where the vault is, or where it would be.</param>
/// <param name="Origin">How it was found.</param>
public sealed record VaultLocation(string Directory, VaultOrigin Origin);

/// <summary>
/// The brain of the project SISYPHOS was pointed at.
/// </summary>
/// <remarks>
/// The pair has the same freedom over the pointed project's vault as over its code: read at the
/// start of a turn, write in the same delivery. Working on SISYPHOS itself is the case where the
/// two coincide — not the general case.
///
/// ⚠️ <b>Never create a second vault beside one that already holds the memory.</b> If a vault
/// exists under another name it is found by its <c>.obsidian</c> folder and used. Two vaults that
/// both look right, each getting half the notes, is the worst outcome available here: nothing is
/// missing anywhere, and nothing is complete either.
///
/// ⚠️ <b>Writing here is writing in the operator's folder.</b> SISYPHOS respects the target's
/// <c>.gitignore</c> and never edits it. Whether the brain has a backup is the target repository's
/// decision, made by its owner, and the tool's job is to say which case it is — once — rather than
/// to quietly pick.
/// </remarks>
public sealed class ProjectBrain(SisyphosPaths paths)
{
    private static readonly string[] Folders = ["regras", "decisoes", "armadilhas", "medicoes", "sessoes"];

    public string ProjectName => new DirectoryInfo(paths.RepositoryRoot).Name;

    /// <summary>Finds the vault, without creating anything.</summary>
    public VaultLocation Locate()
    {
        var expected = Path.Combine(paths.RepositoryRoot, $"{ProjectName.ToUpperInvariant()}-Vault");
        if (Directory.Exists(expected))
        {
            return new VaultLocation(expected, VaultOrigin.ByName);
        }

        // Only one level down, and only directories that carry an .obsidian folder. Walking the
        // whole tree would find a vault belonging to something vendored inside this repository,
        // and start writing this project's memory into a dependency's.
        foreach (var candidate in Directory.EnumerateDirectories(paths.RepositoryRoot))
        {
            if (Directory.Exists(Path.Combine(candidate, ".obsidian")))
            {
                return new VaultLocation(candidate, VaultOrigin.ByObsidian);
            }
        }

        return new VaultLocation(expected, VaultOrigin.Missing);
    }

    /// <summary>Creates the vault skeleton if there is none. Returns where it is.</summary>
    public VaultLocation Ensure()
    {
        var found = Locate();
        if (found.Origin is not VaultOrigin.Missing)
        {
            return found;
        }

        Directory.CreateDirectory(found.Directory);
        foreach (var folder in Folders)
        {
            Directory.CreateDirectory(Path.Combine(found.Directory, folder));
        }

        File.WriteAllText(Path.Combine(found.Directory, "00 INDEX.md"), Index(), new UTF8Encoding(false));
        return found with { Origin = VaultOrigin.ByName };
    }

    /// <summary>
    /// The map of the brain: enough to know a note exists and which one to open.
    /// </summary>
    /// <remarks>
    /// ⚠️ The map, never the contents. A whole vault poured into every briefing drowns everything
    /// else in the window, which is the failure mode that makes a session with a big memory perform
    /// worse than one with none.
    /// </remarks>
    public string Digest()
    {
        var vault = Locate();
        if (vault.Origin is VaultOrigin.Missing)
        {
            return $"No brain for {ProjectName} yet. The first session creates it.";
        }

        var map = new StringBuilder();
        map.AppendLine($"=== BRAIN OF {ProjectName} ({Path.GetFileName(vault.Directory)}) ===");
        map.AppendLine("Read the note that covers what you are about to touch. Update it in the same delivery.");
        map.AppendLine();

        // ⚠️ The notes sitting loose at the top of the vault, BEFORE the foldered ones. A vault
        // with no subfolders at all is an ordinary Obsidian vault, and until this was here the map
        // of one came out empty — the heading, the instruction to read the note covering the area,
        // and then nothing. Measured on EMBERWAKE, 09/09/2026: sixteen notes holding the entire
        // design of the game, and `sisyphos brain` listed none of them. The pair would have opened
        // its first turn believing the project had no memory to consult.
        var loose = Directory.GetFiles(vault.Directory, "*.md")
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        if (loose.Length > 0)
        {
            map.AppendLine($"--- {Path.GetFileName(vault.Directory)} ({loose.Length}) ---");
            foreach (var note in loose)
            {
                map.AppendLine($"  - {note}");
            }

            map.AppendLine();
        }

        foreach (var folder in Directory.EnumerateDirectories(vault.Directory).OrderBy(d => d, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(folder);
            if (name.StartsWith('.'))
            {
                continue;
            }

            var notes = Directory.GetFiles(folder, "*.md").Select(Path.GetFileNameWithoutExtension).ToArray();
            if (notes.Length == 0)
            {
                continue;
            }

            map.AppendLine($"--- {name} ({notes.Length}) ---");
            foreach (var note in notes.OrderBy(n => n, StringComparer.Ordinal))
            {
                map.AppendLine($"  - {note}");
            }

            map.AppendLine();
        }

        return map.ToString();
    }

    /// <summary>Asks git whether the target repository keeps the vault out of version control.</summary>
    /// <remarks>
    /// Asked of git rather than read out of <c>.gitignore</c>, because ignore rules compose across
    /// files, negations and nested directories, and a hand-rolled reader that gets it subtly wrong
    /// would tell the operator their brain is backed up when it is not — the one direction of error
    /// that costs them everything.
    /// </remarks>
    public BackupStatus Backup()
    {
        var vault = Locate();

        if (!Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")))
        {
            return BackupStatus.NoRepository;
        }

        try
        {
            using var git = Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                Arguments = $"check-ignore -q \"{vault.Directory}\"",
                WorkingDirectory = paths.RepositoryRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (git is null)
            {
                return BackupStatus.NoRepository;
            }

            git.WaitForExit(10_000);

            // check-ignore exits 0 when the path IS ignored, 1 when it is not.
            return git.ExitCode == 0 ? BackupStatus.Ignored : BackupStatus.Tracked;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return BackupStatus.NoRepository;
        }
    }

    /// <summary>What to tell the operator, once, the first time the pair touches this brain.</summary>
    public string BackupNotice() => Backup() switch
    {
        BackupStatus.Ignored =>
            $"The brain of {ProjectName} is git-ignored in that repository, so it has no backup " +
            "anywhere. That is its owner's call and SISYPHOS will not change it — but a loop that " +
            "runs all night produces memory faster than a single copy on one disk deserves.",

        BackupStatus.Tracked =>
            $"The brain of {ProjectName} is tracked by git there, so it rides along in the cycle's " +
            "commits and is pushed with them.",

        _ =>
            $"{ProjectName} is not a git repository, so nothing here is backed up and no cycle can " +
            "commit. That is worth fixing before leaving the pair alone with it.",
    };

    private string Index() =>
        $"""
        # {ProjectName} — brain

        Long memory of this project: why each decision, each trap with the symptom it produces, and
        each number with the method that measured it.

        **Consulted at the start of every session. Updated in the same delivery that touched the area.**

        Created by SISYPHOS on {DateTime.Now:yyyy-MM-dd}.

        | Folder | What lives there |
        |---|---|
        | `regras/` | What is not traded away for convenience |
        | `decisoes/` | A choice with a cost, **with the rejected alternative named** |
        | `armadilhas/` | A mistake that compiles, passes the tests, and lies |
        | `medicoes/` | A number, **with its method**. Without the method it is not a measurement, it is a memory |
        | `sessoes/` | What happened in each working session |

        """;
}
