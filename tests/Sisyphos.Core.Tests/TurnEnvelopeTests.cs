using Xunit;

using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

public sealed class TurnEnvelopeTests
{
    [Fact]
    public void The_files_list_survives_the_ordinary_typo()
    {
        // A trailing comma is the most ordinary typo there is, and an empty path reaching the
        // sensitive-file check is a path that matches nothing while looking like it was checked.
        var envelope = TurnEnvelope.From("did", "why", "src/a.cs, src/b.cs,", "claims", "unsure", "next");

        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, envelope.Files.ToArray());
    }

    [Fact]
    public void An_envelope_with_no_files_has_an_empty_list_not_a_null_one()
    {
        Assert.Empty(TurnEnvelope.From("did", "why", null, "claims", "unsure", "next").Files);
        Assert.Empty(TurnEnvelope.From("did", "why", "   ", "claims", "unsure", "next").Files);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("none")]
    [InlineData("None")]
    [InlineData(" NONE ")]
    public void A_session_that_settled_everything_is_flagged(string? unsure)
    {
        // Not an error and not blocked — a signal. A worker that never fills --unsure is either
        // not thinking or not telling, and the supervisor is the one who decides which.
        Assert.True(TurnEnvelope.From("did", "why", null, "claims", unsure, "next").LeftNothingUnsure);
    }

    [Fact]
    public void A_real_doubt_is_not_flagged()
    {
        var envelope = TurnEnvelope.From("did", "why", null, "claims", "no idea why test 14 is slow", "next");

        Assert.False(envelope.LeftNothingUnsure);
        Assert.Equal("no idea why test 14 is slow", envelope.Unsure);
    }

    [Fact]
    public void An_abandoned_envelope_keeps_the_raw_text_and_fills_no_field_with_it()
    {
        // The detector salvages window text. Text that was going to be an envelope and text
        // scraped off a window are different kinds of evidence, and folding one into the other
        // would hand the supervisor a tidy envelope for a turn that produced none.
        var envelope = TurnEnvelope.Abandoned("I think I am stuck. Giving up for now.");

        Assert.True(envelope.IsAbandoned);
        Assert.Equal(TurnClosedBy.GiveUpDetector, envelope.ClosedBy);
        Assert.Equal("I think I am stuck. Giving up for now.", envelope.RawText);
        Assert.Equal(string.Empty, envelope.Did);
        Assert.Equal(string.Empty, envelope.Claims);
        Assert.Empty(envelope.Files);
    }

    [Fact]
    public void An_envelope_the_session_wrote_is_not_abandoned()
    {
        var envelope = TurnEnvelope.From("did", "why", "src/a.cs", "claims", "unsure", "next");

        Assert.False(envelope.IsAbandoned);
        Assert.Equal(TurnClosedBy.Agent, envelope.ClosedBy);
        Assert.Equal(string.Empty, envelope.RawText);
    }
}
