using Xunit;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The launcher script and the terminal command line, read before Windows ever sees them.
/// </summary>
/// <remarks>
/// ⚠️ These two strings are the part of the launch that cannot be checked from outside the
/// process. A quoting bug does not throw: <c>wt.exe</c> starts happily, and the failure shows up as
/// a dialog from <c>cmd</c> inside a window nobody is reading, or as a chair that opened in the
/// wrong directory and is now editing the wrong repository. RolloutLoud shipped exactly that bug
/// and it survived review, because the command line was checked as a string and never run from a
/// folder with a space in its name.
///
/// This project lives in "MEU PROJETOS - PROGRAMAS". Every path here has a space in it on purpose.
/// </remarks>
public sealed class LaunchTests
{
    private static readonly string Root =
        Path.Combine(Path.GetTempPath(), "MEU PROJETOS - PROGRAMAS", "SISYPHOS");

    private static ChairLaunchPlanner Planner() => new(new SisyphosPaths(Root));

    private static Session Worker(int ordinal = 3) =>
        new($"worker-{ordinal}", ChairKind.Worker, ordinal, DateTimeOffset.UnixEpoch);

    private static ChairLaunchPlan Plan(IReadOnlyDictionary<string, string>? variables = null, params string[] inherited) =>
        Planner().Plan(Worker(), variables ?? new Dictionary<string, string>(), inherited);

