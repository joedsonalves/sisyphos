using Xunit;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Two files, two meanings, and picking the wrong one is what this is guarding.
/// </summary>
public sealed class RepoIgnoreTests
{
    /// <remarks>
    /// ⚠️ A real <c>git init</c>, not a folder called .git. The fake one was enough while this class
    /// compared strings, and stopped being enough the moment it started asking git — which is the
    /// point of asking git. A test fixture that only looks like the real thing passes until the
    /// code under test starts depending on the part that was faked.
    /// </remarks>
    private static string Repo()
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "git",
            Arguments = "init -q -b main",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;

        git.WaitForExit(20_000);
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
        // git init writes its own .git/info/exclude, so the check is that OUR line is not in it —
        // not that the file is absent.
        var exclude = Path.Combine(root, ".git", "info", "exclude");
        Assert.DoesNotContain("/captures/", File.Exists(exclude) ? File.ReadAllText(exclude) : string.Empty, StringComparison.Ordinal);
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
    public void A_rule_already_in_force_under_another_spelling_is_not_duplicated()
    {
        // ⚠️ Caught in this repository's own history: the tool appended "/.sisyphos/" to a file that
        // already said ".sisyphos/". Two rules, same effect, different spellings, committed in the
        // operator's name. Ignore rules compose across files, negations and directories, and the
        // only thing that knows what they add up to is git.
        var root = Repo();
        File.WriteAllText(Path.Combine(root, ".gitignore"), ".sisyphos/\n");

        var result = RepoIgnore.MustNotBePublished(root, "/.sisyphos/", "the state root");

        Assert.Equal(IgnoredIn.AlreadyIgnored, result.Where);
        Assert.Single(File.ReadAllLines(Path.Combine(root, ".gitignore")), l => l.Contains("sisyphos", StringComparison.Ordinal));
    }

    [Fact]
    public void A_glob_that_git_cannot_be_asked_about_falls_back_to_reading_the_file()
    {
        var root = Repo();
        File.WriteAllText(Path.Combine(root, ".gitignore"), "*.tmp\n");

        Assert.Equal(IgnoredIn.AlreadyIgnored, RepoIgnore.MustNotBePublished(root, "*.tmp", "scratch").Where);
        Assert.Equal(IgnoredIn.GitIgnore, RepoIgnore.MustNotBePublished(root, "*.dump", "dumps").Where);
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
