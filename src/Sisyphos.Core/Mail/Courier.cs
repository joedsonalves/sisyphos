using Sisyphos.Core.Launch;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Mail;

/// <summary>The hands that type into a window that belongs to someone else.</summary>
/// <remarks>
/// ⚠️ Every method here needs a desktop, and one of them needs elevation. UIPI does not let a
/// process that is not elevated send input to one that is, and both chairs open elevated — so a
/// non-elevated SISYPHOS opens the pair perfectly and then cannot say a word to it.
/// </remarks>
public interface ICourierHands
{
    /// <summary>How long since the operator last touched keyboard or mouse.</summary>
    TimeSpan SinceHumanInput();

    /// <summary>Brings the window to the front. Returns false when the foreground did not move.</summary>
    bool Focus(ChairWindow window);

    /// <summary>Puts the text in, verbatim, and submits it.</summary>
    bool Send(ChairWindow window, string text);

    /// <summary>Presses submit again, on text that is already sitting in the box.</summary>
    /// <remarks>
    /// ⚠️ Measured 07/09/2026, on the first chair rotation of a real night: the successor briefing
    /// was pasted into the new window's prompt <b>and the Enter never landed</b>. The text sat there,
    /// unsent, and the courier had already reported the delivery as done. A freshly opened Claude
    /// Code is still starting up, and a several-kilobyte paste takes longer to ingest than the pause
    /// the courier left before pressing Enter — so the keystroke arrived while the app was busy and
    /// was swallowed.
    ///
    /// That is the worst possible shape for a handoff: the successor is seated, briefed on paper,
    /// and has read nothing.
    /// </remarks>
    bool Submit(ChairWindow window);
}

/// <summary>Whether a letter actually reached the session, rather than the window.</summary>
/// <remarks>
/// ⚠️ The distinction the courier could not previously make. Keys pressed at a window is not the
/// same claim as a prompt the session received, and reporting the first as the second is the same
/// class of error as a chair saying its tests pass without running them.
/// </remarks>
public interface IDeliveryProof
{
    /// <summary>True when this chair's session took a new prompt after the given instant.</summary>
    bool Landed(ChairKind chair, DateTimeOffset after);
}

/// <summary>What the courier does when the operator is at the keyboard.</summary>
public enum FocusPolicy
{
    /// <summary>
    /// Wait for a gap in human typing, then deliver anyway when the wait runs out.
    /// </summary>
    /// <remarks>
    /// The default, because the loop not stopping is the point of the product. A message that
    /// waits forever for an idle machine is a cycle that waits forever, and the operator went to
    /// bed precisely so that would not happen.
    /// </remarks>
    WaitForAGap,

    /// <summary>Never take the foreground from a working operator. Queue until the machine is idle.</summary>
    NeverSteal,
}

/// <param name="Delivered">Whether the text reached the window.</param>
/// <param name="Waited">How long the brake held it back.</param>
/// <param name="LandedOnTyping">
/// True when it went in without the machine ever going quiet — the operator was typing, and some
/// of their keystrokes may have gone to the wrong window.
/// </param>
public sealed record Delivery(Letter Letter, bool Delivered, TimeSpan Waited, bool LandedOnTyping)
{
    public static Delivery Queued(Letter letter, TimeSpan waited) => new(letter, false, waited, false);
}

/// <summary>
/// Types one chair's words into the other chair's window, and keeps a copy of everything.
/// </summary>
/// <remarks>
/// "Direct" in the sense the operator meant it: no human in the middle. Not in the sense of no
/// process in the middle, which is impossible — something has to type. What can be promised, and
/// is, is that the thing in the middle never rewrites.
///
/// ⚠️ Delivery takes the foreground for about a second, and if the operator is typing at that
/// moment some of their keys go to the wrong window. That is a known cost, accepted for v1, with
/// two brakes: wait for a gap in human input, and a mode that queues until the machine is idle.
/// The number that decides whether to pay for the real fix — hosting a terminal inside SISYPHOS —
/// is <see cref="LandedOnTyping"/> counted over a week, which is why it is a counter and not a
/// log line.
/// </remarks>
public sealed class Courier(SisyphosHost host, ICourierHands hands, TimeProvider? clock = null)
{
    private readonly Lock _gate = new();

    /// <summary>
    /// Held for the whole of a delivery: the wait for quiet, the focus, the paste and the proof.
    /// </summary>
    /// <remarks>
    /// ⚠️ There is one clipboard and one foreground on the machine, and three things now deliver
    /// letters at once — the bridge answering a chair, the sweep reporting a wire, and the clock
    /// waking somebody on the hour. Two pastes interleaved put one chair's letter into the other's
    /// window, or half of each into both, and every instrument reports two clean deliveries.
    /// One at a time costs a wake a few seconds; the other way costs a mission typed into the
    /// wrong chair.
    /// </remarks>
    private readonly Lock _typing = new();
    private readonly List<Letter> _sent = [];
    private readonly List<Letter> _queued = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _written;
    private int _landedOnTyping;

