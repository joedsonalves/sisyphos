using Xunit;

using Sisyphos.Core;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The first session of a chair is told what it is, exactly as a successor is.
/// </summary>
/// <remarks>
/// ⚠️ It was not, and that is what a real night died of. Measured on EMBERWAKE, 09/09/2026: the
/// composition lived inside the rotation, so session #2 onward was briefed and session #1 — the one
/// that knows nothing and can infer nothing — was opened as a bare Claude Code prompt in a folder.
///
/// The worker read the one mission it was handed, answered it the way a chat answers a question,
/// and stopped, because nothing had ever told it that a turn is closed with `sisyphos turn`. The
/// supervisor's first prompt was a wire trip about the worker having gone quiet, and it replied,
/// correctly: "I don't have any task in progress in this session — this is the start of our
/// conversation." It had never been told it was a supervisor.
///
/// Both chairs healthy, both models right, delivery confirmed, and the loop could not run.
/// </remarks>
public sealed class FirstSessionIsBriefedTests
{
    private static (SisyphosHost Host, PairEngine Engine, RepoFacts Repo, SisyphosPaths Paths) Rig()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "a project");
        Directory.CreateDirectory(root);

        var paths = new SisyphosPaths(root);
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var engine = new PairEngine(host, new MachineGate(paths), new RepoFacts(paths), new TriageLadder(paths));

        return (host, engine, new RepoFacts(paths), paths);
    }

    private static string BriefFor(ChairKind chair, string objective = "finish the project")
    {
        var (host, engine, repo, paths) = Rig();
        new CharterStore(paths).EnsureSeeded(objective);
        host.Seat(chair);

        return ChairBriefing.For(host, engine, repo, paths, chair);
    }

    [Fact]
    public void It_is_told_which_chair_it_is_sitting_in()
    {
        Assert.Contains("You are the Worker chair", BriefFor(ChairKind.Worker));
        Assert.Contains("You are the Supervisor chair", BriefFor(ChairKind.Supervisor));
    }

    [Fact]
    public void It_is_told_it_is_the_first_rather_than_being_left_to_wonder()
    {
        Assert.Contains("You are the first session in this seat", BriefFor(ChairKind.Worker));
    }

    /// <remarks>
    /// The line the whole failure comes down to. Without it the session answers its prompt and
    /// stops, which is what a chat does and is exactly wrong here.
    /// </remarks>
    [Fact]
    public void It_is_told_how_to_close_a_turn()
    {
        var brief = BriefFor(ChairKind.Worker);

        Assert.Contains("sisyphos turn", brief);
        Assert.Contains("--unsure", brief);
        Assert.Contains("Asking is allowed; waiting is not.", brief);
    }

    [Fact]
    public void It_gets_the_charter_whole()
    {
        var brief = BriefFor(ChairKind.Worker, "finish EMBERWAKE and decide for me");

        Assert.Contains("finish EMBERWAKE and decide for me", brief);
        Assert.Contains("Immutable clauses", brief);
    }

    /// <remarks>
    /// A supervisor with nothing open must be told to wait rather than to invent work. The one that
    /// was told nothing replied that it had no task and asked what to do — which is the same
    /// outcome, arrived at by luck rather than by design.
    /// </remarks>
    [Fact]
    public void A_chair_with_nothing_open_is_told_to_wait_rather_than_choose_its_own_work()
    {
        Assert.Contains("Wait for one rather than choosing your own", BriefFor(ChairKind.Supervisor));
    }

    /// <remarks>
    /// The section exists even with nothing in it, and says the absence is itself worth knowing. A
    /// briefing that silently dropped the section would read as if a note had never been expected.
    /// </remarks>
    [Fact]
    public void The_predecessor_section_is_present_and_honest_about_being_empty()
    {
        var brief = BriefFor(ChairKind.Worker);

        Assert.Contains("WHAT YOUR PREDECESSOR LEFT YOU", brief);
        Assert.Contains("it did not write one", brief);
    }

    /// <remarks>
    /// Fenced even when empty. The note is re-read by every session that follows in that chair, for
    /// ever, so the fence is a property of the slot rather than of what happens to be in it today.
    /// </remarks>
    [Fact]
    public void The_predecessor_slot_is_fenced_as_untrusted_even_when_there_is_no_predecessor()
    {
        var brief = BriefFor(ChairKind.Worker);

        Assert.Contains("<<<UNTRUSTED", brief);
        Assert.Contains("UNTRUSTED>>>", brief);
    }

    [Fact]
    public void A_chair_nobody_is_sitting_in_cannot_be_briefed_and_says_so()
    {
        var (host, engine, repo, paths) = Rig();

        Assert.Throws<InvalidOperationException>(
            () => ChairBriefing.For(host, engine, repo, paths, ChairKind.Worker));
    }

    /// <remarks>
    /// One source for both. Two copies of this text would drift, and the copy that drifts is the one
    /// nobody reads until a chair rotates at four in the morning.
    /// </remarks>
    [Fact]
    public void A_successor_and_a_first_session_are_briefed_by_the_same_composition()
    {
        var (host, engine, repo, paths) = Rig();
        new CharterStore(paths).EnsureSeeded("finish the project");
        host.Seat(ChairKind.Worker);

        var brief = ChairBriefing.For(host, engine, repo, paths, ChairKind.Worker, "what I knew and never wrote");

        Assert.Contains("what I knew and never wrote", brief);
        Assert.Contains("You are the Worker chair", brief);
    }
}
