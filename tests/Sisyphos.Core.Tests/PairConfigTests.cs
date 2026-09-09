using Xunit;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The two numbers that stopped being constants: the ceiling, and which model pays.
/// </summary>
public sealed class PairConfigTests
{
    private static SisyphosPaths At()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "a project");
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    private static void Put(SisyphosPaths paths, string json)
    {
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(paths.PairFile, json);
    }

    [Fact]
    public void No_file_means_the_built_in_defaults()
    {
        var read = PairConfig.Read(At());

        Assert.Equal(Ceilings.Default, read.Ceilings);
        Assert.Equal(ModelPlan.Default, read.Models);
    }

    [Fact]
    public void The_operator_can_raise_the_ceiling_without_a_rebuild()
    {
        var paths = At();
        Put(paths, "{ \"ceilings\": { \"supervisor\": 350000, \"worker\": 350000 } }");

        var read = PairConfig.Read(paths);

        Assert.Equal(350_000, read.Ceilings.For(ChairKind.Supervisor));
        Assert.Equal(350_000, read.Ceilings.For(ChairKind.Worker));
    }

    [Fact]
    public void A_key_left_out_keeps_its_default_rather_than_becoming_zero()
    {
        var paths = At();
        Put(paths, "{ \"ceilings\": { \"worker\": 350000 } }");

        var read = PairConfig.Read(paths);

        Assert.Equal(350_000, read.Ceilings.Worker);
        Assert.Equal(Ceilings.Default.Supervisor, read.Ceilings.Supervisor);
    }

    [Fact]
    public void The_model_plan_is_per_rung_and_the_worker_has_its_own()
    {
        var paths = At();
        Put(paths,
            "{ \"models\": { \"reading\": \"claude-sonnet-5\", \"sample\": \"claude-sonnet-5\", " +
            "\"inspection\": \"claude-sonnet-5\", \"audit\": \"claude-opus-5\", \"worker\": \"claude-sonnet-5\" } }");

        var read = PairConfig.Read(paths);

        Assert.Equal("claude-sonnet-5", read.Models.For(Rung.Reading));
        Assert.Equal("claude-sonnet-5", read.Models.For(Rung.Sample));
        Assert.Equal("claude-sonnet-5", read.Models.For(Rung.Inspection));
        Assert.Equal("claude-opus-5", read.Models.For(Rung.Audit));
        Assert.Equal("claude-sonnet-5", read.Models.Worker);
    }

    /// <remarks>
    /// ⚠️ The direction under test. An unreadable file that fell back to the defaults would run the
    /// pair on numbers the operator believes they replaced, and nothing on screen would disagree.
    /// </remarks>
    [Fact]
    public void A_file_that_does_not_parse_is_refused_and_never_silently_defaulted()
    {
        var paths = At();
        Put(paths, "{ \"ceilings\": { \"worker\": 350000, } ");

        var refused = Assert.Throws<PairConfigUnreadable>(() => PairConfig.Read(paths));

        Assert.Equal(paths.PairFile, refused.File);
    }

    [Fact]
    public void A_ceiling_that_is_present_and_impossible_is_refused_too()
    {
        var paths = At();
        Put(paths, "{ \"ceilings\": { \"worker\": 0 } }");

        Assert.Throws<PairConfigUnreadable>(() => PairConfig.Read(paths));
    }

    [Fact]
    public void A_model_named_as_blank_is_refused_rather_than_sent_to_a_chair()
    {
        var paths = At();
        Put(paths, "{ \"models\": { \"worker\": \"   \" } }");

        Assert.Throws<PairConfigUnreadable>(() => PairConfig.Read(paths));
    }

    [Fact]
    public void What_is_written_is_what_comes_back()
    {
        var paths = At();
        var wanted = new PairConfig(
            new Ceilings(Supervisor: 350_000, Worker: 350_000),
            new ModelPlan("claude-sonnet-5", "claude-sonnet-5", "claude-sonnet-5", "claude-opus-5", "claude-sonnet-5"));

        wanted.Write(paths);

        Assert.Equal(wanted, PairConfig.Read(paths));
    }

    /// <remarks>
    /// The whole file, defaults included. A partial one would be read back with the missing keys on
    /// the built-in values, so the operator would be editing a file that does not say what is in
    /// force — the one thing a settings file has to do.
    /// </remarks>
    [Fact]
    public void Writing_puts_every_key_on_disk_even_the_ones_left_at_their_default()
    {
        var paths = At();
        PairConfig.Default.Write(paths);

        var written = File.ReadAllText(paths.PairFile);

        foreach (var key in new[] { "supervisor", "worker", "reading", "sample", "inspection", "audit" })
        {
            Assert.Contains(key, written, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <remarks>
    /// The ladder took a plan all along and nothing ever handed it one. This is the wire, not the
    /// arithmetic — <see cref="TriageLadderTests"/> covers which rung is chosen.
    /// </remarks>
    [Fact]
    public void The_ladder_spends_the_configured_model_rather_than_the_built_in_one()
    {
        var paths = At();
        var plan = new ModelPlan("m-read", "m-sample", "m-inspect", "m-audit", "m-worker");

        var ladder = new TriageLadder(paths, plan);

        Assert.Equal("m-inspect", ladder.Models.For(Rung.Inspection));
        Assert.Equal("m-audit", ladder.Models.For(Rung.Audit));
    }
}
