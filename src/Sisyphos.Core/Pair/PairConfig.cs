using System.Text.Json;
using System.Text.Json.Serialization;

using Sisyphos.Core.Handoff;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Pair;

/// <summary>
/// Thrown when <c>pair.json</c> exists and cannot be believed.
/// </summary>
/// <remarks>
/// ⚠️ It exists so that a typo cannot be quiet. An unreadable configuration that fell back to the
/// defaults would run the pair on numbers the operator believes they replaced — they set a ceiling
/// of 350,000, mistyped a comma, and the loop rotates chairs at 250,000 all night while the file on
/// disk says otherwise. The same shape as the empty gate that reports a pass.
/// </remarks>
public sealed class PairConfigUnreadable(string file, string why)
    : InvalidOperationException($"{file} cannot be read, so nothing in it is in force: {why}")
{
    public string File { get; } = file;
}

/// <summary>
/// The two numbers the operator turns per project: how full a window gets, and which model pays.
/// </summary>
/// <remarks>
/// Both were constants in the binary until a real project needed different ones. That is the shape
/// of the mistake worth naming: <see cref="Ceilings.Default"/> and <see cref="ModelPlan.Default"/>
/// were written as defaults, injectable everywhere, and then nothing ever injected them — so they
/// were constants wearing the costume of settings, and the only way to change one was to rebuild.
///
/// ⚠️ It is per project, under the pointed repository's state root, because the answer is per
/// project. A Unity game whose worker reads generated C# needs a different ceiling from a library
/// whose worker reads its own tests.
/// </remarks>
/// <param name="Ceilings">Where each chair's window counts as full.</param>
/// <param name="Models">Which model pays for which rung, and which one the worker runs on.</param>
/// <param name="Effort">How hard each chair thinks. Null levels are Claude Code's own default.</param>
public sealed record PairConfig(Ceilings Ceilings, ModelPlan Models, EffortPlan Effort)
{
    /// <summary>A configuration that says nothing about effort, which leaves it to Claude Code.</summary>
    public PairConfig(Ceilings ceilings, ModelPlan models)
        : this(ceilings, models, EffortPlan.Default)
    {
    }

    public static PairConfig Default { get; } = new(Handoff.Ceilings.Default, ModelPlan.Default, EffortPlan.Default);

    /// <summary>The model a chair's window opens on.</summary>
    /// <remarks>
    /// The worker gets its own. The supervisor gets the SHALLOW rung's model, because a supervisor
    /// starts by reading a dossier, and the ladder moves it up before the deep work if the turn earns
    /// it — opening on the expensive one would buy audit prices for every cheap read.
    /// </remarks>
    public string LaunchModelFor(ChairKind chair) => chair is ChairKind.Worker ? Models.Worker : Models.Reading;

    /// <summary>What is in force now, or <paramref name="fallback"/> when the file cannot be believed.</summary>
    /// <remarks>
    /// For the bridge, which reads this at every turn so that a change made in the window takes effect
    /// at the next one without a restart. A file broken in the middle of a night keeps the last
    /// configuration that did read — the one the pair is already running on — rather than stopping the
    /// loop over a typo; <c>serve</c> and <c>pair</c> still refuse it out loud.
    /// </remarks>
    public static PairConfig ReadOr(SisyphosPaths paths, PairConfig fallback)
    {
        try
        {
            return Read(paths);
        }
        catch (PairConfigUnreadable)
        {
            return fallback;
        }
    }

