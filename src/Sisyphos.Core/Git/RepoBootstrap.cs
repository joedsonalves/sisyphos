using Sisyphos.Core.Gate;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Git;

/// <param name="Name">What was done, in the words the operator reads at start.</param>
/// <param name="Done">False when it was already the case, or could not be done.</param>
/// <param name="Says">The detail worth reading.</param>
public sealed record BootstrapStep(string Name, bool Done, string Says);

/// <summary>
/// Makes the pointed folder a repository the journal can work in, before the pair starts.
/// </summary>
/// <remarks>
/// ⚠️ <b>Pointing SISYPHOS at a folder that is not a repository used to leave clause I2 with nothing
/// to stand on.</b> EMBERWAKE arrived with no commit, no remote and no <c>.gitignore</c>: there was no
/// history to commit into and nowhere to push, and 73 MB of Unity's <c>Library</c> would have entered
/// every measured diff. "Create an app" starts from exactly that, every time.
///
/// ⚠️ <b>What must never be committed is ignored before anything is.</b> The host protects
/// <c>.sisyphos/</c> when it is built — but it is built before this runs, when there is no repository
/// yet, and the protection does nothing. Found by reading the order, not by losing a token: the first
/// accepted cycle in a brand-new app would have committed the bridge token in clear text.
///
/// Every step is idempotent and says whether it changed anything, because this runs on every start.
/// </remarks>
public sealed class RepoBootstrap(SisyphosPaths paths, IGitHub? github = null)
{
    private readonly IGitHub _github = github ?? NoGitHub.Instance;

    private string Root => paths.RepositoryRoot;

    /// <summary>Build output and dependencies, per stack, recognised by what sits at the root.</summary>
    /// <remarks>
    /// Not a template library: only the stacks this machine actually builds, and only what each one
    /// regenerates. The pair adds anything else it creates — it is authorised to add to
    /// <c>.gitignore</c>, never to remove from it.
    /// </remarks>
    private static readonly (string Stack, Func<string, bool> Is, string[] Ignore)[] Stacks =
    [
        ("Unity", root => Directory.Exists(Path.Combine(root, "Assets")) && Directory.Exists(Path.Combine(root, "ProjectSettings")),
            ["/Library/", "/Temp/", "/Obj/", "/Logs/", "/UserSettings/", "/Build/"]),
        (".NET", root => Directory.EnumerateFiles(root, "*.*proj", SearchOption.TopDirectoryOnly).Any() ||
                         Directory.EnumerateFiles(root, "*.sln*", SearchOption.TopDirectoryOnly).Any(),
            ["bin/", "obj/"]),
        ("Node", root => File.Exists(Path.Combine(root, "package.json")),
            ["node_modules/", "dist/", ".next/", "coverage/"]),
        ("Python", root => File.Exists(Path.Combine(root, "pyproject.toml")) || File.Exists(Path.Combine(root, "requirements.txt")),
            ["__pycache__/", ".venv/", "*.pyc", ".pytest_cache/"]),
    ];

    /// <summary>Secrets, whatever the stack. The pattern is in place before the file ever is.</summary>
    private static readonly string[] Secrets = [".env", ".env.*", "*.pem", "*.key", "secrets/"];

    public IReadOnlyList<BootstrapStep> Ensure(Publication publication)
    {
        var steps = new List<BootstrapStep> { Repository() };

        if (!Directory.Exists(Path.Combine(Root, ".git")))
        {
            return steps;
        }

        steps.Add(Ignored());
        steps.Add(FirstCommit());

        if (publication.LeavesTheMachine)
        {
            steps.Add(Remote(publication));
        }

        return steps;
    }

