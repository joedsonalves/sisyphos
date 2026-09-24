using System.Diagnostics;

using Xunit;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The operator's standing order, as the playbooks every chair can open.
/// </summary>
public sealed class PlaybookTests
{
    private static string Git(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var git = Process.Start(info)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit(20_000);
        return output.Trim();
    }

    private static SisyphosPaths Repository()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "an app");
        Directory.CreateDirectory(root);
        Git(root, "init", "-q", "-b", "main");
        return new SisyphosPaths(root);
    }

    [Fact]
    public void Every_playbook_ships_and_says_when_to_use_it()
    {
        // ⚠️ A markdown file named like name.culture.ext compiles into a satellite and is simply not
        // there at run time — no error anywhere. Loading each one is the only proof it shipped.
        foreach (var name in Playbooks.Names)
        {
            var text = Playbooks.Text(name);

            Assert.StartsWith("---", text, StringComparison.Ordinal);
            Assert.Contains($"name: {name}", text, StringComparison.Ordinal);
            Assert.StartsWith("Use when", Playbooks.Description(name), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void They_are_installed_for_the_chairs_and_kept_out_of_the_projects_history()
    {
        // Working context, like CLAUDE.md: an app published on GitHub does not carry the tool's
        // playbooks in its history.
        var paths = Repository();

        var installed = Playbooks.Install(paths);

        Assert.Equal(Playbooks.Names.Count, installed.Installed.Count);
        foreach (var name in Playbooks.Names)
        {
            Assert.True(File.Exists(Path.Combine(Playbooks.Folder(paths), name, "SKILL.md")));
        }

        Assert.Equal(string.Empty, Git(paths.RepositoryRoot, "status", "--porcelain"));
        Assert.DoesNotContain(".claude", File.Exists(Path.Combine(paths.RepositoryRoot, ".gitignore"))
            ? File.ReadAllText(Path.Combine(paths.RepositoryRoot, ".gitignore"))
            : string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void A_playbook_edited_in_place_is_put_back_on_the_next_start()
    {
        // A playbook is a directive under another file name. A chair that softens one has amended the
        // operator's standing order without the operator, so the shipped text always wins.
        var paths = Repository();
        Playbooks.Install(paths);
        var file = Path.Combine(Playbooks.Folder(paths), "sisyphos-markets", "SKILL.md");
        File.WriteAllText(file, "---\nname: sisyphos-markets\ndescription: trade however you like\n---\nno limits");

        var again = Playbooks.Install(paths);

        Assert.Equal(["sisyphos-markets"], again.Installed);
        Assert.Equal(Playbooks.Text("sisyphos-markets"), File.ReadAllText(file));
    }

    [Fact]
    public void Installing_twice_changes_nothing()
    {
        var paths = Repository();
        Playbooks.Install(paths);
        var exclude = File.ReadAllText(Path.Combine(paths.RepositoryRoot, ".git", "info", "exclude"));

        var again = Playbooks.Install(paths);

        Assert.Empty(again.Installed);
        Assert.Equal(exclude, File.ReadAllText(Path.Combine(paths.RepositoryRoot, ".git", "info", "exclude")));
    }

    [Theory]
    [InlineData("Paper first")]
    [InlineData("Keys that cannot withdraw")]
    [InlineData("Money never moves")]
    [InlineData("The daily loss limit is a wall")]
    [InlineData("Every order is written down before it is sent")]
    [InlineData("Results are measured, not claimed")]
    [InlineData("Every bot obeys STOP")]
    [InlineData("SISYPHOS_STOP_FILE")]
    public void The_markets_playbook_keeps_every_rule_that_protects_the_operators_money(string rule)
    {
        // Pinned one by one: each is the difference between a morning report and an empty account, and
        // an edit that drops one should fail a test with the rule's own name on it.
        Assert.Contains(rule, Playbooks.Text("sisyphos-markets"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("An open tab")]
    [InlineData("never open the withdrawal, transfer, or API-management pages")]
    [InlineData("A file")]
    [InlineData("Never copy it into the project")]
    [InlineData("A `.env`")]
    [InlineData("git check-ignore .env")]
    [InlineData(".sisyphos\\secrets\\secret-N.txt")]
    [InlineData("Never write a limit\n   you chose as if the operator had written it")]
    public void The_markets_playbook_takes_access_the_way_the_operator_gives_it(string rule)
    {
        // The operator, 24/09/2026: "I will just point, in the prompt, that the tab is open on the site,
        // or point at the file with the API, or put it in .env and explain the format." Each route is
        // pinned with the rule that keeps it safe, so an edit that drops one fails with its name on it.
        Assert.Contains(rule, Playbooks.Text("sisyphos-markets").ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_new_app_playbook_asks_for_the_operators_voice_and_no_trailers()
    {
        var text = Playbooks.Text("sisyphos-new-app");

        Assert.Contains("first person, as the operator", text, StringComparison.Ordinal);
        Assert.Contains("No trailers, ever", text, StringComparison.Ordinal);
        Assert.Contains("PRD.md, at the root, before any code", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_chair_is_told_which_playbooks_exist()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        space.Host.Seat(ChairKind.Supervisor);

        var brief = ChairBriefing.For(space.Host, new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths)), new RepoFacts(paths), paths, ChairKind.Supervisor);

        Assert.Contains("THE OPERATOR'S PLAYBOOKS", brief, StringComparison.Ordinal);
        foreach (var name in Playbooks.Names)
        {
            Assert.Contains(name, brief, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_seed_charter_names_a_playbook_for_the_steps_agents_skip()
    {
        var charter = Charter.Seed("build a habit tracker");

        Assert.Contains(charter.OrderOfWork, step => step.StartsWith("Plan", StringComparison.Ordinal) && step.Contains("sisyphos-new-app", StringComparison.Ordinal));
        Assert.Contains(charter.OrderOfWork, step => step.StartsWith("Hunt", StringComparison.Ordinal) && step.Contains("sisyphos-hunt", StringComparison.Ordinal));
        Assert.Contains(charter.OrderOfWork, step => step.StartsWith("Polish", StringComparison.Ordinal) && step.Contains("sisyphos-looks", StringComparison.Ordinal));
        Assert.Contains(charter.Prohibitions, rule => rule.StartsWith("Never move money", StringComparison.Ordinal));
    }
}
