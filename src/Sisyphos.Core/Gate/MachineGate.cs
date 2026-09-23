using System.Text.Json;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Gate;

/// <param name="Name">What this step proves, in the words the supervisor will read.</param>
/// <param name="File">The executable.</param>
/// <param name="Arguments">Its arguments, as one string.</param>
/// <param name="TimeoutMinutes">How long before it counts as hung.</param>
public sealed record GateStep(string Name, string File, string Arguments, int TimeoutMinutes = 15);

/// <param name="Step">Which step.</param>
/// <param name="Passed">Whether it returned zero without hanging.</param>
/// <param name="ExitCode">What it returned.</param>
/// <param name="Took">How long it took.</param>
/// <param name="Tail">The last lines of its output, where the verdict lives.</param>
public sealed record StepResult(GateStep Step, bool Passed, int ExitCode, TimeSpan Took, string Tail);

/// <param name="Steps">Every step, in the order they ran.</param>
/// <param name="Ran">When the gate ran. After the worker's turn closed, always.</param>
public sealed record GateReading(IReadOnlyList<StepResult> Steps, DateTimeOffset Ran)
{
    /// <summary>A gate with no steps has measured nothing, and must never read as a pass.</summary>
    /// <remarks>
    /// ⚠️ The direction matters. An empty gate returning "passed" is the exact shape of the failure
    /// this whole product exists to prevent: a record that says measured, with nothing underneath.
    /// </remarks>
    public bool Passed => Steps.Count > 0 && Steps.All(s => s.Passed);

    public bool MeasuredAnything => Steps.Count > 0;

    public IReadOnlyList<StepResult> Failures => [.. Steps.Where(s => !s.Passed)];

    /// <summary>The reading as the supervisor reads it: fact, labelled as the tool's.</summary>
    public string Render()
    {
        if (!MeasuredAnything)
        {
            return "[SISYPHOS measured] NOTHING. No gate steps are configured, so nothing about this " +
                   "turn has been verified by machine.";
        }

        var lines = Steps.Select(s => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"  {(s.Passed ? "pass" : "FAIL")}  {s.Step.Name,-24} exit {s.ExitCode,-4} {s.Took.TotalSeconds,6:F1}s"));

        var body = string.Join(Environment.NewLine, lines);
        var detail = Failures.Count == 0
            ? string.Empty
            : Environment.NewLine + Environment.NewLine +
              string.Join(
                  Environment.NewLine + Environment.NewLine,
                  Failures.Select(f => $"--- {f.Step.Name} said ---{Environment.NewLine}{f.Tail}"));

        return $"[SISYPHOS measured, {Ran:u}] gate {(Passed ? "PASSED" : "FAILED")}" +
               Environment.NewLine + body + detail;
    }
}

