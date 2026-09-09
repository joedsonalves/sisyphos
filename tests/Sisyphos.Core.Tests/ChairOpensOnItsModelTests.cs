using Xunit;

using Sisyphos.Core.Launch;

namespace Sisyphos.Core.Tests;

/// <summary>
/// A chair opens on its model, rather than opening wrong and being corrected.
/// </summary>
/// <remarks>
/// ⚠️ Caught by the operator on 09/09/2026: two chairs opened on opus while the pair.json read by
/// the bridge that opened them asked for sonnet. Nothing reported a problem — the plan was in
/// force, the windows were up, and the model the tool believed was simply not the model on screen.
///
/// The cause was that the generated launcher ran `claude --dangerously-skip-permissions` with no
/// model at all, so the session took whatever the operator had last saved as their own default. The
/// only correction path was typing /model at the prompt, which happens on the first mission — so a
/// chair that had been opened but not yet given work was on the wrong model, and a chair whose
/// first delivery failed stayed there for good.
/// </remarks>
public sealed class ChairOpensOnItsModelTests
{
    [Fact]
    public void The_model_reaches_the_command_line_that_starts_the_session()
    {
        Assert.Equal(
            "claude --dangerously-skip-permissions --model claude-sonnet-5",
            ChairLaunchPlanner.CommandFor("claude-sonnet-5"));
    }

    /// <remarks>
    /// `claude --model ""` refuses to start, and a chair that never starts is worse than a chair on
    /// the wrong model: the first is a night that does not begin, the second is a night that costs
    /// more than it should.
    /// </remarks>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public void A_model_that_filters_to_nothing_gets_the_plain_command_rather_than_an_empty_flag(string? model)
    {
        Assert.Equal(ChairLaunchPlanner.DefaultCommand, ChairLaunchPlanner.CommandFor(model));
    }

    /// <remarks>
    /// The same filter the title gets, for the same reason: this string reaches cmd.exe, which has
    /// no escape worth trusting. The answer is to not need one.
    /// </remarks>
    [Theory]
    [InlineData("sonnet & calc.exe", "sonnetcalc.exe")]
    [InlineData("sonnet\" | whoami", "sonnetwhoami")]
    [InlineData("claude-opus-5 %PATH%", "claude-opus-5PATH")]
    public void Anything_a_shell_could_read_as_punctuation_is_stripped(string given, string kept)
    {
        Assert.Equal($"{ChairLaunchPlanner.DefaultCommand} --model {kept}", ChairLaunchPlanner.CommandFor(given));
    }

    [Fact]
    public void The_permission_flag_survives_the_model_being_added()
    {
        Assert.Contains("--dangerously-skip-permissions", ChairLaunchPlanner.CommandFor("claude-opus-5"));
    }
}
