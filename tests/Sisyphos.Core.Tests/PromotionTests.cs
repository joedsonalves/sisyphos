using Xunit;

using System.Reflection;

using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Putting a proven candidate into service, and getting back off it.
/// </summary>
/// <remarks>
/// Three of these carry the weight, and they are the three failures that matter:
/// promotion never firing on its own, rollback working when there is no compiler in the picture,
/// and a swap that fails leaving the binary that was running still in place.
/// </remarks>
public sealed class PromotionTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    /// <summary>How many candidates this test has made, so each one gets its own second.</summary>
    private int _candidates;

    // ---- the hard limit ---------------------------------------------------------------------

    /// <remarks>
    /// ⚠️ <b>This is the limit, expressed as a test rather than as a paragraph.</b> The rule is that
    /// nothing promotes a candidate by itself — not on a passing gate, not on a schedule, not when
    /// it is obviously safe — and a rule written only in a comment is one that gets broken by
    /// whoever needed the loop to keep moving at three in the morning.
    ///
    /// It is checked at the one place that cannot be worked around: <see cref="OperatorAct"/> has a
    /// private constructor and two factories, so an act can only come from outside this assembly.
    /// <c>Sisyphos.Core</c> is where everything that runs by itself lives — the pair engine, the
    /// watches, the triage ladder, the bridge the chairs talk to, the self-build itself — so if no
    /// method in it calls a factory, no automatic path can produce the key, and every door
    /// promotion has is locked at once.
    ///
    /// The walk is a scan for the callee's metadata token behind a call opcode. It is not a
    /// disassembler and does not need to be: a false positive fails loudly and is investigated, and
    /// the only way past it is reflection, which is not something that happens by accident in a
    /// method that means to promote a build.
    /// </remarks>
    [Fact]
    public void Nothing_in_the_tool_can_make_the_operators_act_for_itself()
    {
        // Only the ways to MAKE one: the constructors, and every method that hands one back. Reading
        // an act's fields is not a way in, and Promotion does plenty of that.
        var factories = typeof(OperatorAct)
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Cast<MethodBase>()
            .Concat(typeof(OperatorAct)
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.ReturnType == typeof(OperatorAct)))
            .ToArray();

        Assert.NotEmpty(factories);

        // Named rather than counted: a failure here has to say which method went looking for the
        // key, because that is the whole of what went wrong.
        Assert.Empty(Named(CallersOf(factories), outside: typeof(OperatorAct)));
    }

    /// <remarks>
    /// The second half of the same limit: even if something did get hold of an act, no automatic
    /// path calls the methods that move files. The two together are what "it waits for the operator"
    /// means in code.
    /// </remarks>
    [Fact]
    public void Nothing_in_the_tool_calls_promotion_by_itself()
    {
        var doors = typeof(Promotion)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(OperatorAct)))
            .Cast<MethodBase>()
            .ToArray();

        // If this is empty the test proves nothing, which is worse than failing.
        Assert.Equal(3, doors.Length);

        // ⚠️ And neither does a walk that cannot find anything. This is a call that IS there —
        // Promotion moving a candidate's row after a copy it just did — so a scanner that has
        // quietly stopped reading IL fails here rather than passing everything below it.
        var known = typeof(SelfBuild).GetMethod("MoveTo", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.NotEmpty(CallersOf([known]));

        Assert.Empty(Named(CallersOf(doors), outside: typeof(Promotion)));
    }

    /// <remarks>
    /// ⚠️ Structural, so that the next method added here cannot quietly be a way in. Anything on
    /// this class that is not one of the readers has to take the operator's act — a
    /// <c>PromoteNow()</c> would fail this the moment it was written, which is the point.
    /// </remarks>
    [Fact]
    public void Every_way_to_move_a_binary_takes_the_operators_act()
    {
        string[] readers = ["All", "Waiting", "DescribeSwap", "HowToPromote", "BuildOutputIn"];

        var without = typeof(Promotion)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && !readers.Contains(m.Name, StringComparer.Ordinal))
            .Where(m => m.GetParameters().All(p => p.ParameterType != typeof(OperatorAct)))
            .Select(m => m.Name)
            .ToArray();

        Assert.Empty(without);
    }

    [Fact]
    public void An_act_made_about_one_candidate_does_not_open_another()
    {
        // The property that makes a generated swap script inert once something else is staged.
        using var space = TestWorkspace.Create();

        Assert.Throws<ArgumentException>(() =>
            new Promotion(space.Host.Paths, Install(space), new FakeClock(Noon))
                .Stage("c2", OperatorAct.Clicked("c1", "the window")));
    }

    [Fact]
    public void The_typed_sentence_has_to_be_the_one_for_this_candidate()
    {
        Assert.Throws<ArgumentException>(() => OperatorAct.Typed("c1", "yes, promote c2"));
        Assert.Throws<ArgumentException>(() => OperatorAct.Typed("c1", "yes"));
        Assert.Equal("c1", OperatorAct.Typed("c1", OperatorAct.PhraseFor("c1")).About);
    }

    [Fact]
    public void Proving_a_candidate_stages_nothing()
    {
        // ⚠️ The gate passing is not a promotion, and this is the reading of that sentence that a
        // future edit has to keep true: after everything the self-build can do by itself, the
        // staging directory does not exist.
        using var space = TestWorkspace.Create();
        var self = new SelfBuild(space.Host.Paths, new FakeClock(Noon));
        var promotion = new Promotion(space.Host.Paths, Install(space), new FakeClock(Noon));

        self.Prove();
        self.All();
        self.ThisIsTheToolItself();

        Assert.False(Directory.Exists(promotion.StagedDirectory));
        Assert.False(Directory.Exists(promotion.PreviousDirectory));
        Assert.False(File.Exists(promotion.SwapScript));
        Assert.Null(promotion.Waiting());
    }

    // ---- promotion --------------------------------------------------------------------------

    [Fact]
    public void Staging_keeps_what_is_running_and_swaps_nothing()
    {
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out _);

        // The candidate is beside the running copy, and the running copy is untouched.
        Assert.Equal("new", File.ReadAllText(Path.Combine(promotion.StagedDirectory, Promotion.Marker)));
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));

        // And what was running is kept, which is what rollback will need.
        Assert.Equal("running", File.ReadAllText(Path.Combine(promotion.PreviousDirectory, Promotion.Marker)));
        Assert.True(promotion.CanRollBack);
    }

    [Fact]
    public void The_swap_is_described_and_not_performed()
    {
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out _, out var candidate);

        var script = File.ReadAllText(promotion.SwapScript);

        Assert.Contains("SISYPHOS wrote this and did not run it", script, StringComparison.Ordinal);
        Assert.Contains("both chairs are closed", script, StringComparison.Ordinal);
        Assert.Contains("self --swap", script, StringComparison.Ordinal);
        Assert.Contains("self --rollback", script, StringComparison.Ordinal);
        Assert.Contains(candidate, script, StringComparison.Ordinal);

        // ⚠️ It drives the KEPT copy, not the one being replaced. A script that ran the binary it
        // is overwriting is one that works until the first time it matters.
        Assert.Contains(Path.Combine(promotion.PreviousDirectory, "sisyphos.exe"), script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_candidate_whose_gate_failed_is_never_staged()
    {
        using var space = TestWorkspace.Create();
        var install = Install(space);
        Build(install, "running");

        var candidate = Candidate(space, CandidateState.Failed, out _);
        var promotion = new Promotion(space.Host.Paths, install, new FakeClock(Noon));

        var record = promotion.Stage(candidate, OperatorAct.Clicked(candidate, "the window"));

        Assert.Equal(PromotionState.Failed, record.State);
        Assert.False(Directory.Exists(promotion.StagedDirectory));
    }

    [Fact]
    public void Staging_with_nothing_to_go_back_to_is_refused()
    {
        // ⚠️ The one-way door. A promotion with nothing kept behind it is fine right up until the
        // build does not come up, which is the only moment anybody would want the way back.
        using var space = TestWorkspace.Create();
        var candidate = Candidate(space, CandidateState.WaitingForAClick, out _);
        var promotion = new Promotion(space.Host.Paths, Install(space), new FakeClock(Noon));

        var record = promotion.Stage(candidate, OperatorAct.Clicked(candidate, "the window"));

        Assert.Equal(PromotionState.Failed, record.State);
        Assert.Contains("nothing to go back to", record.Says, StringComparison.Ordinal);
        Assert.False(promotion.CanRollBack);
    }

    [Fact]
    public void A_swap_refuses_while_something_is_running_out_of_the_install()
    {
        // The physical fact the whole shape is built around: Windows will not let the binary that
        // is running be overwritten, and finding that out half way through is how a machine ends up
        // with a build that never existed anywhere.
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var candidate);

        using (new FileStream(Path.Combine(install, Promotion.Marker), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var record = promotion.Swap(OperatorAct.Clicked(candidate, "the window"));

            Assert.Equal(PromotionState.Failed, record.State);
            Assert.Contains("is locked", record.Says, StringComparison.Ordinal);
        }

        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
    }

    [Fact]
    public void A_refused_swap_leaves_the_candidate_staged_and_swappable()
    {
        // ⚠️ The refusal is the EXPECTED first attempt: the operator runs the swap with the chairs
        // still open, the files are locked, and it says so. If that refusal ended the staging, the
        // candidate could never go in once everything was closed — the tool would answer "nothing is
        // staged" about a build sitting right there, which is the shape of a loop that quietly stops
        // being able to improve itself.
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var candidate);

        using (new FileStream(Path.Combine(install, Promotion.Marker), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(PromotionState.Failed, promotion.Swap(OperatorAct.Clicked(candidate, "the window")).State);
        }

        Assert.Equal(candidate, promotion.Waiting()?.CandidateId);
        Assert.Equal(PromotionState.Swapped, promotion.Swap(OperatorAct.Clicked(candidate, "the window")).State);

        // And once it IS in, the staging is over: a script run twice does not swap it twice.
        Assert.Null(promotion.Waiting());
    }

    [Fact]
    public void A_swap_that_fails_half_way_leaves_the_running_binary_in_place()
    {
        // ⚠️ The promise is not that a swap succeeds. It is that a swap that does not succeed leaves
        // the machine with a tool on it. Here the copy dies on the third file, and the two that were
        // already applied go back before anybody looks.
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var candidate, extra: "zz/x.dll");

        // A directory where the copy expects to write a file. The lock probe cannot see it, so the
        // failure lands mid-copy — after Sisyphos.Core.dll has already been replaced, which is
        // exactly the case worth testing.
        Directory.CreateDirectory(Path.Combine(install, "zz", "x.dll"));

        var record = promotion.Swap(OperatorAct.Clicked(candidate, "the window"));

        Assert.Equal(PromotionState.Failed, record.State);
        Assert.Contains("put back", record.Says, StringComparison.Ordinal);

        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, "Sisyphos.Core.dll")));

        // The candidate did not become the tool, and the ledger says so rather than saying nothing.
        Assert.Equal(
            CandidateState.Staged,
            new SelfBuild(space.Host.Paths, new FakeClock(Noon)).All().Single(c => c.Id == candidate).State);
    }

    [Fact]
    public void A_swap_that_works_puts_the_candidate_in_service_and_keeps_the_way_back()
    {
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var candidate);

        var record = promotion.Swap(OperatorAct.Typed(candidate, OperatorAct.PhraseFor(candidate)));

        Assert.Equal(PromotionState.Swapped, record.State);
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
        Assert.True(promotion.CanRollBack);
        Assert.Contains("The operator typed", record.OperatorSaid, StringComparison.Ordinal);
    }

    // ---- rollback ---------------------------------------------------------------------------

    [Fact]
    public void The_previous_binary_goes_back_with_no_build_available()
    {
        // ⚠️ The case this exists for is the one where the promoted binary does not run at all, so
        // the worktree, the candidate and the compiler are all beside the point. Here every one of
        // them is gone, and the tool still comes back.
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var candidate, out var worktree);

        promotion.Swap(OperatorAct.Clicked(candidate, "the window"));
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, Promotion.Marker)));

        Directory.Delete(worktree, recursive: true);
        Directory.Delete(promotion.StagedDirectory, recursive: true);

        var record = promotion.RollBack(OperatorAct.Clicked(OperatorAct.TheRollback, "the window"));

        Assert.Equal(PromotionState.RolledBack, record.State);
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
        Assert.Contains("No build was needed", record.Says, StringComparison.Ordinal);
    }

    /// <remarks>
    /// ⚠️ The same claim, made where it cannot rot: the class that puts the binary back never
    /// reaches the shell. Somebody adding a "just rebuild it first" line here would be writing the
    /// recovery that is missing precisely when it is wanted, and this is what tells them so.
    /// </remarks>
    [Fact]
    public void Nothing_in_promotion_runs_a_build()
    {
        var shell = typeof(Gate.Shell)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Cast<MethodBase>()
            .ToArray();

        Assert.NotEmpty(shell);

        var inPromotion = CallersOf(shell)
            .Where(c => Inside(c.DeclaringType, typeof(Promotion)))
            .Select(c => $"{c.DeclaringType?.FullName}.{c.Name}")
            .ToArray();

        Assert.Empty(inPromotion);
    }

    [Fact]
    public void A_rollback_with_nothing_kept_says_so_and_does_nothing()
    {
        using var space = TestWorkspace.Create();
        var install = Install(space);
        Build(install, "running");

        var promotion = new Promotion(space.Host.Paths, install, new FakeClock(Noon));
        var record = promotion.RollBack(OperatorAct.Clicked(OperatorAct.TheRollback, "the window"));

        Assert.Equal(PromotionState.Failed, record.State);
        Assert.Contains("nothing to put back", record.Says, StringComparison.Ordinal);
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
    }

    [Fact]
    public void A_stale_swap_script_does_nothing_once_something_else_is_staged()
    {
        using var space = TestWorkspace.Create();
        var promotion = Staged(space, out var install, out var first);

        // The operator staged a second candidate. The act baked into the first script is now about
        // a candidate that is not the one waiting.
        var second = Candidate(space, CandidateState.WaitingForAClick, out _);
        promotion.Stage(second, OperatorAct.Clicked(second, "the window"));

        Assert.Throws<ArgumentException>(() => promotion.Swap(OperatorAct.Typed(first, OperatorAct.PhraseFor(first))));
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, Promotion.Marker)));
    }

    // ---- the workshop -----------------------------------------------------------------------

    private static string Install(TestWorkspace space) => Path.Combine(space.Root, "install");

    /// <summary>A directory that looks like a build of SISYPHOS, with every file saying whose it is.</summary>
    private static void Build(string directory, string whose, string? extra = null)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, Promotion.Marker), whose);
        File.WriteAllText(Path.Combine(directory, "Sisyphos.Core.dll"), whose);
        File.WriteAllText(Path.Combine(directory, "sisyphos.exe"), whose);

        if (extra is not null)
        {
            var path = Path.Combine(directory, extra.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, whose);
        }
    }

    /// <summary>A candidate in the self-build's ledger, with a worktree holding a build.</summary>
    /// <remarks>
    /// Through the self-build's own ledger rather than by hand-writing JSON, so these tests break if
    /// the shape of a candidate row changes. <c>Prove</c> refuses outright here — a throwaway
    /// workspace is not SISYPHOS — which is all that is wanted: a real row, with the worktree path
    /// the rest of the tool would use, and no git and no gate anywhere near it.
    /// </remarks>
    private string Candidate(TestWorkspace space, CandidateState state, out string worktree, string? extra = null)
    {
        // A second apart, because a candidate is named after the clock and two rows with one name
        // are one row.
        var self = new SelfBuild(space.Host.Paths, new FakeClock(Noon.AddSeconds(_candidates++)));
        var proved = self.Prove();

        worktree = proved.Worktree;
        Build(Path.Combine(worktree, "src", "Sisyphos.Cli", "bin", "Debug", "net10.0-windows"), "new", extra);

        return self.MoveTo(proved.Id, state, "as the test set it up").Id;
    }

    private Promotion Staged(TestWorkspace space, out string install, out string candidate, string? extra = null) =>
        Staged(space, out install, out candidate, out _, extra);

    /// <param name="extra">A file the candidate has and the running copy does not.</param>
    private Promotion Staged(
        TestWorkspace space, out string install, out string candidate, out string worktree, string? extra = null)
    {
        install = Install(space);
        Build(install, "running");

        candidate = Candidate(space, CandidateState.WaitingForAClick, out worktree, extra);

        var promotion = new Promotion(space.Host.Paths, install, new FakeClock(Noon));
        var record = promotion.Stage(candidate, OperatorAct.Clicked(candidate, "the window"));

        Assert.True(record.State is PromotionState.Staged, record.Says);
        return promotion;
    }

    /// <summary>The callers that are not inside <paramref name="outside"/>, by name.</summary>
    private static string[] Named(IEnumerable<MethodBase> callers, Type outside) =>
    [
        .. callers
            .Where(c => !Inside(c.DeclaringType, outside))
            .Select(c => $"{c.DeclaringType?.FullName}.{c.Name}"),
    ];

    /// <summary>Whether a type is that one, or something the compiler nested inside it.</summary>
    /// <remarks>
    /// A lambda that captures a local becomes a method on a generated class, and without this a
    /// closure inside Promotion would read as an outside caller — a test that fails for a reason
    /// that has nothing to do with the rule it is guarding.
    /// </remarks>
    private static bool Inside(Type? type, Type outer)
    {
        for (; type is not null; type = type.DeclaringType)
        {
            if (type == outer)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Every method in Core whose body calls one of <paramref name="callees"/>.
    /// </summary>
    /// <remarks>
    /// A scan for the callee's metadata token behind a call, callvirt, newobj or ldftn, over every
    /// method body in the assembly. Same-assembly calls carry the callee's own token, which is what
    /// makes this cheap enough to run in a unit suite: no disassembler, no extra dependency, and it
    /// can only err by reporting a call that is not there — which fails the test rather than
    /// passing it.
    /// </remarks>
    private static IReadOnlyList<MethodBase> CallersOf(IReadOnlyList<MethodBase> callees)
    {
        var wanted = callees.Select(c => c.MetadataToken).ToHashSet();
        var found = new List<MethodBase>();

        foreach (var type in typeof(SisyphosHost).Assembly.GetTypes())
        {
            const BindingFlags Everything =
                BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (var method in type.GetMethods(Everything).Cast<MethodBase>().Concat(type.GetConstructors(Everything)))
            {
                byte[]? il;
                try
                {
                    il = method.GetMethodBody()?.GetILAsByteArray();
                }
                catch (Exception e) when (e is InvalidOperationException or BadImageFormatException)
                {
                    continue;
                }

                if (il is not null && Calls(il, wanted))
                {
                    found.Add(method);
                }
            }
        }

        return found;
    }

    private static bool Calls(byte[] il, HashSet<int> wanted)
    {
        for (var i = 0; i + 4 < il.Length; i++)
        {
            var isCall =
                il[i] is 0x28 or 0x6F or 0x73 ||           // call, callvirt, newobj
                (il[i] is 0x06 && i > 0 && il[i - 1] is 0xFE); // ldftn

            if (isCall && wanted.Contains(BitConverter.ToInt32(il, i + 1)))
            {
                return true;
            }
        }

        return false;
    }
}
