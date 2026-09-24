using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Launch;

/// <summary>What <c>start</c> did about one chair.</summary>
public enum SeatingOutcome
{
    /// <summary>Its window was on screen, working. Taken back as it is.</summary>
    Kept,

    /// <summary>Somebody sat here and the window is gone: the recovery brings the same session back.</summary>
    LeftToRecovery,

    /// <summary>Nobody had ever sat here. A first session was seated and its window opened.</summary>
    Opened,

    /// <summary>The window did not open. Nothing after it was tried.</summary>
    Failed,
}

/// <param name="Chair">Which chair.</param>
/// <param name="Outcome">What was done.</param>
/// <param name="Says">The line the operator reads.</param>
public sealed record Seating(ChairKind Chair, SeatingOutcome Outcome, string Says);

/// <summary>
/// Decides, chair by chair, what <c>start</c> does with a project that may already have a pair.
/// </summary>
/// <remarks>
/// ⚠️ <b>Resume before anything else, and the order is the whole of it.</b> <c>start</c> runs in a
/// process that has never seen the chairs, so the host's memory of who sits where is empty until it is
/// read from disk. Until 24/09/2026 <c>start</c> asked the launcher to adopt the window first — which
/// looks for the window of the session <i>in memory</i>, found none, and returned nothing — and then
/// asked it to open one, which seats a session when the chair looks empty. The chair did not look
/// empty; it was not looked at. The result was a successor, <c>worker-3</c>, sat on top of a
/// <c>worker-2</c> that was never retired, never asked for its handoff note, and whose open turn was
/// left on disk for nobody. Every line said "open". It is the same shape as the bridge's own bug of
/// 09/09/2026, on the other door into the same room.
///
/// ⚠️ <b>A chair somebody sat in is not reopened here at all.</b> The recovery that runs when the
/// bridge comes up brings the same Claude Code session back with <c>--resume</c> — its context, its
/// half-finished thought — and tells it what happened. Opening a fresh window here first would leave
/// the recovery an adopted window to find and nothing to resume, which is the context lost for good.
/// </remarks>
public static class PairSeating
{
    /// <param name="host">The host, as this process has it.</param>
    /// <param name="launcher">What opens and finds windows.</param>
    /// <param name="variables">The environment a chair opened here gets.</param>
    /// <param name="command">What runs in that chair's window.</param>
    public static IReadOnlyList<Seating> Seat(
        SisyphosHost host,
        PairLauncher launcher,
        Func<ChairKind, IReadOnlyDictionary<string, string>> variables,
        Func<ChairKind, string> command)
    {
        var seatings = new List<Seating>();

        // The worker first, as start always did: it is the chair whose window the first mission goes to.
        foreach (var chair in (ChairKind[])[ChairKind.Worker, ChairKind.Supervisor])
        {
            var sat = host.Resume(chair);

            if (launcher.Adopt(chair) is { } window)
            {
                seatings.Add(new Seating(chair, SeatingOutcome.Kept, $"{window.Title} is on screen, working; kept as it is"));
                continue;
            }

            if (sat is not null)
            {
                seatings.Add(new Seating(
                    chair,
                    SeatingOutcome.LeftToRecovery,
                    $"{sat.Id} has no window; the recovery brings it back with its context when its transcript is still there"));
                continue;
            }

            var opened = launcher.Open(chair, variables(chair), command(chair));
            if (!opened.Opened)
            {
                seatings.Add(new Seating(chair, SeatingOutcome.Failed, opened.Says));
                return seatings;
            }

            seatings.Add(new Seating(chair, SeatingOutcome.Opened, $"{opened.Window}"));
        }

        return seatings;
    }
}