    /// <summary>How quiet the machine has to be before the courier will take the foreground.</summary>
    public TimeSpan QuietEnough { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long to wait for that quiet before delivering anyway.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long to sleep between checks while waiting.</summary>
    public TimeSpan Beat { get; init; } = TimeSpan.FromMilliseconds(250);

    public FocusPolicy Policy { get; init; } = FocusPolicy.WaitForAGap;

    /// <summary>How the courier waits between checks.</summary>
    /// <remarks>
    /// A seam, and a small one, because the brake is the part of this class worth testing and the
    /// brake is made of waiting. A test hands in a rest that moves its own clock forward instead
    /// of sleeping, and the whole loop runs in microseconds. Sleeping for real in a suite is how a
    /// timing test becomes a flaky test and then a deleted one.
    /// </remarks>
    public Action<TimeSpan> Rest { get; init; } = Thread.Sleep;

    /// <summary>Every letter delivered, in order. The postman keeps a copy.</summary>
    public IReadOnlyList<Letter> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>Letters held back because the operator was working. Oldest first.</summary>
    public IReadOnlyList<Letter> Queued
    {
        get
        {
            lock (_gate)
            {
                return [.. _queued];
            }
        }
    }

    /// <summary>
    /// How many deliveries went in while the operator was typing.
    /// </summary>
    /// <remarks>
    /// The measurement §12.2 asks for, counted rather than estimated. If it stays near zero the
    /// focus stealing is theoretical; if it climbs, the answer is a hosted terminal and this
    /// number is what pays for building one.
    /// </remarks>
    public int LandedOnTyping
    {
        get
        {
            lock (_gate)
            {
                return _landedOnTyping;
            }
        }
    }

    /// <summary>Writes a letter from one chair to the other. Nothing is delivered by this.</summary>
    public Letter Write(ChairKind from, ChairKind to, string body, LetterKind kind = LetterKind.FromChair)
    {
        lock (_gate)
        {
            return new Letter($"m{++_written:D5}", from, to, kind, body, _clock.GetUtcNow());
        }
    }

    /// <summary>Delivers a letter into the recipient chair's window.</summary>
    /// <remarks>
    /// ⚠️ The window is read from the host at delivery time, never cached by the caller. A chair
    /// rotates between the moment a verdict is written and the moment it is typed — that is the
    /// ordinary case in a long night — and delivering to the handle that was current when the
    /// letter was written would type the next mission into a window that has already closed.
    /// </remarks>
    public Delivery Deliver(Letter letter)
    {
        lock (_typing)
        {
            return DeliverAlone(letter);
        }
    }

    private Delivery DeliverAlone(Letter letter)
    {
        if (host.ChairFor(letter.To).Window is not { } window)
        {
            return new Delivery(letter, false, TimeSpan.Zero, false);
        }

        var (quiet, waited) = WaitForQuiet();

        if (!quiet && Policy is FocusPolicy.NeverSteal)
        {
            lock (_gate)
            {
                _queued.Add(letter);
            }

            return Delivery.Queued(letter, waited);
        }

        if (!hands.Focus(window))
        {
            return new Delivery(letter, false, waited, false);
        }

        var at = _clock.GetUtcNow();
        var sent = hands.Send(window, letter.Rendered);

        if (sent && Proof is { } proof)
        {
            sent = Confirm(proof, window, letter.To, at);
        }

        lock (_gate)
        {
            if (sent)
            {
                _sent.Add(letter);
                if (!quiet)
                {
                    _landedOnTyping++;
                }
            }
        }

        return new Delivery(letter, sent, waited, sent && !quiet);
    }

    /// <summary>How a delivery is checked, when it can be. Null means keys pressed counts as sent.</summary>
    public IDeliveryProof? Proof { get; init; }

    /// <summary>How long to wait for a letter to show up as a prompt before pressing submit again.</summary>
    public TimeSpan ProofPatience { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How many extra presses. Small: if three do not land, the problem is not timing.</summary>
    public int Submits { get; init; } = 3;

    /// <summary>
    /// Watches for the letter to become a prompt, and presses submit again while it has not.
    /// </summary>
    /// <remarks>
    /// ⚠️ Pressing again is safe in a way that re-sending the text is not: the body is already in
    /// the box, so a second Enter either submits it or does nothing. Re-pasting would risk two
    /// copies of a mission, which is a chair doing the work twice.
    /// </remarks>
    private bool Confirm(IDeliveryProof proof, ChairWindow window, ChairKind to, DateTimeOffset at)
    {
        for (var attempt = 0; attempt <= Submits; attempt++)
        {
            var until = _clock.GetUtcNow() + ProofPatience;

            while (_clock.GetUtcNow() < until)
            {
                if (proof.Landed(to, at))
                {
                    return true;
                }

                Rest(Beat);
            }

            if (attempt < Submits)
            {
                hands.Submit(window);
            }
        }

        return false;
    }

    /// <summary>Writes and delivers in one step. What the CLI and the engine both use.</summary>
    public Delivery Send(ChairKind from, ChairKind to, string body, LetterKind kind = LetterKind.FromChair) =>
        Deliver(Write(from, to, body, kind));

    /// <summary>Tries to deliver everything the brake held back. Returns what went out.</summary>
    /// <remarks>
    /// Drains oldest first and stops at the first one that will not go, so a queue never delivers
    /// out of order — a next mission arriving before the verdict that explains it is worse than
    /// both arriving late.
    /// </remarks>
    public IReadOnlyList<Delivery> Drain()
    {
        var done = new List<Delivery>();

        while (true)
        {
            Letter next;
            lock (_gate)
            {
                if (_queued.Count == 0)
                {
                    return done;
                }

                next = _queued[0];
            }

            var delivery = Deliver(next);
            if (!delivery.Delivered)
            {
                return done;
            }

            lock (_gate)
            {
                _queued.Remove(next);
            }

            done.Add(delivery);
        }
    }

    /// <summary>Waits for the operator to stop typing, up to <see cref="Patience"/>.</summary>
    private (bool Quiet, TimeSpan Waited) WaitForQuiet()
    {
        var started = _clock.GetUtcNow();

        while (true)
        {
            if (hands.SinceHumanInput() >= QuietEnough)
            {
                return (true, _clock.GetUtcNow() - started);
            }

            var waited = _clock.GetUtcNow() - started;
            if (waited >= Patience)
            {
                return (false, waited);
            }

            Rest(Beat);
        }
    }
}