    [Fact]
    public void The_command_line_quotes_every_path_that_has_a_space_in_it()
    {
        var plan = Plan();

        Assert.Contains($"-d \"{Root}\"", plan.TerminalArguments, StringComparison.Ordinal);
        Assert.Contains($"-- cmd /k \"{plan.LauncherPath}\"", plan.TerminalArguments, StringComparison.Ordinal);
        Assert.Contains("--title \"SISYPHOS Worker #3\"", plan.TerminalArguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_carries_the_flag_that_holds_the_title()
    {
        // ⚠️ Measured 05/09/2026: Claude Code writes its own window title. Without
        // --suppressApplicationTitle the chair loses the only thing identifying it, and the courier
        // starts delivering to whichever window still matches.
        Assert.Contains("--suppressApplicationTitle", Plan().TerminalArguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_asks_for_a_new_window_rather_than_a_tab()
    {
        Assert.StartsWith("-w new ", Plan().TerminalArguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_title_keeps_nothing_a_shell_could_misread()
    {
        Assert.Equal("SISYPHOS Worker #3", ChairLaunchPlanner.SafeTitle("SISYPHOS · Worker #3"));
        Assert.Equal("SISYPHOS", ChairLaunchPlanner.SafeTitle("\"\"\";|&"));

        // The words of an injection survive; what would make them run does not. Nothing a shell
        // acts on gets through — no quote to close the title, no ampersand or pipe to start a
        // second command — so the worst case is a chair with a silly name, which is visible.
        var neutered = ChairLaunchPlanner.SafeTitle("SISYPHOS\" & start calc.exe & \"Worker 3");
        Assert.Equal("SISYPHOS start calcexe Worker 3", neutered);
        Assert.DoesNotContain('"', neutered);
        Assert.DoesNotContain('&', neutered);
        Assert.DoesNotContain('.', neutered);
    }

    [Fact]
    public void The_title_a_session_hands_out_survives_the_filter_unchanged()
    {
        // If these two ever disagree, the window is called one thing and looked for by another.
        var session = Worker();
        Assert.Equal(session.WindowTitle, ChairLaunchPlanner.SafeTitle(session.WindowTitle));
    }

    [Fact]
    public void The_script_clears_what_would_make_the_session_write_no_transcript()
    {
        // ⚠️ The worst thing the probe found: a session inheriting CLAUDE_CODE_CHILD_SESSION
        // believes it is a nested child and writes no transcript. Everything else works. The
        // context meter goes blind, the ceiling never fires, and chair rotation quietly stops
        // existing.
        var plan = Plan(null, "CLAUDE_CODE_CHILD_SESSION", "CLAUDECODE", "AI_AGENT", "PATH", "HOME");

        Assert.Contains("set \"CLAUDE_CODE_CHILD_SESSION=\"", plan.Script, StringComparison.Ordinal);
        Assert.Contains("set \"CLAUDECODE=\"", plan.Script, StringComparison.Ordinal);
        Assert.Contains("set \"AI_AGENT=\"", plan.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("set \"PATH=\"", plan.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("set \"HOME=\"", plan.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_wash_is_by_prefix_so_a_variable_nobody_has_heard_of_is_covered()
    {
        // A hand-written list ages the first time Claude Code adds a variable, and it ages in
        // silence — reproducing the same bug it was written to fix.
        Assert.True(EnvironmentWash.IsPoisoned("CLAUDE_SOMETHING_INVENTED_NEXT_YEAR"));
        Assert.True(EnvironmentWash.IsPoisoned("claude_lowercase"));
        Assert.True(EnvironmentWash.IsPoisoned("AI_AGENT"));
        Assert.False(EnvironmentWash.IsPoisoned("PATH"));
        Assert.False(EnvironmentWash.IsPoisoned("CLAUD"));
    }

    [Fact]
    public void The_wash_lists_each_name_once_in_a_stable_order()
    {
        var washed = EnvironmentWash.Poisoned(["CLAUDE_B", "claude_b", "CLAUDE_A", "AI_AGENT", "PATH"]);

        Assert.Equal(new[] { "AI_AGENT", "CLAUDE_A", "CLAUDE_B" }, washed.ToArray());
    }

    [Fact]
    public void The_script_sets_what_the_chair_needs_and_ends_by_running_claude()
    {
        var plan = Plan(new Dictionary<string, string>
        {
            ["SISYPHOS_TOKEN"] = "0123456789abcdef",
            ["SISYPHOS_CHAIR"] = "worker",
        });

        Assert.Contains("set \"SISYPHOS_TOKEN=0123456789abcdef\"", plan.Script, StringComparison.Ordinal);
        Assert.Contains("set \"SISYPHOS_CHAIR=worker\"", plan.Script, StringComparison.Ordinal);
        Assert.Contains($"cd /d \"{Root}\"", plan.Script, StringComparison.Ordinal);
        Assert.EndsWith(
            "claude --dangerously-skip-permissions" + Environment.NewLine,
            plan.Script,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_script_starts_with_echo_off_and_says_what_it_is()
    {
        // It is written to be read: by the operator, by the supervisor, and by a successor trying
        // to work out what its predecessor was actually started with.
        var plan = Plan();

        Assert.StartsWith("@echo off", plan.Script, StringComparison.Ordinal);
        Assert.Contains("SISYPHOS chair launcher", plan.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_launcher_is_written_as_cmd_expects_to_read_it()
    {
        // ⚠️ No BOM, CRLF. cmd.exe reads a BOM as three characters of the first command, and the
        // first command is @echo off — which then fails to take, and every line of the launcher
        // prints itself, token included. This is the exact opposite of the PowerShell rule in
        // .gitattributes, which is why both are written down.
        using var space = TestWorkspace.Create();
        var plan = new ChairLaunchPlanner(space.Host.Paths).Plan(Worker(), new Dictionary<string, string>());

        plan.Write();
        var bytes = File.ReadAllBytes(plan.LauncherPath);

        Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "the launcher must have no BOM");
        Assert.Contains("\r\n", File.ReadAllText(plan.LauncherPath), StringComparison.Ordinal);

        plan.Erase();
        Assert.False(File.Exists(plan.LauncherPath));
    }

    [Fact]
    public void The_launcher_file_is_named_after_the_session_it_opens()
    {
        var plan = Plan();

        Assert.EndsWith(Path.Combine(".sisyphos", "launch", "worker-3.cmd"), plan.LauncherPath, StringComparison.Ordinal);
    }
}
