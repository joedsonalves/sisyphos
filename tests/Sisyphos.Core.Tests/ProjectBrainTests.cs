using System.Diagnostics;

using Xunit;

using Sisyphos.Core.Brain;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>The brain of whatever project SISYPHOS was pointed at.</summary>
public sealed class ProjectBrainTests
{
    private static (string Root, ProjectBrain Brain) At(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(root);
        return (root, new ProjectBrain(new SisyphosPaths(root)));
    }

    [Fact]
    public void A_project_with_no_brain_gets_one_with_the_five_folders()
    {
        var (root, brain) = At("VACUON");

        Assert.Equal(VaultOrigin.Missing, brain.Locate().Origin);

        var made = brain.Ensure();

        Assert.Equal(VaultOrigin.ByName, made.Origin);
        Assert.Equal(Path.Combine(root, "VACUON-Vault"), made.Directory);
        Assert.True(File.Exists(Path.Combine(made.Directory, "00 INDEX.md")));

        foreach (var folder in new[] { "regras", "decisoes", "armadilhas", "medicoes", "sessoes" })
        {
            Assert.True(Directory.Exists(Path.Combine(made.Directory, folder)), folder);
        }
    }

    [Fact]
    public void A_vault_under_another_name_is_found_and_never_duplicated()
    {
        // ⚠️ The worst outcome available here is two vaults that both look right, each holding half
        // the notes: nothing is missing anywhere and nothing is complete either.
        var (root, brain) = At("NUTRICYCLE");
        var existing = Path.Combine(root, "brain-of-the-app");
        Directory.CreateDirectory(Path.Combine(existing, ".obsidian"));

        var found = brain.Ensure();

        Assert.Equal(VaultOrigin.ByObsidian, found.Origin);
        Assert.Equal(existing, found.Directory);
        Assert.False(Directory.Exists(Path.Combine(root, "NUTRICYCLE-Vault")));
    }

    [Fact]
    public void A_vault_belonging_to_something_vendored_deeper_in_is_not_adopted()
    {
        // Walking the whole tree would find a dependency's vault and start writing this project's
        // memory into it.
        var (root, brain) = At("BACURAL");
        Directory.CreateDirectory(Path.Combine(root, "vendor", "somelib", "TheirVault", ".obsidian"));

        Assert.Equal(VaultOrigin.Missing, brain.Locate().Origin);
    }

    [Fact]
    public void The_digest_is_the_map_and_not_the_contents()
    {
        // ⚠️ A whole vault poured into every briefing drowns everything else in the window, which
        // is how a session with a big memory ends up performing worse than one with none.
        var (_, brain) = At("SIMUCRON");
        var vault = brain.Ensure().Directory;

        File.WriteAllText(
            Path.Combine(vault, "decisoes", "Why the queue is in memory.md"),
            "# Why the queue is in memory\n\nA long note nobody should have to read to know it exists.");

        var digest = brain.Digest();

        Assert.Contains("BRAIN OF SIMUCRON", digest, StringComparison.Ordinal);
        Assert.Contains("Why the queue is in memory", digest, StringComparison.Ordinal);
        Assert.DoesNotContain("A long note nobody", digest, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_folder_does_not_take_up_room_in_the_map()
    {
        var (_, brain) = At("EDITEX");
        brain.Ensure();

        Assert.DoesNotContain("regras", brain.Digest(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_that_is_not_a_repository_is_told_so_plainly()
    {
        var (_, brain) = At("ANIMEMAKER");
        brain.Ensure();

        Assert.Equal(BackupStatus.NoRepository, brain.Backup());
        Assert.Contains("no cycle can commit", brain.BackupNotice(), StringComparison.Ordinal);
    }

    [Fact]
    public void Whether_the_brain_is_backed_up_is_asked_of_git_and_not_guessed()
    {
        // ⚠️ Asked of git rather than read out of .gitignore, because ignore rules compose across
        // files, negations and nested directories. A hand-rolled reader that gets it subtly wrong
        // tells the operator their brain is backed up when it is not, which is the one direction of
        // error that costs them everything.
        var (root, brain) = At("VACUON");
        var vault = brain.Ensure().Directory;
        Git(root, "init -q");

        Assert.Equal(BackupStatus.Tracked, brain.Backup());
        Assert.Contains("rides along", brain.BackupNotice(), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(root, ".gitignore"), $"/{Path.GetFileName(vault)}/\n");

        Assert.Equal(BackupStatus.Ignored, brain.Backup());
        Assert.Contains("no backup", brain.BackupNotice(), StringComparison.Ordinal);
    }

    private static void Git(string root, string arguments)
    {
        using var git = Process.Start(new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;

        git.WaitForExit(20_000);
    }
}