    /// <summary>The name a new repository gets: the folder's, the way the operator already names them.</summary>
    public static string RepositoryName(string root)
    {
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        var kept = new string([.. folder.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' ? c : '-')]);
        var name = string.Join('-', kept.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? "project" : name;
    }

    private BootstrapStep Repository()
    {
        if (Directory.Exists(Path.Combine(Root, ".git")))
        {
            return new BootstrapStep("git", false, "Already a repository.");
        }

        Directory.CreateDirectory(Root);
        var init = Git("init", "-b", "main");

        return init.Ok
            ? new BootstrapStep("git", true, "Initialised a repository on main.")
            : new BootstrapStep("git", false, "git init failed: " + init.Tail(2));
    }

    /// <remarks>
    /// Plain names, never character classes: <c>/[Ll]ibrary/</c> is no path git can be asked about,
    /// so an existing <c>Library/</c> rule would go unseen and be written twice. Git on Windows
    /// compares ignore rules without case, which is what the classes were for.
    /// </remarks>
    private BootstrapStep Ignored()
    {
        var added = new List<string>();

        added.AddRange(RepoIgnore.MustNotBePublished(
            Root, ["/.sisyphos/"], "SISYPHOS's own state — the bridge token in clear text, chair state, transcripts"));

        added.AddRange(RepoIgnore.MustNotBePublished(
            Root, Secrets, "secrets belong on this machine, never in the history"));

        foreach (var (stack, _, ignore) in Stacks.Where(s => s.Is(Root)))
        {
            added.AddRange(RepoIgnore.MustNotBePublished(
                Root, ignore, $"{stack} regenerates these; committed, they would swell every diff the gate measures"));
        }

        return added.Count == 0
            ? new BootstrapStep("ignore", false, "What must not be committed was already ignored.")
            : new BootstrapStep("ignore", true, $"Ignored before anything is committed: {string.Join(", ", added)}.");
    }

    /// <remarks>
    /// ⚠️ Empty, on purpose. Committing what is already in the folder would commit it unread — a
    /// folder of an existing project can hold anything. The first accepted cycle commits what the pair
    /// has looked at, and by then the ignores above are in place.
    /// </remarks>
    private BootstrapStep FirstCommit()
    {
        if (Git("rev-parse", "--verify", "HEAD").Ok)
        {
            return new BootstrapStep("history", false, "The repository already has history.");
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Root));
        Git("add", ".gitignore");
        var commit = Git("commit", "--allow-empty", "-m", $"Start {name}");

        return commit.Ok
            ? new BootstrapStep("history", true, $"First commit: \"Start {name}\" — only the .gitignore, nothing unread.")
            : new BootstrapStep("history", false, "The first commit failed — is git's user.name and user.email set? " + commit.Tail(2));
    }

    private BootstrapStep Remote(Publication publication)
    {
        if (Git("remote", "get-url", "origin") is { Ok: true } origin)
        {
            if (Git("rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}").Ok)
            {
                return new BootstrapStep("remote", false, $"Pushing to {origin.Output.Trim()}.");
            }

            var upstream = Git("push", "-u", "origin", "HEAD");
            return upstream.Ok
                ? new BootstrapStep("remote", true, $"The branch now tracks {origin.Output.Trim()}.")
                : new BootstrapStep("remote", false, "The branch could not be pushed to origin: " + upstream.Tail(2));
        }

        var ready = _github.Ready(Root);
        if (!ready.Ready)
        {
            return new BootstrapStep(
                "remote",
                false,
                $"No remote, and {ready.Says}. Commits stay here and are counted as not yet pushed until a remote exists.");
        }

        var name = RepositoryName(Root);
        var created = _github.CreateRepository(Root, name, publication.Public);

        if (!created.Ok)
        {
            // ⚠️ Never linked by guess. A repository with this name that already exists on the account
            // may be a different project, and pushing into it would mix two histories for good.
            return new BootstrapStep(
                "remote",
                false,
                $"GitHub would not create '{name}': {created.Tail(2)} Nothing was linked by guess — if it is this " +
                "project, `git remote add origin <url>` and start again.");
        }

        return new BootstrapStep(
            "remote",
            true,
            $"Created the {(publication.Public ? "public" : "private")} repository '{name}' on GitHub ({ready.Says}) and pushed.");
    }

    private Ran Git(params string[] arguments) =>
        Shell.Run("git", arguments, Root, TimeSpan.FromMinutes(2), new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" });
}
