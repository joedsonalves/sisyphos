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

        var lines = Steps.Select(s =>
            $"  {(s.Passed ? "pass" : "FAIL")}  {s.Step.Name,-24} exit {s.ExitCode,-4} {s.Took.TotalSeconds,6:F1}s");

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
}
