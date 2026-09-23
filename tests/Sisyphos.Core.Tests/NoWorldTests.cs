using System.Runtime.CompilerServices;

using Xunit;

using Sisyphos.Core.Git;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Keeps the suite from ever changing anything on GitHub, whatever a test forgets to pass.
/// </summary>
/// <remarks>
/// ⚠️ Paid for on 23/09/2026: the start test, given no fake, bootstrapped a temporary folder called
/// "a project" with the real <c>gh</c> and created a private repository called <c>a-project</c> on
/// the operator's account. The default is inert now; this is the second lock, set before any test
/// runs.
/// </remarks>
internal static class NoWorld
{
    [ModuleInitializer]
    internal static void Seal() => Environment.SetEnvironmentVariable(GitHubCli.Forbidden, "1");
}

public sealed class NoWorldTests
{
    [Fact]
    public void The_suite_itself_can_never_create_a_repository_even_with_the_real_client()
    {
        var created = new GitHubCli().CreateRepository(Path.GetTempPath(), "must-never-exist", isPublic: false);

        Assert.False(created.Ok);
        Assert.Contains(GitHubCli.Forbidden, created.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_that_is_not_given_GitHub_by_name_can_reach_it()
    {
        Assert.False(NoGitHub.Instance.Ready(Path.GetTempPath()).Ready);
        Assert.False(NoGitHub.Instance.CreateRepository(Path.GetTempPath(), "x", false).Ok);
        Assert.False(NoGitHub.Instance.OpenPullRequest(Path.GetTempPath(), "main", "b", "t", "f").Ok);
        Assert.False(NoGitHub.Instance.Merge(Path.GetTempPath(), "u").Ok);
    }
}
