using Xunit;

using Sisyphos.Core.Machine;

namespace Sisyphos.Core.Tests;

/// <summary>
/// What the machine knows, which is the only thing here that never resets.
/// </summary>
/// <remarks>
/// Sessions end, chairs rotate, projects finish. Where Android Studio is installed on this
/// computer outlives all of it, and is worth exactly as much to the next project as to this one.
/// </remarks>
public sealed class MachineKnowledgeTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 9, 6);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), "machine");

    private MachineKnowledge Knowledge => new(_root);

    private static Runbook Scrcpy(DateOnly? lastWorked = null) => new(
        "mirror the phone with scrcpy",
        "Mirror the phone that is on the cable",
        @"C:\tools\scrcpy\scrcpy.exe --stay-awake",
        ["the phone is plugged in", "USB debugging is on"],
        "A window opens showing the phone's screen, and it follows your finger.",
        ["\"ERROR: Could not find any ADB device\" means the cable is in a charge-only port"],
        lastWorked);

    [Fact]
    public void A_runbook_survives_being_written_and_read_back()
    {
        var written = Knowledge.Teach(Scrcpy(Today));
        var read = Knowledge.Open(written.Slug)!;

        Assert.Equal("mirror-the-phone-with-scrcpy", written.Slug);
        Assert.Equal(Scrcpy().Title, read.Title);
        Assert.Equal(Scrcpy().Command, read.Command);
        Assert.Equal(Scrcpy().Preconditions, read.Preconditions);
        Assert.Equal(Scrcpy().LooksRight, read.LooksRight);
        Assert.Equal(Scrcpy().GoesWrong, read.GoesWrong);
        Assert.Equal(Today, read.LastWorked);
    }

    [Fact]
    public void A_runbook_nobody_has_run_is_never_dated_by_the_act_of_writing_it()
    {
        // ⚠️ A detected path is a good guess. A good guess presented as a checked fact is what makes
        // a session insist instead of investigate.
        var written = Knowledge.Teach(Scrcpy());

        Assert.True(written.NeverConfirmed);
        Assert.True(written.IsStale(Today));
        Assert.Contains("never confirmed", written.Render(), StringComparison.Ordinal);
        Assert.Contains("[never confirmed]", written.IndexLine(Today), StringComparison.Ordinal);
    }

    [Fact]
    public void Confirming_is_one_call_because_anything_more_does_not_get_done()
    {
        Knowledge.Teach(Scrcpy());

        var confirmed = Knowledge.Confirm("mirror-the-phone-with-scrcpy", Today)!;

        Assert.Equal(Today, confirmed.LastWorked);
        Assert.False(confirmed.IsStale(Today));

        // And nothing else about it moved.
        Assert.Equal(Scrcpy().Command, confirmed.Command);
        Assert.Equal(Scrcpy().GoesWrong, confirmed.GoesWrong);
    }

    [Fact]
    public void An_old_confirmation_is_shown_as_old_rather_than_hidden()
    {
        // The command is probably still right. Being told it has not been checked since May is what
        // a session needs to decide how much to trust it.
        Knowledge.Teach(Scrcpy(Today.AddDays(-200)));

        var digest = Knowledge.Digest(Today);

        Assert.Contains("unconfirmed since", digest, StringComparison.Ordinal);
        Assert.Contains("Mirror the phone", digest, StringComparison.Ordinal);
    }

    [Fact]
    public void The_digest_is_the_index_and_never_the_runbooks()
    {
        // ⚠️ Ten full runbooks in every briefing drown the mission they were meant to help with.
        Knowledge.Teach(Scrcpy(Today));

        var digest = Knowledge.Digest(Today);

        Assert.Contains("Mirror the phone", digest, StringComparison.Ordinal);
        Assert.DoesNotContain("--stay-awake", digest, StringComparison.Ordinal);
        Assert.DoesNotContain("charge-only port", digest, StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_that_has_been_taught_nothing_says_so_and_says_how()
    {
        Assert.Contains("sisyphos teach", Knowledge.Digest(Today), StringComparison.Ordinal);
    }

    [Fact]
    public void Teaching_the_same_runbook_again_replaces_it_rather_than_piling_up()
    {
        Knowledge.Teach(Scrcpy());
        Knowledge.Teach(Scrcpy(Today) with { Command = "scrcpy --max-size 1024" });

        var only = Assert.Single(Knowledge.Runbooks());
        Assert.Equal("scrcpy --max-size 1024", only.Command);
    }

    [Fact]
    public void A_project_is_remembered_with_its_brain_and_found_again_by_name()
    {
        var vault = Path.Combine(_root, "PENTEST", "PENTEST-Vault");
        Directory.CreateDirectory(Path.Combine(vault, "decisoes"));
        File.WriteAllText(
            Path.Combine(vault, "decisoes", "As portas que usei e por que.md"),
            "# As portas que usei\n\n8080 porque o 80 estava ocupado pelo IIS.");

        Knowledge.Register(new KnownProject("PENTEST", Path.Combine(_root, "PENTEST"), vault, "the pentest tooling"));

        var recalled = Knowledge.Recall("pentest");

        Assert.Contains("ANOTHER PROJECT'S BRAIN: PENTEST", recalled, StringComparison.Ordinal);
        Assert.Contains("As portas que usei e por que", recalled, StringComparison.Ordinal);

        // ⚠️ The map, and the label saying whose it is. Context bleed is the risk here, not hostile
        // text: an unlabelled port number becomes a fact about the current project three turns on.
        Assert.Contains("about THAT project", recalled, StringComparison.Ordinal);
        Assert.DoesNotContain("8080", recalled, StringComparison.Ordinal);
    }

    [Fact]
    public void A_note_from_another_brain_arrives_saying_where_it_came_from()
    {
        var vault = Path.Combine(_root, "PENTEST", "PENTEST-Vault", "decisoes");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, "As portas que usei e por que.md"), "8080 porque o 80 estava ocupado.");

        Knowledge.Register(new KnownProject(
            "PENTEST", Path.Combine(_root, "PENTEST"), Path.Combine(_root, "PENTEST", "PENTEST-Vault"), "the pentest tooling"));

        var note = Knowledge.ReadNote("PENTEST", "portas")!;

        Assert.StartsWith("=== FROM PENTEST'S BRAIN, not this project's ===", note, StringComparison.Ordinal);
        Assert.Contains("8080", note, StringComparison.Ordinal);
    }

    [Fact]
    public void Registering_the_same_project_twice_updates_it_instead_of_duplicating_it()
    {
        var root = Path.Combine(_root, "VACUON");
        Knowledge.Register(new KnownProject("VACUON", root, null, "first description"));
        Knowledge.Register(new KnownProject("VACUON", root, Path.Combine(root, "VACUON-Vault"), "second description"));

        var only = Assert.Single(Knowledge.Projects());
        Assert.Equal("second description", only.OneLine);
        Assert.NotNull(only.Vault);
    }

    [Fact]
    public void Asking_for_a_project_this_machine_never_met_says_so_plainly()
    {
        Assert.Contains("No project called", Knowledge.Recall("chapeuzinho"), StringComparison.Ordinal);
        Assert.Null(Knowledge.ReadNote("chapeuzinho", "anything"));
    }

    [Fact]
    public void Looking_for_a_tool_finds_the_first_path_that_exists_and_invents_nothing()
    {
        var real = Path.Combine(_root, "fake-studio.exe");
        Directory.CreateDirectory(_root);
        File.WriteAllText(real, "not really an exe");

        var found = ToolFinder.Find("Android Studio", [Path.Combine(_root, "nope.exe"), real]);
        Assert.True(found.Exists);
        Assert.Equal(real, found.Path);

        var missing = ToolFinder.Find("Something Else", [Path.Combine(_root, "nope.exe")]);
        Assert.False(missing.Exists);
        Assert.Null(missing.Path);
        Assert.Equal("not found", missing.Where);
    }

    [Fact]
    public void A_broken_entry_in_PATH_does_not_stop_the_search()
    {
        // PATH on a machine that has been used for years always has one.
        var previous = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", "C:\\this|is<illegal>;" + _root);
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "findme.exe"), string.Empty);

            Assert.EndsWith("findme.exe", ToolFinder.OnPath("findme")!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previous);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_root)!, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a suite over.
        }
    }
}