/// <summary>
/// Runs the build, the tests and whatever else the project calls proof, from a clean process.
/// </summary>
/// <remarks>
/// ⚠️ <b>This is the whole of rule one.</b> Neither chair decides that something worked. The worker
/// writes "implemented and tested"; the supervisor reads it, finds it plausible, writes "verified";
/// and the record comes out with two stamps and nothing underneath — which is worse than one agent
/// alone, because the second stamp is reassuring.
///
/// So the gate runs <b>after the worker's turn closes and before the supervisor wakes</b>, from a
/// process neither of them controls, and its reading reaches the supervisor as an attached fact.
/// The order is behaviour, not style: a supervisor that read the claim before the measurement would
/// have lost rule one in the first cycle.
/// </remarks>
public sealed class MachineGate(SisyphosPaths paths, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The steps in force, from <c>gate.json</c> or worked out from the repository.</summary>
    public IReadOnlyList<GateStep> Steps()
    {
        var file = Path.Combine(paths.StateRoot, "gate.json");

        if (File.Exists(file))
        {
            try
            {
                if (JsonSerializer.Deserialize<List<GateStep>>(File.ReadAllText(file)) is { Count: > 0 } configured)
                {
                    return configured;
                }
            }
            catch (JsonException)
            {
                // ⚠️ An unreadable gate configuration reads as NO steps, never as the defaults. The
                // supervisor is then told the gate measured nothing, which is true and visible.
                // Falling back to a guessed build would report a pass for a project whose real gate
                // nobody could read.
                return [];
            }
        }

        return Detect();
    }

    /// <summary>Writes the gate down, so what counts as proof stops being a guess.</summary>
    public void Configure(IReadOnlyList<GateStep> steps)
    {
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(
            Path.Combine(paths.StateRoot, "gate.json"),
            JsonSerializer.Serialize(steps, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Runs every step, in order, and reports what happened.</summary>
    /// <remarks>
    /// Every step runs even after one fails. A supervisor deciding how deep to look wants to know
    /// whether the tests also broke or only the build did — stopping at the first failure hides the
    /// difference between "one compile error" and "everything is on fire".
    /// </remarks>
    public GateReading Run()
    {
        var results = new List<StepResult>();

        foreach (var step in Steps())
        {
            var ran = Shell.Run(
                step.File,
                step.Arguments,
                paths.RepositoryRoot,
                TimeSpan.FromMinutes(step.TimeoutMinutes));

            results.Add(new StepResult(
                step,
                ran.Ok,
                ran.ExitCode,
                ran.Took,
                ran.TimedOut ? $"timed out after {step.TimeoutMinutes} minutes" + Environment.NewLine + ran.Tail(20) : ran.Tail(20)));
        }

        return new GateReading(results, _clock.GetUtcNow());
    }

    /// <summary>
    /// Works out a gate from what is in the repository.
    /// </summary>
    /// <remarks>
    /// A starting position, not an answer. It covers the ordinary case so the loop is not blocked on
    /// configuration, and the supervisor is expected to write a real one — a gate that only builds
    /// is a gate that passes for code nobody ran.
    /// </remarks>
    public IReadOnlyList<GateStep> Detect()
    {
        var root = paths.RepositoryRoot;

        // ⚠️ Unity is asked about FIRST, and the order is the point rather than a preference. Unity
        // regenerates a .csproj per assembly definition every time the editor opens, so a Unity
        // project that has been opened once looks exactly like a .NET solution to the check below —
        // and the gate would then run `dotnet build` over generated files, pass, and report a
        // measurement for a game nobody compiled. That is the failure this whole file exists to
        // prevent, arriving through the detector instead of through a chair.
        if (Unity(root) is { Count: > 0 } unity)
        {
            return unity;
        }

        if (Directory.EnumerateFiles(root, "*.slnx").Any() ||
            Directory.EnumerateFiles(root, "*.sln").Any() ||
            Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Any())
        {
            return
            [
                new GateStep("build", "dotnet", "build --nologo"),
                new GateStep("tests", "dotnet", "test --nologo"),
            ];
        }

        if (File.Exists(Path.Combine(root, "package.json")))
        {
            return
            [
                new GateStep("build", "npm", "run --if-present build"),
                new GateStep("tests", "npm", "test --if-present"),
            ];
        }

        if (File.Exists(Path.Combine(root, "pyproject.toml")) || File.Exists(Path.Combine(root, "requirements.txt")))
        {
            return [new GateStep("tests", "py", "-3 -m pytest -q")];
        }

        return [];
    }

    /// <summary>
    /// The gate for a Unity project: the editor, headless, running the test framework.
    /// </summary>
    /// <remarks>
    /// Measured on EMBERWAKE with Unity 6000.0.83f1 on 09/09/2026: EditMode returned 0 over 12
    /// tests in 24 s, PlayMode returned 0 over 1 test in 9 s, both with a warm Library. The editor
    /// returns 2 when a test fails and 3 when the run itself could not start, so a non-zero exit is
    /// already the reading this gate wants — and a compile error arrives the same way, because the
    /// editor cannot enter the test run without building the assemblies first.
    ///
    /// ⚠️ <b>Batchmode refuses to start while the editor has the project open</b>, on the lock in
    /// <c>Temp/UnityLockfile</c>. That is exit 3, reported as a failed gate — honest, but it reads
    /// like broken code rather than a held lock, so the tail of the log is what tells them apart.
    ///
    /// ⚠️ The timeout is generous because a COLD Library is not the 24 s measured above: a first
    /// import after a clean checkout reimports every asset, and cutting that off would report a
    /// failure for a project that merely had nothing cached.
    /// </remarks>
    private static IReadOnlyList<GateStep> Unity(string root)
    {
        var project = new[] { root, Path.Combine(root, "game"), Path.Combine(root, "Unity") }
            .FirstOrDefault(candidate =>
                File.Exists(Path.Combine(candidate, "ProjectSettings", "ProjectVersion.txt")) &&
                Directory.Exists(Path.Combine(candidate, "Assets")));

        if (project is null || UnityEditor(project) is not { } editor)
        {
            return [];
        }

        var state = Path.Combine(root, ".sisyphos");

        // Quoted: this machine's projects live under "MEU PROJETOS - PROGRAMAS", and an unquoted
        // path with a space reaches the editor as a project path that does not exist — which it
        // reports as a licence error rather than as a bad argument.
        //
        // ⚠️ No -quit. With -runTests the editor already leaves when the run ends, and adding -quit
        // races it: the editor can quit before the tests have run and return 0 for nothing.
        string Run(string platform)
        {
            var file = platform.ToLowerInvariant();
            return $"-batchmode -nographics -projectPath \"{project}\" -runTests -testPlatform {platform} " +
                   $"-testResults \"{Path.Combine(state, $"unity-{file}.xml")}\" " +
                   $"-logFile \"{Path.Combine(state, $"unity-{file}.log")}\"";
        }

        return
        [
            new GateStep("unity editmode", editor, Run("EditMode"), TimeoutMinutes: 45),
            new GateStep("unity playmode", editor, Run("PlayMode"), TimeoutMinutes: 45),
        ];
    }

    /// <summary>The editor matching the version the project pins, out of the Hub's installs.</summary>
    /// <remarks>
    /// The exact version, never "the newest installed". Unity upgrades a project's assets on open
    /// and does not put them back, so a gate that reached for a newer editor would rewrite the
    /// operator's project as a side effect of measuring it.
    /// </remarks>
    private static string? UnityEditor(string project)
    {
        var pin = Path.Combine(project, "ProjectSettings", "ProjectVersion.txt");

        var version = File.ReadLines(pin)
            .Select(line => line.Split("m_EditorVersion:"))
            .Where(parts => parts.Length == 2)
            .Select(parts => parts[1].Trim())
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var hub = Environment.GetEnvironmentVariable("UNITY_HUB_EDITORS")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Unity", "Hub", "Editor");

        var exe = Path.Combine(hub, version, "Editor", "Unity.exe");
        return File.Exists(exe) ? exe : null;
    }
}
