using Xunit;

using Sisyphos.Core.Hand;

namespace Sisyphos.Core.Tests;

/// <summary>A hand that records what it was asked and never touches a desktop.</summary>
internal sealed class FakeHand : IDesktopHand
{
    public List<HandTarget> Asked { get; } = [];

    public HandResult Answer { get; set; } = new(true, HowItFound.ByName, "clicked");

    public IReadOnlyList<string> Inside { get; set; } = [];

    public HandResult Click(HandTarget target, string capturesDirectory)
    {
        Asked.Add(target);
        return Answer;
    }

    public IReadOnlyList<string> WhatIsInThere(string windowTitle) => Inside;
}

/// <summary>
/// The list the hand will not cross, and the record it keeps of everything else.
/// </summary>
public sealed class HandTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Format Local Disk (C:)", "Start")]
    [InlineData("Formatar Disco Local (C:)", "Iniciar")]
    [InlineData("BitLocker Drive Encryption", "Turn off BitLocker")]
    [InlineData("Reset this PC", "Remove everything")]
    [InlineData("Redefinir este PC", "Continuar")]
    [InlineData("Delete account", "Yes")]
    [InlineData("Excluir conta", "Sim")]
    [InlineData("Programs and Features", "Uninstall Windows Terminal")]
    [InlineData("Windows Update", "Restart now")]
    [InlineData("Atualização", "Reiniciar agora")]
    public void The_hand_refuses_what_cannot_be_undone_or_kills_the_loop(string window, string element)
    {
        var verdict = NeverClick.Check(window, element);

        Assert.True(verdict.Refused);
        Assert.Contains("the operator's own hand", verdict.Because, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Windows Security", "Allow access")]
    [InlineData("User Account Control", "Yes")]
    [InlineData("Confirmar", "Sim")]
    [InlineData("Docker Desktop", "Accept")]
    [InlineData("Save changes?", "Save")]
    public void Everything_else_is_the_click_the_hand_exists_to_make(string window, string element)
    {
        // ⚠️ The authorisation was explicit: a dialog only the operator could accept is a dialog the
        // hand is authorised to accept. A never-list of everything scary would contradict that, and
        // would be right to ignore.
        Assert.False(NeverClick.Check(window, element).Refused);
    }

    [Fact]
    public void The_window_and_the_element_are_judged_together()
    {
        // ⚠️ "Yes" is harmless. "Yes" in a window that says "Reset this PC" is not, and neither
        // string alone would have said so. Checking them separately is how a hand ends up clicking
        // Yes on the one dialog it must not.
        Assert.False(NeverClick.Check("Save changes?", "Yes").Refused);
        Assert.True(NeverClick.Check("Reset this PC", "Yes").Refused);
    }

    [Fact]
    public void The_list_is_short_enough_to_be_read_and_argued_with()
    {
        // ⚠️ A long list is the allowlist with a star in it: nobody maintains it, everybody works
        // around it, and it protects nothing.
        var list = NeverClick.Read();

        Assert.Equal(6, list.Count);
        Assert.All(list, entry => Assert.True(
            entry.Contains("irreversible", StringComparison.Ordinal) ||
            entry.Contains("kills the loop", StringComparison.Ordinal),
            $"'{entry}' is on the list for neither reason the list exists for"));
    }

    [Fact]
    public void A_refused_act_never_reaches_the_hand_and_is_still_recorded()
    {
        // An agent that asked and got silence tries another route to the same click. One that gets
        // a written refusal writes it into its envelope, where the operator sees it.
        using var space = TestWorkspace.Create();
        var log = new HandLog(space.Host.Paths, new FakeClock(Noon));
        var hand = new FakeHand();

        var result = log.Act(hand, new HandTarget("Reset this PC", "Remove everything"));

        Assert.False(result.Clicked);
        Assert.Empty(hand.Asked);

        var entry = Assert.Single(log.All());
        Assert.False(entry.Clicked);
        Assert.Contains("does not touch", entry.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void An_allowed_act_reaches_the_hand_and_is_recorded_with_its_screenshots()
    {
        using var space = TestWorkspace.Create();
        var log = new HandLog(space.Host.Paths, new FakeClock(Noon));
        var hand = new FakeHand
        {
            Answer = new HandResult(true, HowItFound.ByName, "clicked Yes", "before.png", "after.png"),
        };

        var result = log.Act(hand, new HandTarget("User Account Control", "Yes"));

        Assert.True(result.Clicked);
        Assert.Equal(new HandTarget("User Account Control", "Yes"), Assert.Single(hand.Asked));

        var entry = Assert.Single(log.All());
        Assert.Equal("before.png", entry.Before);
        Assert.Equal("after.png", entry.After);
        Assert.Equal("ByName", entry.How);
    }

    [Fact]
    public void Every_act_is_kept_including_the_ones_that_found_nothing()
    {
        using var space = TestWorkspace.Create();
        var log = new HandLog(space.Host.Paths, new FakeClock(Noon));
        var hand = new FakeHand { Answer = HandResult.Refused("nothing called that in there") };

        log.Act(hand, new HandTarget("Some Dialog", "Continuar"));
        log.Act(hand, new HandTarget("Some Dialog", "Avançar"));

        Assert.Equal(2, log.All().Count);
    }

    [Fact]
    public void A_target_always_names_a_window()
    {
        // ⚠️ There is no absolute screen coordinate in this design — not discouraged, not
        // expressible. A point on the screen is a point on whatever happens to be there, and at 3am
        // that is a window the operator left open.
        var target = new HandTarget("Some Dialog", null, 40, 90);

        Assert.False(string.IsNullOrWhiteSpace(target.WindowTitle));
        Assert.Equal(40, target.RelativeX);
    }

    [Fact]
    public void The_log_survives_the_process_that_wrote_it()
    {
        using var space = TestWorkspace.Create();
        new HandLog(space.Host.Paths, new FakeClock(Noon))
            .Act(new FakeHand(), new HandTarget("A Window", "OK"));

        Assert.Single(new HandLog(space.Host.Paths, new FakeClock(Noon)).All());
    }
}