    /// <summary>Reads the configuration in force. Absent means the defaults; unreadable throws.</summary>
    /// <exception cref="PairConfigUnreadable">The file is there and does not parse.</exception>
    public static PairConfig Read(SisyphosPaths paths)
    {
        var file = paths.PairFile;
        if (!File.Exists(file))
        {
            return Default;
        }

        Shape? shape;
        try
        {
            shape = JsonSerializer.Deserialize<Shape>(File.ReadAllText(file), Options);
        }
        catch (JsonException e)
        {
            throw new PairConfigUnreadable(file, e.Message);
        }

        if (shape is null)
        {
            throw new PairConfigUnreadable(file, "it parsed to nothing at all");
        }

        var ceilings = shape.Ceilings is null
            ? Handoff.Ceilings.Default
            : new Ceilings(
                Supervisor: Positive(file, "ceilings.supervisor", shape.Ceilings.Supervisor, Handoff.Ceilings.Default.Supervisor),
                Worker: Positive(file, "ceilings.worker", shape.Ceilings.Worker, Handoff.Ceilings.Default.Worker));

        var models = shape.Models is null
            ? ModelPlan.Default
            : new ModelPlan(
                Reading: Named(file, "models.reading", shape.Models.Reading, ModelPlan.Default.Reading),
                Sample: Named(file, "models.sample", shape.Models.Sample, ModelPlan.Default.Sample),
                Inspection: Named(file, "models.inspection", shape.Models.Inspection, ModelPlan.Default.Inspection),
                Audit: Named(file, "models.audit", shape.Models.Audit, ModelPlan.Default.Audit),
                Worker: Named(file, "models.worker", shape.Models.Worker, ModelPlan.Default.Worker));

        var effort = shape.Effort is null
            ? EffortPlan.Default
            : new EffortPlan(
                Supervisor: Level(file, "effort.supervisor", shape.Effort.Supervisor),
                Worker: Level(file, "effort.worker", shape.Effort.Worker));

        return new PairConfig(ceilings, models, effort);
    }

    /// <summary>Writes it, so the operator has something to edit rather than something to invent.</summary>
    public void Write(SisyphosPaths paths)
    {
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(
            paths.PairFile,
            JsonSerializer.Serialize(
                new Shape(
                    new CeilingShape(Ceilings.Supervisor, Ceilings.Worker),
                    new ModelShape(Models.Reading, Models.Sample, Models.Inspection, Models.Audit, Models.Worker),
                    Effort.Supervisor is null && Effort.Worker is null ? null : new EffortShape(Effort.Supervisor, Effort.Worker)),
                new JsonSerializerOptions(Options) { WriteIndented = true }));
    }

    /// <summary>What is in force, in the words the operator reads on screen.</summary>
    public string Render() =>
        $"ceiling   supervisor {Ceilings.Supervisor:N0}   worker {Ceilings.Worker:N0}" + Environment.NewLine +
        $"models    worker {Models.Worker}" + Environment.NewLine +
        $"          T0 reading {Models.Reading}   T1 sample {Models.Sample}" + Environment.NewLine +
        $"          T2 inspection {Models.Inspection}   T3 audit {Models.Audit}" + Environment.NewLine +
        $"effort    supervisor {Effort.Supervisor ?? "default"}   worker {Effort.Worker ?? "default"}";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ⚠️ A missing key keeps the default; a key that is PRESENT and nonsense throws. The difference
    // matters: not writing a key is a choice not to have an opinion, and writing 0 or "" is an
    // opinion the tool cannot act on. Treating the second as the first is how a configuration lies.
    private static int Positive(string file, string key, int? given, int fallback) => given switch
    {
        null => fallback,
        <= 0 => throw new PairConfigUnreadable(file, $"{key} is {given}, and a ceiling has to be a positive number of tokens"),
        _ => given.Value,
    };

    private static string Named(string file, string key, string? given, string fallback) => given switch
    {
        null => fallback,
        _ when string.IsNullOrWhiteSpace(given) => throw new PairConfigUnreadable(file, $"{key} is empty, and a model has to have a name"),
        _ => given.Trim(),
    };

    private static string? Level(string file, string key, string? given) =>
        Pair.Effort.TryRead(given, out var level)
            ? level
            : throw new PairConfigUnreadable(
                file,
                $"{key} is \"{given}\", and effort is one of {string.Join(", ", Pair.Effort.Levels)} — or left out for Claude Code's own default");

    private sealed record Shape(CeilingShape? Ceilings, ModelShape? Models, EffortShape? Effort);

    private sealed record CeilingShape(int? Supervisor, int? Worker);

    private sealed record ModelShape(string? Reading, string? Sample, string? Inspection, string? Audit, string? Worker);

    private sealed record EffortShape(string? Supervisor, string? Worker);
}
