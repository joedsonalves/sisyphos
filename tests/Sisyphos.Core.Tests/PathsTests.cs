using Xunit;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

public sealed class PathsTests
{
    [Fact]
    public void Everything_hangs_off_the_repository_root()
    {
        // One anchor, because "where is the repo" and "where does a session start" are the same
        // question — both chairs are launched in the repository being worked on.
        var paths = new SisyphosPaths(Path.Combine(Path.GetTempPath(), "MEU PROJETOS", "SISYPHOS"));

        Assert.Equal(Path.Combine(paths.RepositoryRoot, ".sisyphos"), paths.StateRoot);
        Assert.StartsWith(paths.StateRoot, paths.ChairsDirectory, StringComparison.Ordinal);
        Assert.StartsWith(paths.StateRoot, paths.TurnsDirectory, StringComparison.Ordinal);
        Assert.StartsWith(paths.StateRoot, paths.LaunchDirectory, StringComparison.Ordinal);
        Assert.StartsWith(paths.StateRoot, paths.CharterFile, StringComparison.Ordinal);

        // The vault is the operator's, not the tool's state. It sits in the repository and is
        // git-ignored there for its own reason.
        Assert.Equal(Path.Combine(paths.RepositoryRoot, "SISYPHOS-Vault"), paths.VaultDirectory);
    }

    [Fact]
    public void A_launcher_is_named_after_the_session_it_opens()
    {
        var paths = new SisyphosPaths(Path.Combine(Path.GetTempPath(), "root"));

        Assert.Equal(Path.Combine(paths.LaunchDirectory, "worker-3.cmd"), paths.LauncherFile("worker-3"));
    }

    [Fact]
    public void Discovery_walks_up_to_the_checkout()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        var deep = Path.Combine(root, "src", "Sisyphos.Core", "Pair");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        Directory.CreateDirectory(deep);

        try
        {
            Assert.Equal(Path.GetFullPath(root), SisyphosPaths.Discover(deep).RepositoryRoot);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Discovery_outside_a_checkout_falls_back_to_where_it_started()
    {
        // The tool still has to run somewhere that is not a git repository — that is an ordinary
        // first launch, not an error worth throwing at the operator.
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Assert.Equal(Path.GetFullPath(root), SisyphosPaths.Discover(root).RepositoryRoot);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Worker", "worker")]
    [InlineData("worker #2 & \"; start calc.exe", "worker2startcalcexe")]
    [InlineData("super-visor_1", "super-visor_1")]
    public void A_chair_name_keeps_only_what_a_shell_cannot_misread(string raw, string expected)
    {
        // ⚠️ Inherited from RolloutLoud, and it weighs more here: the title is the only part of the
        // launch command line that can carry text from outside, and it is also what identifies the
        // chair on screen. cmd.exe has no escape worth trusting for the rest.
        Assert.Equal(expected, ChairFolderName.From(raw).Value);
    }

    [Fact]
    public void A_chair_name_with_nothing_usable_left_is_refused_rather_than_emptied()
    {
        // An empty name would produce ".json" in the chairs folder — a file that exists, is
        // written to, and belongs to no chair.
        Assert.Throws<ArgumentException>(() => ChairFolderName.From("!!! ??? ***"));
    }

    [Fact]
    public void The_state_directories_are_created_before_anything_writes_to_them()
    {
        using var space = TestWorkspace.Create();

        Assert.True(Directory.Exists(space.Host.Paths.ChairsDirectory));
        Assert.True(Directory.Exists(space.Host.Paths.TurnsDirectory));
        Assert.True(Directory.Exists(space.Host.Paths.LaunchDirectory));
    }
}
