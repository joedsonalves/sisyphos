using System.Text.Json.Nodes;

using Xunit;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The picker that eats the first briefing.
/// </summary>
/// <remarks>
/// ⚠️ Seen on 07/09/2026, opening a chair in a folder Claude Code had never seen: the window
/// appeared, the title was right, and inside it was "Is this a project you trust?" with "No, exit"
/// highlighted — not a prompt. Every reading said the launch worked.
/// </remarks>
public sealed class FolderTrustTests
{
    private static string Home(TestWorkspace space)
    {
        var home = Path.Combine(space.Root, "profile");
        Directory.CreateDirectory(home);
        return home;
    }

    [Fact]
    public void The_key_is_written_in_the_shape_claude_code_reads()
    {
        // ⚠️ Forward slashes, no trailing separator — the shape of all 32 entries in the operator's
        // own config. A key written with backslashes lands beside the real entry instead of on it,
        // and it fails in the silent direction: the config says trusted and the picker still shows.
        Assert.Equal("C:/JOEDSON/a project", FolderTrust.KeyFor(@"C:\JOEDSON\a project"));
        Assert.Equal("C:/JOEDSON/a project", FolderTrust.KeyFor(@"C:\JOEDSON\a project\"));
        Assert.Equal("C:/", FolderTrust.KeyFor(@"C:\"));
    }

    [Fact]
    public void A_folder_claude_code_has_never_seen_reads_as_not_trusted()
    {
        using var space = TestWorkspace.Create();
        var trust = new FolderTrust(Home(space));

        File.WriteAllText(trust.ConfigFile, """{"projects":{"C:/somewhere/else":{"hasTrustDialogAccepted":true}}}""");

        var check = trust.Check(space.Host.Paths.RepositoryRoot);

        Assert.Equal(TrustState.NotTrusted, check.State);
        Assert.Contains("No, exit", check.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void Granting_writes_the_one_key_and_leaves_the_rest_of_the_operators_config_alone()
    {
        // ⚠️ That file is the operator's, not ours: every Claude Code session on the machine reads
        // it. Rewriting it carelessly would break all of them at once.
        using var space = TestWorkspace.Create();
        var trust = new FolderTrust(Home(space));
        File.WriteAllText(
            trust.ConfigFile,
            """
            {
              "numStartups": 41,
              "mcpServers": { "something": { "command": "node" } },
              "projects": { "C:/somewhere/else": { "hasTrustDialogAccepted": true, "allowedTools": ["Bash"] } }
            }
            """);

        var granted = trust.Grant(space.Host.Paths.RepositoryRoot, "the test", "because the test says so");

        Assert.True(granted.Trusted);

        var config = JsonNode.Parse(File.ReadAllText(trust.ConfigFile))!;
        Assert.Equal(41, config["numStartups"]!.GetValue<int>());
        Assert.Equal("node", config["mcpServers"]!["something"]!["command"]!.GetValue<string>());
        Assert.Equal("Bash", config["projects"]!["C:/somewhere/else"]!["allowedTools"]![0]!.GetValue<string>());
        Assert.True(config["projects"]![granted.Key]!["hasTrustDialogAccepted"]!.GetValue<bool>());
    }

    [Fact]
    public void A_grant_says_who_asked_and_why()
    {
        using var space = TestWorkspace.Create();
        var root = space.Host.Paths.RepositoryRoot;

        new FolderTrust(Home(space)).Grant(root, "the operator, at the command line", "pointed the pair here");

        Assert.Contains(
            "pointed the pair here",
            File.ReadAllText(FolderTrust.AuditFile(root)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_grant_with_no_reason_is_refused_because_the_record_would_be_useless()
    {
        using var space = TestWorkspace.Create();

        Assert.Throws<ArgumentException>(() =>
            new FolderTrust(Home(space)).Grant(space.Host.Paths.RepositoryRoot, "somebody", "   "));
    }

    [Fact]
    public void A_config_that_cannot_be_read_is_unknown_and_unknown_does_not_open_a_chair()
    {
        // Fails closed, like every other direction here. "Probably fine" opens a window that eats
        // the briefing.
        using var space = TestWorkspace.Create();
        var trust = new FolderTrust(Home(space));
        File.WriteAllText(trust.ConfigFile, "{ this is not json");

        var check = trust.Check(space.Host.Paths.RepositoryRoot);

        Assert.Equal(TrustState.Unknown, check.State);
        Assert.False(check.Trusted);
    }

    [Fact]
    public void An_untrusted_folder_stops_the_launch_before_anything_is_started()
    {
        using var space = TestWorkspace.Create();
        var windows = new FakeWindows();
        var launcher = new PairLauncher(
            space.Host,
            windows,
            new ChairLaunchPlanner(space.Host.Paths),
            space.Trust(trusted: false));

        var result = launcher.Open(ChairKind.Worker, new Dictionary<string, string>());

        Assert.Equal(LaunchOutcome.FolderNotTrusted, result.Outcome);
        Assert.Empty(windows.Launched);
        Assert.Empty(windows.OnScreen);

        // ⚠️ And no launcher file, because that file carries the bridge token in clear text. A
        // refused launch that still wrote one would leave the token on disk for a window that was
        // never opened.
        Assert.False(File.Exists(result.Plan.LauncherPath));
    }

    [Fact]
    public void Retrying_a_refused_launch_does_not_burn_another_session()
    {
        // Otherwise an operator who runs `open` three times before granting trust gets a successor
        // called #4 on the first window that actually opens.
        using var space = TestWorkspace.Create();
        var windows = new FakeWindows();
        var launcher = new PairLauncher(
            space.Host,
            windows,
            new ChairLaunchPlanner(space.Host.Paths),
            space.Trust(trusted: false));

        launcher.Open(ChairKind.Worker, new Dictionary<string, string>());
        var again = launcher.Open(ChairKind.Worker, new Dictionary<string, string>());

        Assert.Equal("worker-1", again.Session.Id);
    }

    [Fact]
    public void Granting_it_lets_the_same_launch_through()
    {
        using var space = TestWorkspace.Create();
        var windows = new FakeWindows();
        var trust = space.Trust(trusted: false);
        var launcher = new PairLauncher(space.Host, windows, new ChairLaunchPlanner(space.Host.Paths), trust);

        Assert.Equal(LaunchOutcome.FolderNotTrusted, launcher.Open(ChairKind.Worker, new Dictionary<string, string>()).Outcome);

        trust.Grant(space.Host.Paths.RepositoryRoot, "the test", "the operator answered the question");

        Assert.True(launcher.Open(ChairKind.Worker, new Dictionary<string, string>()).Opened);
    }
}
