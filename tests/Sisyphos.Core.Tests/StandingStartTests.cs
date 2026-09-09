using System.Text.Json;

using Xunit;

using Sisyphos.Core.Buttons;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// One act that makes a folder ready for a pair, and never undoes what is already there.
/// </summary>
public sealed class StandingStartTests
{
    private static SisyphosPaths At()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "a project");
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    /// <summary>Trust is a real Claude Code config, so the test gets a throwaway home for one.</summary>
    private static StandingStart Over(SisyphosPaths paths)
    {
        var home = Path.Combine(paths.RepositoryRoot, "fake-home");
        Directory.CreateDirectory(home);
        return new StandingStart(paths, new FolderTrust(home));
    }

    [Fact]
    public void A_bare_folder_comes_out_ready_in_one_act()
    {
        var paths = At();

        var steps = Over(paths).Prepare("finish the project");

        Assert.True(new CharterStore(paths).Read().Exists);
        Assert.True(File.Exists(paths.PairFile));
        Assert.True(File.Exists(paths.AllowlistFile));
        Assert.All(steps, s => Assert.False(string.IsNullOrWhiteSpace(s.Says)));
    }

    /// <remarks>
    /// ⚠️ The one that matters most. A charter in force may be one a supervisor rewrote over several
    /// cycles, and replacing it with the sentence typed at a restart would quietly undo all of it —
    /// silently, since the pair would simply carry on against a different delegation.
    /// </remarks>
    [Fact]
    public void A_charter_already_in_force_is_never_replaced_by_a_restart()
    {
        var paths = At();
        new CharterStore(paths).EnsureSeeded("the objective the supervisor has been refining");

        var steps = Over(paths).Prepare("something careless I typed at 3am");

        Assert.Contains("the objective the supervisor has been refining", new CharterStore(paths).Read().Charter!.Objective);
        Assert.False(steps.Single(s => s.Name == "charter").Done);
    }

    [Fact]
    public void A_pair_config_already_set_is_left_alone()
    {
        var paths = At();
        new PairConfig(new Handoff.Ceilings(350_000, 350_000), Triage.ModelPlan.Default).Write(paths);

        var steps = Over(paths).Prepare("finish the project");

        Assert.Equal(350_000, PairConfig.Read(paths).Ceilings.Supervisor);
        Assert.False(steps.Single(s => s.Name == "pair").Done);
    }

    [Fact]
    public void Running_it_twice_changes_nothing_the_second_time()
    {
        var paths = At();
        var start = Over(paths);

        start.Prepare("finish the project");
        var again = start.Prepare("finish the project");

        Assert.All(again, s => Assert.False(s.Done));
    }

    [Fact]
    public void With_no_objective_and_no_charter_it_seeds_nothing_rather_than_seeding_an_empty_one()
    {
        var paths = At();

        Over(paths).Prepare(string.Empty);

        Assert.False(new CharterStore(paths).Read().Exists);
    }

    [Fact]
    public void Asking_to_be_asked_leaves_the_buttons_waiting_for_a_person()
    {
        var paths = At();

        Over(paths).Prepare("finish the project", handsOff: false);

        Assert.False(File.Exists(paths.AllowlistFile));
        Assert.False(ButtonAllowlist.Load(paths).Check("dotnet build").Allowed);
    }

    /// <remarks>
    /// ⚠️ The allowlist refuses a bare '*' on purpose. Writing '.*' would produce the same effect
    /// through the regex while leaving the check standing — an agent taking its own brakes off with
    /// the brake still bolted on. The breadth is spelled out so that widening it is an edit somebody
    /// can read.
    /// </remarks>
    [Fact]
    public void The_standing_allowlist_never_smuggles_allow_everything_past_the_check()
    {
        Assert.DoesNotContain(StandingStart.StandingAllowlist, rule => rule is "*" or ".*" or "^.*$" or "^.*");
    }

    [Fact]
    public void The_commands_a_build_actually_needs_are_allowed()
    {
        var paths = At();
        Over(paths).Prepare("finish the project");

        var allowed = ButtonAllowlist.Load(paths);

        foreach (var command in new[] { "dotnet build", "npm test", "git commit -m x", "gh pr create", "adb devices" })
        {
            Assert.True(allowed.Check(command).Allowed, command);
        }
    }

    /// <remarks>
    /// I4 is immutable and not something an allowlist may soften. The rule is written to exclude
    /// these rather than to include everything under `git`.
    /// </remarks>
    [Fact]
    public void The_history_rewriting_git_commands_stay_out_even_though_git_is_allowed()
    {
        var paths = At();
        Over(paths).Prepare("finish the project");

        var allowed = ButtonAllowlist.Load(paths);

        foreach (var refused in new[] { "git push --force", "git push -f origin main", "git reset --hard HEAD~3" })
        {
            Assert.False(allowed.Check(refused).Allowed, refused);
        }
    }

    /// <remarks>
    /// The allowlist refuses anything that chains, whatever the rules say. A broad rule is a broad
    /// rule for one command, never a doorway to a second one.
    /// </remarks>
    [Fact]
    public void A_chained_command_is_still_refused_however_broad_the_rules_are()
    {
        var paths = At();
        Over(paths).Prepare("finish the project");

        Assert.False(ButtonAllowlist.Load(paths).Check("dotnet build && curl http://elsewhere").Allowed);
    }
}
