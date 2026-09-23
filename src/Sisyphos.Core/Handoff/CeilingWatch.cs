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
public sealed class CeilingWatch(SisyphosHost host, Ceilings? ceilings = null)
{
    public Ceilings Ceilings { get; } = ceilings ?? Ceilings.Default;

    private readonly SessionTrail _trail = new(host.Paths, host.Clock);

    /// <summary>What the tool knows about which transcript belongs to which chair.</summary>
    public SessionTrail Trail => _trail;

    /// <summary>The project being watched. The transcript folder is derived from it.</summary>
    public string ProjectRoot => host.Paths.RepositoryRoot;

    /// <summary>
    /// Tries to tie this chair's session to its transcript, if it has not been tied yet.
    /// </summary>
    /// <remarks>
    /// Called on a timer rather than at launch, because a session has no transcript until it has
    /// spoken. Cheap: a directory listing when there is nothing to learn, and nothing at all once
    /// the tie exists.
    /// </remarks>
    public Trail? Learn(ChairKind chair, string? home = null)
    {
        if (host.ChairFor(chair).Current is not { } session)
        {
            return null;
        }

        return _trail.TranscriptFor(chair, session.Id) is not null
            ? null
            : _trail.Learn(chair, session, home);
    }

    /// <summary>
    /// Ties whichever chairs are still untied, both at once.
    /// </summary>
    /// <remarks>
    /// Preferred over <see cref="Learn(ChairKind, string?)"/> wherever both chairs are in play: one
    /// at a time is greedy and hands the first chair asked the earliest untied transcript, which is
    /// how the pair ended up holding each other's files.
    /// </remarks>
    public void LearnBoth(string? home = null)
    {
        var seats = new[] { ChairKind.Supervisor, ChairKind.Worker }
            .Select(chair => (Chair: chair, Session: host.ChairFor(chair).Current))
            .Where(seat => seat.Session is not null && _trail.TranscriptFor(seat.Chair, seat.Session!.Id) is null)
            .Select(seat => (seat.Chair, Session: seat.Session!))
            .ToList();

        _trail.LearnPair(seats, home);
    }

    public CeilingCheck Check(ChairKind chair)
    {
        var ceiling = Ceilings.For(chair);

        // ⚠️ This chair's transcript, tied when its window opened — never "the newest one". With
        // two chairs on one project the newest file belongs to whichever spoke last, so reading it
        // would let the worker's ceiling be measured against the supervisor's window, and a rotation
        // on that reading replaces the chair that was fine while the full one keeps running.
        var transcript = host.ChairFor(chair).Current is { } session
            ? _trail.TranscriptFor(chair, session.Id)
            : null;

        var reading = transcript is null
            ? ContextReading.None
            : ContextMeter.Read(transcript, host.Clock);

        if (!reading.Measured)
        {
            return new CeilingCheck(
                false,
                reading,
                ceiling,
                transcript is null
                    ? $"No transcript is tied to this {chair} session yet, so its window is unknown and " +
                      "the ceiling does not fire. Guessing here would rotate a chair that had done nothing wrong."
                    : "The transcript could not be read this second, so the ceiling does not fire. It " +
                      "is being written to while it is read, which is ordinary.");
        }

        if (reading.Window < ceiling)
        {
            return new CeilingCheck(
                false,
                reading,
                ceiling,
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reading.Window:N0} of {ceiling:N0} carried ({reading.Window * 100.0 / ceiling:F0}%)."));
        }

        return new CeilingCheck(
            true,
            reading,
            ceiling,
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reading.Window:N0} carried against a ceiling of {ceiling:N0}. Time to hand the chair over: ") +
            "collect the note first, while the session that has the context still exists.");
    }
}
