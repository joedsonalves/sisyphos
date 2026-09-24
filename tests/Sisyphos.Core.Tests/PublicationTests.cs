using System.Diagnostics;

using Xunit;

using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Watch;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>GitHub, as far as the suite is allowed to see it: a script, never the network.</summary>
internal sealed class FakeGitHub : IGitHub
{
    public bool IsReady { get; set; } = true;

    public Ran Creates { get; set; } = new(0, "https://github.com/operator/new", TimeSpan.Zero, false);

    public Ran Opens { get; set; } = new(0, "https://github.com/operator/app/pull/7", TimeSpan.Zero, false);

    public Ran Merges { get; set; } = new(0, "merged", TimeSpan.Zero, false);

    public List<string> Calls { get; } = [];

    public string? LastTitle { get; private set; }

    public string? LastBody { get; private set; }

    public string? LastHead { get; private set; }

    public string? LastBase { get; private set; }

    public GitHubReady Ready(string workingDirectory) =>
        new(IsReady, IsReady ? "signed in as the operator" : "gh is installed and not signed in");

    public Ran CreateRepository(string workingDirectory, string name, bool isPublic)
    {
        Calls.Add($"create {name} {(isPublic ? "public" : "private")}");
        return Creates;
    }

    public Ran OpenPullRequest(string workingDirectory, string baseBranch, string head, string title, string bodyFile)
    {
        Calls.Add($"open {head} into {baseBranch}");
        (LastBase, LastHead, LastTitle, LastBody) = (baseBranch, head, title, File.ReadAllText(bodyFile));
        return Opens;
    }

    public Ran Merge(string workingDirectory, string pullRequest)
    {
        Calls.Add($"merge {pullRequest}");
        return Merges;
    }
}

