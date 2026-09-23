using System.Globalization;

using Xunit;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Triage;

namespace Sisyphos.Core.Tests;

/// <summary>
/// What a chair reads is English, and English numbers — whatever language the machine speaks.
/// </summary>
/// <remarks>
/// ⚠️ Found running the first live pull request on this pt-BR machine: the dossier said
/// <c>took 0,1 min</c>. A comma decimal in an English sentence is a number an English reader parses
/// wrong — and <c>250.000</c> of a context window reads as two hundred and fifty. Each test pins the
/// culture to pt-BR itself, so it fails without the fix on any machine, not only on this one.
/// </remarks>
public sealed class InvariantTextTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);

    private static T InPortuguese<T>(Func<T> read)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        try
        {
            return read();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void The_dossier_says_how_long_the_turn_took_with_a_decimal_point()
    {
        using var space = TestWorkspace.Create(new FakeClock(Noon));
        var clock = (FakeClock)space.Host.Clock;
        space.Host.Seat(ChairKind.Worker);
        var turn = space.Host.OpenTurn(ChairKind.Worker);
        clock.Advance(TimeSpan.FromSeconds(90));
        var envelope = TurnEnvelope.From("did", "why", null, "claims", "unsure", "next");
        var closed = space.Host.CloseTurn(turn.Id, envelope);

        var text = InPortuguese(() =>
            Dossier.Compose(closed, envelope, new GateReading([], Noon), RepoReading.Nothing).Render());

        Assert.Contains("took 1.5 min", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_gate_step_says_how_long_it_ran_with_a_decimal_point()
    {
        var reading = new GateReading(
            [new StepResult(new GateStep("build", "dotnet", "build"), true, 0, TimeSpan.FromSeconds(12.34), "ok")],
            Noon);

        Assert.Contains("12.3s", InPortuguese(reading.Render), StringComparison.Ordinal);
    }

    [Fact]
    public void A_resumed_chair_is_told_hours_it_can_read()
    {
        using var space = TestWorkspace.Create();
        var clock = new FakeClock(Noon);
        var quota = new QuotaWatch(space.Host.Paths, clock);
        var park = quota.Report(QuotaDetector.Inspect("usage limit reached, try again in 150 minutes", Noon), ChairKind.Worker, null);

        var said = InPortuguese(() => quota.Explain(park));

        Assert.Matches(@"about 2\.\d hours from now", said);
    }
}
