using Sisyphos.Core.Context;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Handoff;

/// <param name="Supervisor">Where the supervisor's window is considered full.</param>
/// <param name="Worker">Where the worker's is.</param>
public sealed record Ceilings(int Supervisor, int Worker)
{
    /// <remarks>
    /// ⚠️ Different on purpose, and the asymmetry is the interesting part.
    ///
    /// The supervisor's handoff is almost lossless: what it knows is in the charter, the backlog
    /// and the journal, all of which the successor reads anyway. Low is safe.
    ///
    /// The worker's handoff loses what it knew and did not write down — why that approach was
    /// abandoned at 2am, that test 14 is slow for a silly reason, that this file is generated.
    /// High costs more per turn in a long session; low costs re-reading all the time.
    ///
    /// ⚠️ <b>250,000 is a guess.</b> Nobody has measured what a worker handoff actually costs, and
    /// it is an open question in the brain with the method written down. It is labelled a guess
    /// here so that when the loop feels slow, nobody raises it believing it was measured.
    /// </remarks>
    public static Ceilings Default { get; } = new(Supervisor: 150_000, Worker: 250_000);

    public int For(ChairKind chair) => chair is ChairKind.Supervisor ? Supervisor : Worker;
}

/// <param name="Reached">Whether this chair should hand off.</param>
/// <param name="Reading">What was measured, or None when nothing could be read.</param>
/// <param name="Ceiling">The number it was compared against.</param>
/// <param name="Says">What to tell the operator.</param>
public sealed record CeilingCheck(bool Reached, ContextReading Reading, int Ceiling, string Says)
{
    /// <summary>How full, as a fraction, for a progress bar that means something.</summary>
    public double Fullness => Ceiling <= 0 ? 0 : Math.Min(1.0, (double)Reading.Window / Ceiling);
}

/// <summary>
/// Decides when a session has carried enough and should hand its chair to a successor.
/// </summary>
/// <remarks>
/// ⚠️ <b>No reading means the ceiling does not fire.</b> Not "assume full", not "assume empty" —
/// it does not fire. Guessing would rotate a chair on its first turn and throw away a session that
/// had done nothing wrong, every time, for ever. A tool that cannot measure says so.
/// </remarks>
public sealed class CeilingWatch(SisyphosHost host, Ceilings? ceilings = null, string? home = null)
{
    public Ceilings Ceilings { get; } = ceilings ?? Ceilings.Default;

    public CeilingCheck Check(ChairKind chair)
    {
        var ceiling = Ceilings.For(chair);
        var reading = ContextMeter.ReadNewest(host.Paths.RepositoryRoot, home, host.Clock);

        if (!reading.Measured)
        {
            return new CeilingCheck(
                false,
                reading,
                ceiling,
                "No transcript could be read, so the window is unknown and the ceiling does not fire. " +
                "That is deliberate: guessing here would rotate a chair that had done nothing wrong.");
        }

        if (reading.Window < ceiling)
        {
            return new CeilingCheck(
                false,
                reading,
                ceiling,
                $"{reading.Window:N0} of {ceiling:N0} carried ({reading.Window * 100.0 / ceiling:F0}%).");
        }

        return new CeilingCheck(
            true,
            reading,
            ceiling,
            $"{reading.Window:N0} carried against a ceiling of {ceiling:N0}. Time to hand the chair over: " +
            "collect the note first, while the session that has the context still exists.");
    }
}