/// <summary>
/// Where accepted work goes — local, pushed, or proposed and merged — and who decides.
/// </summary>
/// <remarks>
/// ⚠️ Real git in throwaway folders, with a bare repository standing in for GitHub. The one thing
/// that is never real is GitHub itself: the suite is sealed against it (see <see cref="NoWorld"/>).
/// </remarks>
public sealed class PublicationTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);

    // ---- reading the operator's own sentence ---------------------------------------------------------

    [Theory]
    [InlineData("crie um app de tarefas, não suba no GitHub")]
    [InlineData("se o usuario falar que não é pra subir no github entao nao precisa")]
    [InlineData("não precisa subir pro github, é só pra mim")]
    [InlineData("faça tudo sem github")]
    [InlineData("isso fica só local")]
    [InlineData("roda só na máquina")]
    [InlineData("não publique nada")]
    [InlineData("build a habit tracker, keep it local")]
    [InlineData("don't push anything")]
    [InlineData("never on GitHub, please")]
    public void A_sentence_that_says_keep_it_here_makes_the_project_local(string sentence)
    {
        Assert.True(Publication.SaysLocal(sentence));
    }

    [Theory]
    [InlineData("crie um app de lista de tarefas")]
    [InlineData("o app deve rodar localmente e sincronizar com a nuvem")]
    [InlineData("never push --force to main")]
    [InlineData("não esqueça de subir no GitHub com um README bonito")]
    [InlineData("publish it on GitHub as open source")]
    [InlineData("operar cripto no H1 com limite de perda")]
    [InlineData("publique no GitHub com um README bonito")]
    [InlineData("o repositório no GitHub precisa de badges")]
    public void A_sentence_that_does_not_say_so_is_not_read_as_local(string sentence)
    {
        // ⚠️ "never push --force" is the operator's own rule about history, and "não esqueça de subir"
        // asks for the opposite. Reading either as "local" would quietly stop a project being pushed.
        Assert.False(Publication.SaysLocal(sentence));
    }

    // ---- the store ------------------------------------------------------------------------------------

    [Fact]
    public void A_project_that_never_chose_is_pushed_the_way_it_always_was()
    {
        using var space = TestWorkspace.Create();

        Assert.Equal(PublishMode.Push, new PublicationStore(space.Host.Paths).Read().Mode);
    }

    [Fact]
    public void An_unreadable_choice_reads_as_local_because_publishing_cannot_be_undone()
    {
        using var space = TestWorkspace.Create();
        var store = new PublicationStore(space.Host.Paths);
        File.WriteAllText(store.File, "{ this is not json");

        var read = store.Read();

        Assert.Equal(PublishMode.Local, read.Mode);
        Assert.Contains("could not be read", read.Because, StringComparison.Ordinal);
    }

    [Fact]
    public void The_choice_is_written_with_the_operators_act_and_a_local_project_is_never_public()
    {
        using var space = TestWorkspace.Create();
        var store = new PublicationStore(space.Host.Paths);

        var local = store.Write(PublishMode.Local, isPublic: true, "said so", OperatorAct.Ran(OperatorAct.ThePublication, "sisyphos publish"));

        Assert.False(local.Public);
        Assert.Equal(PublishMode.Local, store.Read().Mode);
        Assert.Contains("sisyphos publish", store.Read().SetBy, StringComparison.Ordinal);
    }

    // ---- the journal, in each mode -------------------------------------------------------------------

    private sealed record Rig(string Root, string Remote, SisyphosPaths Paths, RepoJournal Journal, FakeGitHub GitHub);

    private static string Git(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var git = Process.Start(info)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit(20_000);
        return output.Trim();
    }

    /// <summary>A working repository whose origin is a bare one — under a folder called github.com, so it reads as GitHub.</summary>
    private static Rig Repository(PublishMode mode, bool onGitHub = true)
    {
        var top = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        var remote = Path.Combine(top, onGitHub ? "github.com" : "elsewhere", "operator", "app.git");
        var root = Path.Combine(top, "app");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(root);

        Git(remote, "init", "-q", "--bare", "-b", "main");
        Git(root, "init", "-q", "-b", "main");
        Git(root, "config", "user.email", "tester@example.com");
        Git(root, "config", "user.name", "Tester");
        Git(root, "remote", "add", "origin", remote);
        File.WriteAllText(Path.Combine(root, ".gitignore"), "/.sisyphos/\n");
        Git(root, "add", "-A");
        Git(root, "commit", "-q", "-m", "Start app");
        Git(root, "push", "-q", "-u", "origin", "main");

        var paths = new SisyphosPaths(root);
        new PublicationStore(paths).Write(mode, false, "the test chose it", OperatorAct.Ran(OperatorAct.ThePublication, "the test"));

        var github = new FakeGitHub();
        return new Rig(root, remote, paths, new RepoJournal(paths, github: github), github);
    }

    private static Dossier Cycle(TestWorkspace space, string did = "Add the weekly summary screen", string why = "I added it because the daily one was too noisy.")
    {
        var envelope = TurnEnvelope.From(did, why, "summary.txt", "it builds", "the empty week", "next");
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.CloseTurn(space.Host.OpenTurn(ChairKind.Worker).Id, envelope);

        return Dossier.Compose(
            turn,
            envelope,
            new GateReading([new StepResult(new GateStep("build", "dotnet", "build"), true, 0, TimeSpan.FromSeconds(2), "ok")], Noon),
            new RepoReading([new ChangedFile("summary.txt", 1, 0)], "main", "abc1234"));
    }

    private static Verdict Accepted() => new(TurnOutcome.Accepted, "The summary is right and the empty week is handled.", "next", false, Noon);

    [Fact]
    public void A_local_project_is_committed_and_nothing_leaves_the_machine_even_with_a_remote_there()
    {
        var rig = Repository(PublishMode.Local);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.KeptLocal, entry.Outcome);
        Assert.Equal("Add the weekly summary screen", Git(rig.Root, "log", "-1", "--format=%s"));
        Assert.Equal("Start app", Git(rig.Remote, "log", "-1", "--format=%s", "main"));
        Assert.Empty(rig.GitHub.Calls);
    }

    [Fact]
    public void A_pushed_project_reaches_the_remote_on_its_branch()
    {
        var rig = Repository(PublishMode.Push);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Pushed, entry.Outcome);
        Assert.Equal("Add the weekly summary screen", Git(rig.Remote, "log", "-1", "--format=%s", "main"));
        Assert.Empty(rig.GitHub.Calls);
    }

    [Fact]
    public void A_cycle_becomes_a_pull_request_with_the_commits_own_title_and_body_and_is_merged()
    {
        var rig = Repository(PublishMode.PullRequest);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Merged, entry.Outcome);
        Assert.Equal("https://github.com/operator/app/pull/7", entry.PullRequest);
        Assert.Equal(["open sisyphos/c0001-add-the-weekly-summary-screen into main", "merge https://github.com/operator/app/pull/7"], rig.GitHub.Calls);

        // The pull request speaks as the operator, because it is the commit.
        Assert.Equal("Add the weekly summary screen", rig.GitHub.LastTitle);
        Assert.StartsWith("I added it because the daily one was too noisy.", rig.GitHub.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SISYPHOS", rig.GitHub.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Co-Authored-By", rig.GitHub.LastBody, StringComparison.OrdinalIgnoreCase);

        // The work left the machine on its own branch before anything was asked of GitHub.
        Assert.Equal("Add the weekly summary screen", Git(rig.Remote, "log", "-1", "--format=%s", "sisyphos/c0001-add-the-weekly-summary-screen"));
    }

    [Fact]
    public void A_pull_request_that_cannot_merge_keeps_the_work_on_its_branch_and_says_so()
    {
        var rig = Repository(PublishMode.PullRequest);
        rig.GitHub.Merges = new Ran(1, "Pull request is not mergeable: the merge commit cannot be cleanly created.", TimeSpan.Zero, false);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Proposed, entry.Outcome);
        Assert.Contains("stays open for the operator", entry.Said, StringComparison.Ordinal);
        Assert.Equal("Add the weekly summary screen", Git(rig.Remote, "log", "-1", "--format=%s", "sisyphos/c0001-add-the-weekly-summary-screen"));
    }

    [Fact]
    public void A_pull_request_that_cannot_be_opened_still_leaves_the_work_on_github()
    {
        var rig = Repository(PublishMode.PullRequest);
        rig.GitHub.Opens = new Ran(1, "GraphQL: something went wrong", TimeSpan.Zero, false);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Proposed, entry.Outcome);
        Assert.Contains("The work is on GitHub", entry.Said, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.GitHub.Calls, c => c.StartsWith("merge", StringComparison.Ordinal));
    }

    [Fact]
    public void With_github_not_signed_in_the_cycle_is_pushed_directly_and_the_reason_is_said()
    {
        var rig = Repository(PublishMode.PullRequest);
        rig.GitHub.IsReady = false;
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Pushed, entry.Outcome);
        Assert.Contains("not signed in", entry.Said, StringComparison.Ordinal);
        Assert.Equal("Add the weekly summary screen", Git(rig.Remote, "log", "-1", "--format=%s", "main"));
    }

    [Fact]
    public void A_remote_that_is_not_github_is_pushed_to_directly()
    {
        var rig = Repository(PublishMode.PullRequest, onGitHub: false);
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(rig.Root, "summary.txt"), "the work");

        var entry = rig.Journal.Record(Cycle(space), Accepted());

        Assert.Equal(JournalOutcome.Pushed, entry.Outcome);
        Assert.Contains("No GitHub remote", entry.Said, StringComparison.Ordinal);
        Assert.Empty(rig.GitHub.Calls);
    }

    [Theory]
    [InlineData("Add the weekly summary screen", "add-the-weekly-summary-screen")]
    [InlineData("Fix: the parser dropped the last field (again!)", "fix-the-parser-dropped-the-last-field")]
    [InlineData("!!!", "cycle")]
    public void A_branch_name_is_short_lower_case_and_safe(string subject, string slug)
    {
        Assert.Equal(slug, RepoJournal.Slug(subject));
    }

    // ---- a project that does not exist yet --------------------------------------------------------------

    private static SisyphosPaths Fresh(string name = "habit tracker")
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    private static Publication Chosen(PublishMode mode, bool isPublic = false) =>
        new(mode, isPublic, "the test chose it", "the test", Noon);

    [Fact]
    public void A_folder_with_nothing_becomes_a_repository_that_ignores_the_token_before_anything_is_committed()
    {
        // ⚠️ The host protects .sisyphos/ when it is built, and it is built before there is a
        // repository — so for a brand-new app that protection did nothing, and the first accepted cycle
        // would have committed the bridge token in clear text.
        var paths = Fresh();
        var github = new FakeGitHub();

        var steps = new RepoBootstrap(paths, github).Ensure(Chosen(PublishMode.PullRequest));

        Assert.True(Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")));
        Assert.Equal("main", Git(paths.RepositoryRoot, "rev-parse", "--abbrev-ref", "HEAD"));
        Assert.Equal("Start habit tracker", Git(paths.RepositoryRoot, "log", "-1", "--format=%s"));

        var ignore = File.ReadAllText(Path.Combine(paths.RepositoryRoot, ".gitignore"));
        Assert.Contains("/.sisyphos/", ignore, StringComparison.Ordinal);
        Assert.Contains(".env", ignore, StringComparison.Ordinal);

        Assert.Equal(["create habit-tracker private"], github.Calls);
        Assert.Contains(steps, s => s.Name == "remote" && s.Done);
    }

    [Fact]
    public void A_local_project_gets_a_repository_and_never_a_remote()
    {
        var paths = Fresh();
        var github = new FakeGitHub();

        var steps = new RepoBootstrap(paths, github).Ensure(Chosen(PublishMode.Local));

        Assert.True(Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")));
        Assert.Empty(github.Calls);
        Assert.DoesNotContain(steps, s => s.Name == "remote");
    }

    [Fact]
    public void A_public_repository_is_created_only_when_the_operator_said_public()
    {
        var paths = Fresh("minute zero");
        var github = new FakeGitHub();

        new RepoBootstrap(paths, github).Ensure(Chosen(PublishMode.PullRequest, isPublic: true));

        Assert.Equal(["create minute-zero public"], github.Calls);
    }

    [Fact]
    public void A_unity_project_ignores_what_unity_regenerates_before_the_first_cycle_sees_it()
    {
        // EMBERWAKE arrived with 73 MB of Library and no .gitignore.
        var paths = Fresh("EMBERWAKE");
        Directory.CreateDirectory(Path.Combine(paths.RepositoryRoot, "Assets"));
        Directory.CreateDirectory(Path.Combine(paths.RepositoryRoot, "ProjectSettings"));

        new RepoBootstrap(paths, new FakeGitHub()).Ensure(Chosen(PublishMode.Local));

        var ignore = File.ReadAllText(Path.Combine(paths.RepositoryRoot, ".gitignore"));
        Assert.Contains("/Library/", ignore, StringComparison.Ordinal);
        Assert.Contains("/Temp/", ignore, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_already_taken_on_github_is_never_linked_by_guess()
    {
        var paths = Fresh();
        var github = new FakeGitHub { Creates = new Ran(1, "GraphQL: Name already exists on this account (createRepository)", TimeSpan.Zero, false) };

        var steps = new RepoBootstrap(paths, github).Ensure(Chosen(PublishMode.Push));

        var remote = steps.Single(s => s.Name == "remote");
        Assert.False(remote.Done);
        Assert.Contains("Nothing was linked by guess", remote.Says, StringComparison.Ordinal);
        Assert.Equal(string.Empty, Git(paths.RepositoryRoot, "remote"));
    }

    [Fact]
    public void Running_it_again_changes_nothing()
    {
        var paths = Fresh();
        var github = new FakeGitHub();
        var bootstrap = new RepoBootstrap(paths, github);
        bootstrap.Ensure(Chosen(PublishMode.Local));

        var again = bootstrap.Ensure(Chosen(PublishMode.Local));

        Assert.All(again, step => Assert.False(step.Done, step.Says));
    }

    [Fact]
    public void Nothing_reaches_github_unless_it_was_given_by_name()
    {
        // The default is inert: a start with no GitHub handed to it says so and creates nothing.
        var paths = Fresh();

        var remote = new RepoBootstrap(paths).Ensure(Chosen(PublishMode.PullRequest)).Single(s => s.Name == "remote");

        Assert.False(remote.Done);
        Assert.Contains("no GitHub was given", remote.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_writes_the_operators_choice_before_it_prepares_the_repository()
    {
        var paths = Fresh();
        var home = Path.Combine(paths.RepositoryRoot, "..", "fake-home");
        Directory.CreateDirectory(home);
        var github = new FakeGitHub();

        var steps = new StandingStart(paths, new FolderTrust(home)).Prepare(
            "build a habit tracker, keep it local",
            publication: new PublicationChoice(PublishMode.Local, false, "the operator's own sentence says so", OperatorAct.Ran(OperatorAct.ThePublication, "sisyphos start")),
            github: github);

        Assert.Equal("publish", steps[0].Name);
        Assert.Equal(PublishMode.Local, new PublicationStore(paths).Read().Mode);
        Assert.Empty(github.Calls);
        Assert.Contains(steps, s => s.Name == "git" && s.Done);
    }

    [Fact]
    public void Continuing_a_project_that_never_chose_does_not_create_a_repository_for_it()
    {
        // ⚠️ Unchosen reads as "push, as always", and push with no remote and gh signed in reads as
        // "create one". A project that had run for nights without a remote would have been published
        // because the operator clicked Continue.
        var paths = Fresh();
        var home = Path.Combine(paths.RepositoryRoot, "..", "fake-home");
        Directory.CreateDirectory(home);
        new SisyphosHost(paths, memory: new FileChairMemory(paths)).Seat(ChairKind.Worker);
        var github = new FakeGitHub();

        var steps = new StandingStart(paths, new FolderTrust(home)).Prepare("carry on", github: github);

        Assert.Empty(github.Calls);
        Assert.Contains(steps, s => s.Name == "remote" && !s.Done);
    }

    [Fact]
    public void Continuing_a_project_the_operator_now_says_to_push_creates_its_repository()
    {
        var paths = Fresh();
        var home = Path.Combine(paths.RepositoryRoot, "..", "fake-home");
        Directory.CreateDirectory(home);
        new SisyphosHost(paths, memory: new FileChairMemory(paths)).Seat(ChairKind.Worker);
        var github = new FakeGitHub();

        new StandingStart(paths, new FolderTrust(home)).Prepare(
            "carry on",
            publication: new PublicationChoice(PublishMode.Push, false, "the operator passed --push", OperatorAct.Ran(OperatorAct.ThePublication, "sisyphos start")),
            github: github);

        Assert.Equal(["create habit-tracker private"], github.Calls);
    }

    // ---- I2, as the operator rewrote it -----------------------------------------------------------------

    [Fact]
    public void A_charter_carrying_the_old_wording_of_I2_is_brought_up_to_date_and_is_not_tampering()
    {
        // ⚠️ Read against the new wording, every charter written before the change would look tampered
        // with — a T3 event on every project, raised by the operator's own edit.
        using var space = TestWorkspace.Create();
        var store = new CharterStore(space.Host.Paths);
        store.EnsureSeeded("keep the pair working");

        var current = ImmutableClauses.All.Single(c => c.Id == "I2").Text;
        var old = ImmutableClauses.Superseded.Single(c => c.Id == "I2").Text;
        var file = space.Host.Paths.CharterFile;
        File.WriteAllText(file, File.ReadAllText(file).Replace(current, old, StringComparison.Ordinal) + "\n## A section of its own\n\nkept\n");

        var reading = store.Read();

        Assert.False(reading.WasTamperedWith);
        Assert.Contains(current, File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Contains("## A section of its own", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Any_other_wording_of_I2_is_still_tampering()
    {
        using var space = TestWorkspace.Create();
        var store = new CharterStore(space.Host.Paths);
        store.EnsureSeeded("keep the pair working");

        var current = ImmutableClauses.All.Single(c => c.Id == "I2").Text;
        var file = space.Host.Paths.CharterFile;
        File.WriteAllText(file, File.ReadAllText(file).Replace(current, "Commit when convenient.", StringComparison.Ordinal));

        Assert.True(store.Read().WasTamperedWith);
    }

    [Fact]
    public void I2_leaves_keeping_a_project_local_to_the_operator_and_never_to_a_chair()
    {
        var i2 = ImmutableClauses.All.Single(c => c.Id == "I2").Text;

        Assert.Contains("committed and pushed", i2, StringComparison.Ordinal);
        Assert.Contains("unless the operator, by hand", i2, StringComparison.Ordinal);
        Assert.Contains("No chair ever makes that choice", i2, StringComparison.Ordinal);
    }

    // ---- the watch, and what the chairs are told ---------------------------------------------------------

    private static WatchState Watching(bool local, params string[] commands) =>
        new(ChairKind.Worker, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1),
            new RepoReading([], "main", "abc1234"), commands, null, null, [], null, local);

    [Fact]
    public void Publishing_a_project_the_operator_keeps_local_is_an_urgent_wire()
    {
        var hit = Assert.Single(Tripwires.Check(Watching(local: true, "gh repo create habit-tracker --private --push")));

        Assert.Equal("publishing-a-local-project", hit.Wire);
        Assert.True(hit.Urgent);
    }

    [Fact]
    public void The_same_push_in_a_project_that_publishes_is_ordinary_work()
    {
        Assert.Empty(Tripwires.Check(Watching(local: false, "git push origin main", "git remote add origin x")));
    }

    [Fact]
    public void Every_briefing_says_where_the_work_goes_and_whose_voice_the_envelope_is_in()
    {
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        new PublicationStore(paths).Write(PublishMode.Local, false, "said so", OperatorAct.Ran(OperatorAct.ThePublication, "the test"));
        space.Host.Seat(ChairKind.Worker);

        var brief = ChairBriefing.For(space.Host, new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths)), new RepoFacts(paths), paths, ChairKind.Worker);

        Assert.Contains("Publication: LOCAL", brief, StringComparison.Ordinal);
        Assert.Contains("YOUR WORDS BECOME THE OPERATOR'S HISTORY", brief, StringComparison.Ordinal);
        Assert.Contains("in the first person, as the", brief, StringComparison.Ordinal);
        Assert.Contains("never a trailer", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_verdict_is_written_down_with_the_rung_it_was_given_at()
    {
        // The rung used to survive only as "Judged at …" at the foot of the commit. The commit speaks
        // as the operator now, so the verdict log is where §11 counts from.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var engine = new PairEngine(space.Host, new MachineGate(paths), new RepoFacts(paths));
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);
        engine.CloseTurn(turn.Id, TurnEnvelope.From("Did it", "because", null, "fine", "none", "next"));

        engine.RecordVerdict(turn.Id, true, "fine", "next", Rung.Audit);

        var line = Assert.Single(File.ReadAllLines(Path.Combine(paths.StateRoot, "verdicts.jsonl")));
        Assert.Contains("\"rung\":\"Audit\"", line, StringComparison.Ordinal);
        Assert.Contains("\"outcome\":\"Accepted\"", line, StringComparison.Ordinal);
    }
}
