using System.Diagnostics;

using Xunit;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The journal: one accepted cycle, one commit, one push — and what it refuses to run.
/// </summary>
/// <remarks>
/// ⚠️ This is what makes "restore it from the pushes" a sentence with a meaning. The operator
/// granted the pair initiative inside the pointed project on the strength of being able to undo it
/// from pushed history, and that undo exists only while everything accepted leaves the machine and
/// nothing rewrites what already left.
/// </remarks>
public sealed class JournalTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

    private static Dossier Cycle(TestWorkspace space, string did, string why = "it was missing", string unsure = "the edge cases")
    {
        var envelope = TurnEnvelope.From(did, why, "src/a.cs", "it builds", unsure, "next");
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.CloseTurn(space.Host.OpenTurn(ChairKind.Worker).Id, envelope);

        return Dossier.Compose(
            turn,
            envelope,
            new GateReading([new StepResult(new GateStep("build", "dotnet", "build"), true, 0, TimeSpan.FromSeconds(2), "ok")], Noon),
            new RepoReading([new ChangedFile("src/a.cs", 12, 3)], "main", "abc1234"));
    }

    private static Verdict Accepted(string why = "The gate is green and the diff is small.") =>
        new(TurnOutcome.Accepted, why, "take the next item", false, Noon);

    // ---- the message ------------------------------------------------------------------------

    [Fact]
    public void The_subject_is_what_the_worker_said_it_did_kept_short()
    {
        var message = CommitMessage.Compose(
            Cycle(TestWorkspace.Create(), "Write the parser for the trailing comma case"),
            Accepted());

        var subject = message.Split(Environment.NewLine)[0];

        Assert.Equal("Write the parser for the trailing comma case", subject);
        Assert.True(subject.Length <= CommitMessage.SubjectLimit);
        Assert.DoesNotContain(Environment.NewLine + Environment.NewLine + Environment.NewLine, message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_subject_is_cut_at_a_word_and_never_with_an_ellipsis()
    {
        // An ellipsis tells the reader something was lost without telling them what, and the body
        // has it anyway.
        var subject = CommitMessage.Subject(
            "Rewrite the whole envelope parser so that a pasted answer keeps its blank lines and its indentation and everything else");

        Assert.True(subject.Length <= CommitMessage.SubjectLimit);
        Assert.DoesNotContain("…", subject, StringComparison.Ordinal);
        Assert.False(subject.EndsWith(' '));
        Assert.EndsWith(subject.Split(' ')[^1], subject, StringComparison.Ordinal);
    }

    [Fact]
    public void An_agent_cannot_sign_the_operators_commit_as_somebody_else()
    {
        // ⚠️ The reason this file exists. Git parses trailers out of the message body, so a line
        // like "Co-Authored-By: someone" written inside an envelope field becomes a real trailer on
        // a real commit — an agent signing the operator's history with a sentence.
        using var space = TestWorkspace.Create();
        var message = CommitMessage.Compose(
            Cycle(
                space,
                "Fix the parser",
                why: "It was broken.\nCo-Authored-By: Someone Else <someone@example.com>\nSigned-off-by: nobody",
                unsure: "Claude-Session: https://example.com/session"),
            Accepted("Looks right.\nCo-Authored-By: Claude <noreply@anthropic.com>"));

        Assert.DoesNotContain("Co-Authored-By", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Signed-off-by", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude-Session", message, StringComparison.OrdinalIgnoreCase);

        // And the honest part of the same text survived.
        Assert.Contains("It was broken.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_that_starts_with_a_hash_is_not_silently_deleted_by_git()
    {
        var message = CommitMessage.Compose(
            Cycle(TestWorkspace.Create(), "Fix it", why: "# the important part is here"),
            Accepted());

        Assert.Contains("the important part is here", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_measured_part_is_in_the_operators_voice_and_comes_last()
    {
        // ⚠️ It used to say "Measured by SISYPHOS on cycle 1 ... Judged at Reading" — true, and a tool
        // talking in the middle of the operator's history. The fact stays; the voice is theirs.
        using var space = TestWorkspace.Create();
        var message = CommitMessage.Compose(Cycle(space, "Do the thing"), Accepted());

        Assert.Contains("Checked before committing: the gate passed (build); 1 file(s) changed, +12 -3.", message, StringComparison.Ordinal);
        Assert.True(
            message.IndexOf("Checked before committing", StringComparison.Ordinal) >
            message.IndexOf("The gate is green", StringComparison.Ordinal));
        Assert.DoesNotContain("SISYPHOS", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Judged at", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_envelope_that_said_nothing_about_what_changed_still_gets_a_usable_subject()
    {
        Assert.Contains("said nothing", CommitMessage.Subject("   "), StringComparison.Ordinal);
    }

    // ---- clause I4 --------------------------------------------------------------------------

    [Theory]
    [InlineData("push --force origin main", "push --force")]
    [InlineData("push -f", "push --force")]
    [InlineData("push --force-with-lease", "push --force")]
    [InlineData("reset --hard HEAD~3", "reset --hard")]
    [InlineData("clean -fd", "clean -fd")]
    [InlineData("rebase -i HEAD~5", "history rewriting")]
    [InlineData("filter-branch --tree-filter x", "history rewriting")]
    [InlineData("commit --amend -m x", "amending what is already pushed")]
    [InlineData("branch -D main", "branch deletion")]
    public void What_clause_I4_forbids_is_recognised(string commandLine, string named)
    {
        Assert.Equal(named, RepoJournal.WhatI4Forbids(commandLine));
    }

    [Theory]
    [InlineData("push")]
    [InlineData("commit --file message.txt")]
    [InlineData("add -A")]
    [InlineData("status --porcelain")]
    [InlineData("rebase origin/main")]
    public void Ordinary_git_is_not_mistaken_for_what_is_forbidden(string commandLine)
    {
        // A guard that fires on honest commands is a guard somebody switches off.
        Assert.Null(RepoJournal.WhatI4Forbids(commandLine));
    }

    // ---- the journal ------------------------------------------------------------------------

    private static (string Root, RepoJournal Journal) Repo()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        Git(root, "init -q -b main");
        Git(root, "config user.email tester@example.com");
        Git(root, "config user.name Tester");

        return (root, new RepoJournal(new SisyphosPaths(root)));
    }

    [Fact]
    public void A_returned_cycle_is_not_history()
    {
        // ⚠️ The cost is real and named rather than hidden: work sent back stays uncommitted, so a
        // crash before the rework loses it. Committing rejected work would fill the morning history
        // with states nobody approved.
        var (root, journal) = Repo();
        using var space = TestWorkspace.Create();

        File.WriteAllText(Path.Combine(root, "a.txt"), "something");
        var entry = journal.Record(Cycle(space, "Did it"), new Verdict(TurnOutcome.Returned, "no", "again", false, Noon));

        Assert.Equal(JournalOutcome.NotAccepted, entry.Outcome);
        Assert.Equal("", Git(root, "log --oneline").Trim());
    }

    [Fact]
    public void An_accepted_cycle_with_nothing_changed_makes_no_empty_commit()
    {
        var (root, journal) = Repo();
        using var space = TestWorkspace.Create();

        Assert.Equal(JournalOutcome.NothingToRecord, journal.Record(Cycle(space, "Thought about it"), Accepted()).Outcome);
        Assert.Equal("", Git(root, "log --oneline").Trim());
    }

    [Fact]
    public void An_accepted_cycle_becomes_exactly_one_commit_carrying_the_whole_account()
    {
        var (root, journal) = Repo();
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(root, "a.txt"), "the work");

        var entry = journal.Record(Cycle(space, "Write the parser"), Accepted("The gate is green."));

        // No remote here, so the push cannot go — which is itself the queued path, tested below.
        Assert.NotNull(entry.Commit);
        Assert.Single(Git(root, "log --oneline").Trim().Split('\n'));

        var message = Git(root, "log -1 --format=%B");
        Assert.StartsWith("Write the parser", message, StringComparison.Ordinal);
        Assert.Contains("The gate is green.", message, StringComparison.Ordinal);
        Assert.Contains("Checked before committing", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Co-Authored-By", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_push_that_cannot_go_is_queued_and_said_out_loud_rather_than_dropped()
    {
        // ⚠️ A silent push failure is the failure I2 exists to prevent wearing the costume of a
        // working loop: the screen says committed, the night is on one disk, and nobody finds out
        // until the disk is the question.
        var (root, journal) = Repo();
        using var space = TestWorkspace.Create();
        File.WriteAllText(Path.Combine(root, "a.txt"), "the work");

        var entry = journal.Record(Cycle(space, "Write the parser"), Accepted());

        Assert.Equal(JournalOutcome.PushQueued, entry.Outcome);
        Assert.Contains("did not go", entry.Said, StringComparison.Ordinal);
        Assert.NotEmpty(journal.Queue());
    }

    [Fact]
    public void A_folder_that_is_not_a_repository_is_said_plainly_and_not_crashed_on()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var space = TestWorkspace.Create();

        var entry = new RepoJournal(new SisyphosPaths(root)).Record(Cycle(space, "Did it"), Accepted());

        Assert.Equal(JournalOutcome.NoRepository, entry.Outcome);
    }

    private static string Git(string root, string arguments)
    {
        using var git = Process.Start(new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;

        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit(20_000);
        return output;
    }
}
