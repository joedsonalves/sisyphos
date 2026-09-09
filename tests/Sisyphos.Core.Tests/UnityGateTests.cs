using Xunit;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// What the gate works out for a Unity project, and what it must never work out instead.
/// </summary>
public sealed class UnityGateTests
{
    private static (string Root, MachineGate Gate) Project(string editorVersion, bool alsoDropACsproj)
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "a game");
        var game = Path.Combine(root, "game");
        Directory.CreateDirectory(Path.Combine(game, "Assets"));
        Directory.CreateDirectory(Path.Combine(game, "ProjectSettings"));
        File.WriteAllText(
            Path.Combine(game, "ProjectSettings", "ProjectVersion.txt"),
            $"m_EditorVersion: {editorVersion}{Environment.NewLine}m_EditorVersionWithRevision: {editorVersion} (abc123)");

        if (alsoDropACsproj)
        {
            File.WriteAllText(Path.Combine(game, "Emberwake.Runtime.csproj"), "<Project />");
        }

        return (root, new MachineGate(new SisyphosPaths(root)));
    }

    /// <summary>A fake Hub install, so the test does not depend on what this machine happens to have.</summary>
    private static string Hub(string version)
    {
        var hub = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "Hub", "Editor");
        var editor = Path.Combine(hub, version, "Editor");
        Directory.CreateDirectory(editor);
        File.WriteAllText(Path.Combine(editor, "Unity.exe"), string.Empty);
        return hub;
    }

    private static T With<T>(string hub, Func<T> act)
    {
        var was = Environment.GetEnvironmentVariable("UNITY_HUB_EDITORS");
        Environment.SetEnvironmentVariable("UNITY_HUB_EDITORS", hub);
        try
        {
            return act();
        }
        finally
        {
            Environment.SetEnvironmentVariable("UNITY_HUB_EDITORS", was);
        }
    }

    [Fact]
    public void A_unity_project_gets_the_editor_running_both_test_platforms()
    {
        var (_, gate) = Project("6000.0.83f1", alsoDropACsproj: false);

        var steps = With(Hub("6000.0.83f1"), gate.Detect);

        Assert.Equal(2, steps.Count);
        Assert.Contains(steps, s => s.Arguments.Contains("-testPlatform EditMode"));
        Assert.Contains(steps, s => s.Arguments.Contains("-testPlatform PlayMode"));
        Assert.All(steps, s => Assert.EndsWith("Unity.exe", s.File));
    }

    /// <remarks>
    /// ⚠️ The failure this ordering exists to prevent. Unity regenerates a .csproj per assembly
    /// definition every time the editor opens, so a Unity project that has been opened once is
    /// indistinguishable from a .NET solution to the check that used to come first — and the gate
    /// would have run `dotnet build` over generated files and reported a pass for a game nobody
    /// compiled.
    /// </remarks>
    [Fact]
    public void A_generated_csproj_does_not_turn_the_gate_into_a_dotnet_build()
    {
        var (_, gate) = Project("6000.0.83f1", alsoDropACsproj: true);

        var steps = With(Hub("6000.0.83f1"), gate.Detect);

        Assert.All(steps, s => Assert.NotEqual("dotnet", s.File));
        Assert.Equal(2, steps.Count);
    }

    /// <remarks>
    /// Unity upgrades a project's assets on open and does not put them back, so reaching for a
    /// newer editor would rewrite the operator's project as a side effect of measuring it.
    /// </remarks>
    [Fact]
    public void An_editor_of_a_different_version_is_not_used_in_place_of_the_pinned_one()
    {
        var (_, gate) = Project("6000.0.83f1", alsoDropACsproj: false);

        var steps = With(Hub("6000.1.0f1"), gate.Detect);

        Assert.Empty(steps);
    }

    /// <remarks>
    /// No editor means no steps, which reaches the supervisor as "measured NOTHING". Inventing a
    /// step that cannot run would report a failure for a machine that is merely missing a tool.
    /// </remarks>
    [Fact]
    public void No_matching_editor_installed_measures_nothing_rather_than_guessing()
    {
        var (_, gate) = Project("6000.0.83f1", alsoDropACsproj: false);

        var steps = With(Path.Combine(Path.GetTempPath(), "no hub here", Guid.NewGuid().ToString("N")), gate.Detect);

        Assert.Empty(steps);
        Assert.False(new GateReading([], DateTimeOffset.UtcNow).Passed);
    }

    [Fact]
    public void The_project_path_reaches_the_editor_quoted_because_this_machine_has_spaces_in_it()
    {
        var (root, gate) = Project("6000.0.83f1", alsoDropACsproj: false);

        var steps = With(Hub("6000.0.83f1"), gate.Detect);

        Assert.All(steps, s => Assert.Contains($"-projectPath \"{Path.Combine(root, "game")}\"", s.Arguments));
    }

    /// <remarks>
    /// With -runTests the editor already leaves when the run ends. Adding -quit races it, and the
    /// editor can quit before the tests have run and return 0 for nothing.
    /// </remarks>
    [Fact]
    public void The_run_never_carries_quit_alongside_runTests()
    {
        var (_, gate) = Project("6000.0.83f1", alsoDropACsproj: false);

        var steps = With(Hub("6000.0.83f1"), gate.Detect);

        Assert.All(steps, s => Assert.DoesNotContain("-quit", s.Arguments));
    }
}
