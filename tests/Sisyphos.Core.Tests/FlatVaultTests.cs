using Xunit;

using Sisyphos.Core.Brain;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A vault with no subfolders is an ordinary Obsidian vault, and its notes have to reach the map.
/// </summary>
/// <remarks>
/// ⚠️ Measured on EMBERWAKE, 09/09/2026, before this was fixed: sixteen notes holding the entire
/// design of the game sat at the top of the vault, and <c>sisyphos brain</c> printed the heading,
/// the instruction to read the note covering the area about to be touched, and then nothing at all.
/// The failure was silent in the worst direction — the digest looked like a digest, so the pair
/// would have opened its first turn on that project believing it had no memory to consult.
/// </remarks>
public sealed class FlatVaultTests
{
    private static (ProjectBrain Brain, string Vault) At(string project, params string[] notes)
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), project);
        var vault = Path.Combine(root, $"{project.ToUpperInvariant()}-Vault");
        Directory.CreateDirectory(vault);

        foreach (var note in notes)
        {
            File.WriteAllText(Path.Combine(vault, note + ".md"), $"# {note}");
        }

        return (new ProjectBrain(new SisyphosPaths(root)), vault);
    }

    [Fact]
    public void Notes_loose_at_the_top_of_the_vault_reach_the_map()
    {
        var (brain, _) = At("EMBERWAKE", "02-Loop-Central", "07-Direcao-Arte", "09-Escopo-MVP");

        var map = brain.Digest();

        Assert.Contains("02-Loop-Central", map);
        Assert.Contains("07-Direcao-Arte", map);
        Assert.Contains("09-Escopo-MVP", map);
    }

    [Fact]
    public void They_are_counted_so_a_map_that_lists_none_is_visibly_a_map_of_nothing()
    {
        var (brain, _) = At("EMBERWAKE", "01-Sumario", "02-Loop");

        Assert.Contains("(2)", brain.Digest());
    }

    /// <remarks>
    /// Ordinal, like the foldered notes, because these vaults are numbered by hand and the operator
    /// numbered them in the order they want them read.
    /// </remarks>
    [Fact]
    public void They_come_out_in_the_order_the_operator_numbered_them()
    {
        var (brain, _) = At("EMBERWAKE", "09-Escopo", "02-Loop", "15-Inventario");

        var map = brain.Digest();

        Assert.True(map.IndexOf("02-Loop", StringComparison.Ordinal) < map.IndexOf("09-Escopo", StringComparison.Ordinal));
        Assert.True(map.IndexOf("09-Escopo", StringComparison.Ordinal) < map.IndexOf("15-Inventario", StringComparison.Ordinal));
    }

    [Fact]
    public void A_vault_with_both_loose_and_foldered_notes_shows_all_of_them()
    {
        var (brain, vault) = At("MIXED", "00-Indice");
        Directory.CreateDirectory(Path.Combine(vault, "armadilhas"));
        File.WriteAllText(Path.Combine(vault, "armadilhas", "o gate cego.md"), "# o gate cego");

        var map = brain.Digest();

        Assert.Contains("00-Indice", map);
        Assert.Contains("o gate cego", map);
        Assert.Contains("armadilhas", map);
    }

    /// <remarks>
    /// The loose notes come first because a numbered vault puts its index at the top, and an index
    /// listed after five folders is one the session has already stopped reading.
    /// </remarks>
    [Fact]
    public void The_loose_notes_are_listed_before_the_folders()
    {
        var (brain, vault) = At("MIXED", "00-Indice");
        Directory.CreateDirectory(Path.Combine(vault, "armadilhas"));
        File.WriteAllText(Path.Combine(vault, "armadilhas", "uma nota.md"), "# uma nota");

        var map = brain.Digest();

        Assert.True(map.IndexOf("00-Indice", StringComparison.Ordinal) < map.IndexOf("armadilhas", StringComparison.Ordinal));
    }

    [Fact]
    public void A_vault_that_is_only_folders_still_reads_the_way_it_always_did()
    {
        var (brain, vault) = At("SISYPHOS");
        Directory.CreateDirectory(Path.Combine(vault, "decisoes"));
        File.WriteAllText(Path.Combine(vault, "decisoes", "uma decisao.md"), "# uma decisao");

        var map = brain.Digest();

        Assert.Contains("decisoes (1)", map);
        Assert.Contains("uma decisao", map);
    }
}
