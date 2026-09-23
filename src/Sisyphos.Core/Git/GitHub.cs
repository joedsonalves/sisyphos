using System.Text.RegularExpressions;

using Sisyphos.Core.Gate;

namespace Sisyphos.Core.Git;

/// <param name="Ready">Whether <c>gh</c> is installed and signed in.</param>
/// <param name="Says">Who it is signed in as, or what is missing.</param>
public sealed record GitHubReady(bool Ready, string Says);

/// <summary>
/// What SISYPHOS asks of GitHub: a repository for a new project, and a pull request per cycle.
/// </summary>
/// <remarks>
/// An interface because the suite must never create a repository or open a pull request on the
/// operator's account — and a fake that answers like <c>gh</c> is what lets the journal's behaviour
/// be asserted without it.
/// </remarks>
public interface IGitHub
{
    GitHubReady Ready(string workingDirectory);

    /// <summary>Creates the repository from this folder, sets it as origin, and pushes.</summary>
    Ran CreateRepository(string workingDirectory, string name, bool isPublic);

    /// <summary>Opens a pull request. Its output ends with the pull request's URL.</summary>
    Ran OpenPullRequest(string workingDirectory, string baseBranch, string head, string title, string bodyFile);

    /// <summary>Merges it with a merge commit, and deletes the head branch on the remote.</summary>
    Ran Merge(string workingDirectory, string pullRequest);
}

/// <summary>No GitHub at all: every question is answered "not ready", and nothing is ever created.</summary>
/// <remarks>
/// ⚠️ <b>The default everywhere, and the real one only where somebody asked for it by name.</b> The
/// first version defaulted to <see cref="GitHubCli"/>, and the suite's own start test created a
/// private repository called <c>a-project</c> on the operator's account — from a temporary folder
/// named "a project" — because a default that talks to the world is a default every forgotten
/// argument inherits. Measured 23/09/2026: the suite went from two seconds to eighteen, which is
/// the only reason anybody looked.
/// </remarks>
public sealed class NoGitHub : IGitHub
{
    public static NoGitHub Instance { get; } = new();

    private static readonly Ran Refused = new(-1, "no GitHub was given to this part of SISYPHOS", TimeSpan.Zero, false);

    public GitHubReady Ready(string workingDirectory) =>
        new(false, "no GitHub was given to this part of SISYPHOS");

    public Ran CreateRepository(string workingDirectory, string name, bool isPublic) => Refused;

    public Ran OpenPullRequest(string workingDirectory, string baseBranch, string head, string title, string bodyFile) => Refused;

    public Ran Merge(string workingDirectory, string pullRequest) => Refused;
}

/// <summary>The real one: GitHub's own command line, signed in as the operator.</summary>
/// <remarks>
/// ⚠️ <b>Never prompts.</b> A tool that asks a question at three in the morning waits for somebody
/// who is asleep; <c>GH_PROMPT_DISABLED</c> turns every question into an error that can be read and
/// reported, and <c>GIT_TERMINAL_PROMPT=0</c> does the same for the credential prompt underneath.
///
/// ⚠️ <b>A merge commit, never squash or rebase.</b> The cycle is committed locally first; squash and
/// rebase both create a different commit on GitHub with the same content, and bringing the local
/// branch back in line would take <c>reset</c> or a rebase — rewriting the local history clause I4
/// forbids. A merge commit has the local one as its parent, so the local branch only ever
/// fast-forwards.
/// </remarks>
public sealed class GitHubCli : IGitHub
{
    private static readonly IReadOnlyDictionary<string, string> Quiet = new Dictionary<string, string>
    {
        ["GH_PROMPT_DISABLED"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["NO_COLOR"] = "1",
    };

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    /// <summary>Set in a process that must never change anything on GitHub — the test suite.</summary>
    /// <remarks>
    /// The second lock on the same door. The first is that nothing defaults to this class; this one
    /// holds even when a test builds one by name, or a future default is written the old way again.
    /// </remarks>
    public const string Forbidden = "SISYPHOS_NO_GITHUB";

    private static Ran? Barred() =>
        Environment.GetEnvironmentVariable(Forbidden) is { Length: > 0 }
            ? new Ran(-1, $"refused: {Forbidden} is set in this process, so nothing is created on GitHub", TimeSpan.Zero, false)
            : null;

    public GitHubReady Ready(string workingDirectory)
    {
        var status = Shell.Run("gh", ["auth", "status"], workingDirectory, TimeSpan.FromSeconds(30), Quiet);

        if (status.ExitCode == -1 && status.Output.Contains("could not start", StringComparison.Ordinal))
        {
            return new GitHubReady(false, "gh is not installed on this machine");
        }

        if (!status.Ok)
        {
            return new GitHubReady(false, "gh is installed and not signed in: " + status.Tail(2));
        }

        var account = Regex.Match(status.Output, @"account\s+(\S+)");
        return new GitHubReady(true, account.Success ? $"signed in as {account.Groups[1].Value}" : "signed in");
    }

    public Ran CreateRepository(string workingDirectory, string name, bool isPublic) =>
        Barred() ?? Shell.Run(
            "gh",
            ["repo", "create", name, isPublic ? "--public" : "--private", "--source", ".", "--remote", "origin", "--push"],
            workingDirectory,
            Patience,
            Quiet);

    public Ran OpenPullRequest(string workingDirectory, string baseBranch, string head, string title, string bodyFile) =>
        Barred() ?? Shell.Run(
            "gh",
            ["pr", "create", "--base", baseBranch, "--head", head, "--title", title, "--body-file", bodyFile],
            workingDirectory,
            Patience,
            Quiet);

    public Ran Merge(string workingDirectory, string pullRequest) =>
        Barred() ?? Shell.Run(
            "gh",
            ["pr", "merge", pullRequest, "--merge", "--delete-branch"],
            workingDirectory,
            Patience,
            Quiet);

    /// <summary>The pull request URL out of what <c>gh pr create</c> printed.</summary>
    public static string? UrlIn(string output) =>
        Regex.Match(output, @"https://github\.com/[^\s/]+/[^\s/]+/pull/\d+") is { Success: true } url ? url.Value : null;
}
