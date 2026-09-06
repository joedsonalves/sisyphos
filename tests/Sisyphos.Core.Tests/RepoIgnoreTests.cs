using Xunit;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Two files, two meanings, and picking the wrong one is what this is guarding.
/// </summary>
public sealed class RepoIgnoreTests
{
    private static string Repo()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        return root;
    }

    [Fact]
    public void Something_that_must_not_be_published_goes_in_the_tracked_gitignore()
    {
        // ⚠️ Tracked on purpose: "this must not become public" has to hold for every clone and
        // every push, not only for the machine that happened to create the file.
        var root = Repo();

        var result = RepoIgnore.MustNotBePublished(root, "/captures/", "screenshots the hand took of the operator's desktop");

        Assert.Equal(IgnoredIn.GitIgnore, result.Where);

        var text = File.ReadAllText(Path.Combine(root, ".gitignore"));
        Assert.Contains("/captures/", text, StringComparison.Ordinal);
        Assert.Contains("SISYPHOS added this: screenshots the hand took", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, ".git", "info", "exclude")));
    }

    [Fact]
    public void Working_context_goes_in_the_local_exclude_and_never_in_the_shared_file()
    {
        var root = Repo();

        var result = RepoIgnore.LocalOnly(root, "/SISYPHOS.md", "the operator's interview for this project");

        Assert.Equal(IgnoredIn.LocalExclude, result.Where);
        Assert.Contains("/SISYPHOS.md", File.ReadAllText(Path.Combine(root, ".git", "info", "exclude")), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, ".gitignore")));
    }

    [Fact]
    public void Every_line_says_who_wrote_it_and_why()
    {
        // The operator reading a diff months later should not be looking at an anonymous rule.
        var root = Repo();
        RepoIgnore.MustNotBePublished(root, "/keys.json", "a credential the loop generated");

        var lines = File.ReadAllLines(Path.Combine(root, ".gitignore"));
        var rule = Array.IndexOf(lines, "/keys.json");

        Assert.True(rule > 0);
        Assert.StartsWith("#", lines[rule - 1], StringComparison.Ordinal);
        Assert.Contains("SISYPHOS", string.Join('\n', lines), StringComparison.Ordinal);
    }

    [Fact]
    public void It_adds_and_never_rewrites_what_was_already_there()
    {
        // ⚠️ Removing a line publishes whatever it was hiding, and that is the one edit here a
        // revert cannot undo, because the file would already have been pushed.
        var root = Repo();
        var gitignore = Path.Combine(root, ".gitignore");
        File.WriteAllText(gitignore, "bin/\nobj/\n/secrets.env\n");

        RepoIgnore.MustNotBePublished(root, "/captures/", "screenshots");

        var lines = File.ReadAllLines(gitignore);
        Assert.Contains("bin/", lines);
        Assert.Contains("obj/", lines);
        Assert.Contains("/secrets.env", lines);
        Assert.Contains("/captures/", lines);
    }

    [Fact]
    public void A_pattern_that_is_already_there_is_left_alone()
    {
        var root = Repo();
        RepoIgnore.MustNotBePublished(root, "/captures/", "screenshots");

        var second = RepoIgnore.MustNotBePublished(root, "/captures/", "screenshots again");

        Assert.Equal(IgnoredIn.AlreadyIgnored, second.Where);
        Assert.Single(File.ReadAllLines(Path.Combine(root, ".gitignore")), l => l.Trim() == "/captures/");
    }

    [Fact]
    public void A_folder_that_is_not_a_repository_is_said_so_rather_than_given_a_gitignore()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        Assert.Equal(IgnoredIn.NoRepository, RepoIgnore.MustNotBePublished(root, "/x", "because").Where);
        Assert.Equal(IgnoredIn.NoRepository, RepoIgnore.LocalOnly(root, "/x", "because").Where);
        Assert.False(File.Exists(Path.Combine(root, ".gitignore")));
    }
}
