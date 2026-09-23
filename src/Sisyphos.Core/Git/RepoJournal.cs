using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Git;

/// <summary>What happened when a cycle tried to become a commit.</summary>
public enum JournalOutcome
{
    Committed,

    /// <summary>Committed here and pushed. The only state clause I2 is satisfied by.</summary>
    Pushed,

    /// <summary>Nothing changed on disk, so there is nothing to record.</summary>
    NothingToRecord,

    /// <summary>The turn was returned, not accepted. Returned work is not history yet.</summary>
    NotAccepted,

    /// <summary>Committed, and the push did not go. Queued, never dropped.</summary>
    PushQueued,

    /// <summary>Not a git repository.</summary>
    NoRepository,

    /// <summary>Committed, and deliberately not pushed: the operator keeps this project local.</summary>
    KeptLocal,

    /// <summary>Committed, pushed to its own branch, opened as a pull request and merged.</summary>
    Merged,

    /// <summary>Committed and pushed to its own branch; the pull request could not be opened or merged.</summary>
    Proposed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Commit">The short hash, when one was made.</param>
/// <param name="Said">What to tell the operator and the pair.</param>
/// <param name="Unpushed">How many commits are waiting to leave this machine.</param>
/// <param name="PullRequest">The pull request the cycle became, when it became one.</param>
public sealed record JournalEntry(JournalOutcome Outcome, string? Commit, string Said, int Unpushed, string? PullRequest = null);

/// <summary>
/// Turns each accepted cycle into a commit and a push, and refuses what clause I4 forbids.
/// </summary>
/// <remarks>
/// ⚠️ <b>This is what makes "restore it from the pushes" a sentence with a meaning.</b> The operator
/// granted the pair initiative inside the pointed project on the strength of being able to undo it
/// from the pushed history. That undo exists only if two things hold: everything accepted actually
/// leaves this machine (I2), and nothing rewrites what already left (I4). Both live here.
///
/// ⚠️ <b>A returned cycle does not commit</b>, and the cost of that is worth naming rather than
/// hiding: work the supervisor sent back stays uncommitted on disk, so a crash before the rework
/// loses it. The alternative — committing rejected work — fills the history the operator reads
/// every morning with states nobody approved, and makes "restore to the last good commit" a search
/// instead of a step back. The rework is usually one turn away; a confusing history is for ever.
/// </remarks>
/// <remarks>
/// ⚠️ <b>Where a commit goes is the operator's choice, read on every cycle</b> (<see cref="PublicationStore"/>):
/// local, pushed, or proposed as a pull request and merged. The commit itself happens in all three —
/// clause I2 says every accepted change is committed, and only the operator decides it stays here.
/// </remarks>
public sealed class RepoJournal(SisyphosPaths paths, TimeProvider? clock = null, IGitHub? github = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IGitHub _github = github ?? NoGitHub.Instance;
    private readonly PublicationStore _publication = new(paths, clock);

    /// <summary>
    /// The git that clause I4 forbids, matched on the command line before it runs.
    /// </summary>
    /// <remarks>
    /// ⚠️ In the tool, not only in the charter. A rule that exists only as a sentence in a document
    /// the loop reads is a rule the loop can talk itself out of at four in the morning — and these
    /// particular sentences are the ones protecting the operator's ability to undo anything at all.
    /// </remarks>
    private static readonly (string Name, Regex Shape)[] Forbidden =
    [
        ("push --force", new Regex(@"\bpush\b.*(--force\b|--force-with-lease\b|\s-f\b)", RegexOptions.IgnoreCase)),
        ("reset --hard", new Regex(@"\breset\b.*--hard", RegexOptions.IgnoreCase)),
        ("clean -fd", new Regex(@"\bclean\b.*-[a-z]*f", RegexOptions.IgnoreCase)),
        // A word boundary before a dash matches nothing: "rebase -i" has a space then a
        // hyphen, and neither is a word character, so -i never fires. The first version of
        // this pattern let interactive rebase straight through, which is the one shape of
        // history rewriting an agent is most likely to reach for.
        ("history rewriting", new Regex(@"\b(rebase\b.*(\s-i\b|--interactive|--onto)|filter-branch|filter-repo)", RegexOptions.IgnoreCase)),
        ("branch deletion", new Regex(@"\bbranch\b.*\s-D\b", RegexOptions.IgnoreCase)),
        ("amending what is already pushed", new Regex(@"\bcommit\b.*--amend", RegexOptions.IgnoreCase)),
    ];

    /// <summary>Names the clause-I4 operation in a git command line, or null when there is none.</summary>
    public static string? WhatI4Forbids(string commandLine) =>
        Forbidden.FirstOrDefault(f => f.Shape.IsMatch(commandLine)).Name;

    private string QueueFile => Path.Combine(paths.StateRoot, "push-queue.json");

    /// <summary>Records an accepted cycle: one commit, then a push.</summary>
    public JournalEntry Record(Dossier dossier, Verdict verdict)
    {
        if (!Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")))
        {
            return new JournalEntry(JournalOutcome.NoRepository, null, "Not a git repository, so nothing can be recorded.", 0);
        }

        if (verdict.Outcome is not TurnOutcome.Accepted)
        {
            return new JournalEntry(
                JournalOutcome.NotAccepted,
                null,
                "The cycle was returned, so nothing is committed. The work stays on disk for the rework.",
                Unpushed());
        }

        if (Git("status --porcelain").Trim().Length == 0)
        {
            return new JournalEntry(JournalOutcome.NothingToRecord, null, "Nothing changed on disk. No commit.", Unpushed());
        }

        // ⚠️ `add -A` stages what is not ignored, which is exactly why the ignore rules matter so
        // much elsewhere. Anything the loop produced that must not be published has to already be
        // ignored by now — this is the moment that decision becomes permanent.
        Git("add -A");

        var message = CommitMessage.Compose(dossier, verdict);
        var file = Path.Combine(paths.StateRoot, "commit-message.txt");
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(file, message, new UTF8Encoding(false));

        // Through a file rather than -m: the message has blank lines, quotes and accents in it, and
        // a message assembled on a command line is a message one shell metacharacter away from
        // being something else.
        var committed = Run($"commit --file \"{file}\" --cleanup=whitespace");

        if (!committed.Ok)
        {
            return new JournalEntry(JournalOutcome.NothingToRecord, null, "git refused the commit: " + committed.Tail(6), Unpushed());
        }

        var hash = Git("rev-parse --short HEAD").Trim();

        return _publication.Read().Mode switch
        {
            PublishMode.Local => new JournalEntry(
                JournalOutcome.KeptLocal,
                hash,
                $"Committed {hash}. This project stays on this machine by the operator's choice, so nothing was pushed.",
                0),
            PublishMode.PullRequest => Propose(hash, dossier.Turn.CycleNumber, message),
            _ => Push(hash),
        };
    }

    /// <summary>
    /// Sends a committed cycle out as a pull request and merges it.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The commit is made here first, on the branch in use, and only then proposed.</b> The next
    /// turn starts on top of accepted work whether or not GitHub answers — so a pull request that cannot
    /// be opened or merged costs a PR, never the work.
    ///
    /// ⚠️ <b>Merged with a merge commit, and the local branch fast-forwards to it.</b> Squash and rebase
    /// each put a different commit on GitHub with the same content; bringing the local branch back in
    /// line would take a reset or a rebase, which is rewriting the history clause I4 protects. A merge
    /// commit has this one as a parent, so nothing here is ever rewritten.
    ///
    /// ⚠️ <b>The branch leaves the machine before anything else is tried</b>, so even a pull request that
    /// fails leaves the work on GitHub, where clause I2 wants it.
    /// </remarks>
    private JournalEntry Propose(string hash, int cycle, string message)
    {
        if (!Git("remote get-url origin").Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            // No GitHub remote to open a pull request on: pushed the ordinary way, and said.
            var plain = Push(hash);
            return plain with { Said = plain.Said + " (No GitHub remote to open a pull request on, so it was pushed directly.)" };
        }

        var ready = _github.Ready(paths.RepositoryRoot);
        if (!ready.Ready)
        {
            var plain = Push(hash);
            return plain with { Said = plain.Said + $" (No pull request: {ready.Says}. It was pushed directly.)" };
        }

        var lines = message.ReplaceLineEndings("\n").Split('\n');
        var subject = lines[0].Trim();
        var body = string.Join(Environment.NewLine, lines.Skip(1)).Trim();

        var baseBranch = Git("rev-parse --abbrev-ref HEAD").Trim();
        var branch = $"sisyphos/c{cycle:D4}-{Slug(subject)}";

        var pushed = Run($"push origin HEAD:refs/heads/{branch}");
        if (!pushed.Ok)
        {
            Remember(hash, pushed.Tail(4));
            return new JournalEntry(
                JournalOutcome.PushQueued,
                hash,
                $"Committed {hash}. It could not be pushed to {branch} and is queued: {pushed.Tail(2)}",
                Unpushed());
        }

        var file = Path.Combine(paths.StateRoot, "pull-request-body.md");
        File.WriteAllText(file, body.Length > 0 ? body : subject, new UTF8Encoding(false));

        var opened = _github.OpenPullRequest(paths.RepositoryRoot, baseBranch, branch, subject, file);
        var url = GitHubCli.UrlIn(opened.Output);

        if (!opened.Ok || url is null)
        {
            return new JournalEntry(
                JournalOutcome.Proposed,
                hash,
                $"Committed {hash} and pushed it to {branch}; the pull request could not be opened: {opened.Tail(2)} " +
                "The work is on GitHub, on that branch.",
                Unpushed());
        }

        var merged = _github.Merge(paths.RepositoryRoot, url);
        if (!merged.Ok)
        {
            return new JournalEntry(
                JournalOutcome.Proposed,
                hash,
                $"Committed {hash} and opened {url}; it could not be merged ({merged.Tail(2)}) and stays open for the operator.",
                Unpushed(),
                url);
        }

        var caughtUp = Run($"pull --ff-only origin {baseBranch}");

        return new JournalEntry(
            JournalOutcome.Merged,
            hash,
            $"Committed {hash}, opened {url} and merged it." +
            (caughtUp.Ok ? string.Empty : $" The local {baseBranch} could not fast-forward to the merge yet: {caughtUp.Tail(2)}"),
            Unpushed(),
            url);
    }

    /// <summary>A branch name out of a commit subject: short, lower case, safe for git and for a URL.</summary>
    public static string Slug(string subject)
    {
        var kept = new string([.. subject.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        var slug = string.Join('-', kept.Split('-', StringSplitOptions.RemoveEmptyEntries));

        if (slug.Length > 40)
        {
            var cut = slug.LastIndexOf('-', 40);
            slug = cut > 10 ? slug[..cut] : slug[..40];
        }

        return slug.Length == 0 ? "cycle" : slug;
    }

    /// <summary>
    /// Pushes, and queues rather than forgets when it cannot.
    /// </summary>
    /// <remarks>
    /// ⚠️ A push that fails silently is the failure clause I2 exists to prevent, wearing the costume
    /// of a working loop: the screen says committed, the night's work is on one disk, and nobody
    /// finds out until the disk is the question. So a failure is written down, counted, and shown.
    /// </remarks>
    public JournalEntry Push(string? hash = null)
    {
        var pushed = Run("push");
        var unpushed = Unpushed();

        if (pushed.Ok)
        {
            Forget();
            return new JournalEntry(JournalOutcome.Pushed, hash, $"Committed {hash} and pushed.", 0);
        }

        Remember(hash, pushed.Tail(4));

        return new JournalEntry(
            JournalOutcome.PushQueued,
            hash,
            $"Committed {hash}. The push did not go and is queued — {unpushed} commit(s) have not left " +
            $"this machine. git said: {pushed.Tail(2)}",
            unpushed);
    }

    /// <summary>How many commits exist here that the remote has not got.</summary>
    /// <remarks>
    /// Asked of git rather than counted from the queue file: the queue records that a push failed,
    /// and git knows the truth even if the queue was lost, written by another process, or the
    /// operator pushed by hand in the meantime.
    /// </remarks>
    public int Unpushed()
    {
        var counted = Git("rev-list --count @{u}..HEAD").Trim();
        return int.TryParse(counted, out var n) ? n : 0;
    }

    /// <summary>Pushes anything waiting. Called on a timer and after the operator fixes the network.</summary>
    public JournalEntry Drain()
    {
        if (_publication.Read().Mode is PublishMode.Local)
        {
            return new JournalEntry(JournalOutcome.KeptLocal, null, "This project stays on this machine by the operator's choice; there is nothing to push.", 0);
        }

        var waiting = Unpushed();
        if (waiting == 0)
        {
            Forget();
            return new JournalEntry(JournalOutcome.Pushed, null, "Nothing waiting to push.", 0);
        }

        return Push(Git("rev-parse --short HEAD").Trim());
    }

    /// <summary>What failed to leave, and when. Shown on the operator's screen.</summary>
    public IReadOnlyList<string> Queue()
    {
        if (!File.Exists(QueueFile))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(QueueFile)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Remember(string? hash, string why)
    {
        var queue = Queue().ToList();
        queue.Add($"{_clock.GetUtcNow():u}  {hash ?? "HEAD"}  {why.ReplaceLineEndings(" ")}");

        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(QueueFile, JsonSerializer.Serialize(queue.TakeLast(50), Json));
    }

    private void Forget()
    {
        try
        {
            File.Delete(QueueFile);
        }
        catch (IOException)
        {
            // The count comes from git, not from this file, so a leftover queue is noise rather
            // than a wrong answer.
        }
    }

    private Ran Run(string arguments)
    {
        // ⚠️ Every git command this class issues goes through here, and here refuses what I4
        // forbids — including a command this class composed itself. A guard that trusts its own
        // caller is a guard that stops working the day somebody adds a caller.
        if (WhatI4Forbids(arguments) is { } forbidden)
        {
            throw new InvalidOperationException(
                $"Clause I4 forbids {forbidden}, and the tool will not run it: '{arguments}'. " +
                "That clause is what makes restoring from the pushed history possible at all.");
        }

        return Shell.Run("git", arguments, paths.RepositoryRoot, TimeSpan.FromMinutes(5));
    }

    private string Git(string arguments) => Run(arguments) is { Ok: true } ran ? ran.Output : string.Empty;
}
