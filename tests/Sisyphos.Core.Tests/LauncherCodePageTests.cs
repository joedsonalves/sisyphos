using Xunit;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A chair launcher has to reach a folder with an accent, from a window that starts at code page 850.
/// </summary>
public sealed class LauncherCodePageTests
{
    private static SisyphosPaths At(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    [Fact]
    public void A_chair_opened_on_a_folder_with_an_accent_gets_the_stop_file_path_right()
    {
        // The chair's launcher sets SISYPHOS_STOP_FILE, which is where a bot looks for the operator's
        // stop. Read at 850, the path came through in mojibake, and a bot would check a file that can
        // never exist.
        var paths = At("orçamento doméstico");
        var stop = Path.Combine(paths.StateRoot, "STOP");
        var session = new Session("worker-1", ChairKind.Worker, 1, DateTimeOffset.UtcNow);

        var plan = new ChairLaunchPlanner(paths).Plan(
            session,
            new Dictionary<string, string> { ["SISYPHOS_STOP_FILE"] = stop },
            inheritedNames: [],
            command: "echo [%CD%] [%SISYPHOS_STOP_FILE%]");

        var output = FreshConsole.Run(plan.Script, paths.RepositoryRoot);

        Assert.Contains($"[{paths.RepositoryRoot}]", output, StringComparison.Ordinal);
        Assert.Contains($"[{stop}]", output, StringComparison.Ordinal);
    }
}
