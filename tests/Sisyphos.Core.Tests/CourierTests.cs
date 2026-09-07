using Xunit;

using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

/// <summary>Hands that never touch a desktop, so the brake can be tested without one.</summary>
internal sealed class FakeHands : ICourierHands
{
    public List<(ChairWindow Window, string Text)> Sent { get; } = [];

    /// <summary>How long the machine has been quiet. The test moves it.</summary>
    public TimeSpan Idle { get; set; } = TimeSpan.FromHours(1);

    public bool FocusMoves { get; set; } = true;

    public bool SendWorks { get; set; } = true;

    public TimeSpan SinceHumanInput() => Idle;

    public bool Focus(ChairWindow window) => FocusMoves;

    public bool Send(ChairWindow window, string text)
    {
        if (!SendWorks)
        {
            return false;
        }

        Sent.Add((window, text));
        return true;
    }

    /// <summary>How many times submit was pressed again on text already in the box.</summary>
    public int Submitted { get; private set; }

    public bool Submit(ChairWindow window)
    {
        Submitted++;
        return true;
    }
}

public sealed class CourierTests
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

    private static ChairWindow Window(ChairKind kind) =>
        new(0x100, 999, $"SISYPHOS {kind} #1", "CASCADIA_HOSTING_WINDOW_CLASS");

    private static (SisyphosHost Host, FakeHands Hands) Seated(TestWorkspace space)
    {
        space.Host.Seat(ChairKind.Worker);
        space.Host.Seat(ChairKind.Supervisor);
        space.Host.AttachWindow(ChairKind.Worker, Window(ChairKind.Worker));
        space.Host.AttachWindow(ChairKind.Supervisor, Window(ChairKind.Supervisor));
        return (space.Host, new FakeHands());
    }

    [Fact]
    public void A_letter_that_never_becomes_a_prompt_is_not_a_delivery()
    {
        // ⚠️ Measured 07/09/2026, on the first rotation of a real night: the successor briefing was
        // pasted into the new chair's box and the Enter was swallowed by an app still starting up.
        // The text sat there unsent and the handoff was recorded as complete — a successor seated,
        // briefed on paper, having read nothing.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        var proof = new FakeProof();
        var courier = new Courier(host, hands, clock) { Proof = proof, Rest = by => clock.Advance(by) };

        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "your briefing");

        Assert.False(delivery.Delivered);
        Assert.Equal(courier.Submits, hands.Submitted);
    }

    [Fact]
    public void Submit_is_pressed_again_rather_than_the_text_being_sent_twice()
    {
        // ⚠️ Pressing again is safe where re-pasting is not: the body is already in the box, so a
        // second Enter either submits it or does nothing. Two pastes would be two copies of a
        // mission, which is a chair doing the work twice.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        var courier = new Courier(host, hands, clock) { Proof = new FakeProof(), Rest = by => clock.Advance(by) };

        courier.Send(ChairKind.Supervisor, ChairKind.Worker, "your briefing");

        Assert.Single(hands.Sent);
    }

    [Fact]
    public void A_letter_that_shows_up_as_a_prompt_is_not_pressed_again()
    {
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        var courier = new Courier(host, hands, clock) { Proof = new FakeProof { LandsAfter = 0 }, Rest = by => clock.Advance(by) };

        Assert.True(courier.Send(ChairKind.Supervisor, ChairKind.Worker, "your briefing").Delivered);
        Assert.Equal(0, hands.Submitted);
    }

    [Fact]
    public void A_chairs_words_arrive_with_nothing_added_to_them()
    {
        // The whole promise of the courier. Not a header, not a footer, not a summary — what the
        // supervisor wrote is what the worker reads.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var courier = new Courier(host, hands);

        const string verdict = "Accepted. Next: make the parser keep the trailing comma out.\nDo not touch the gate.";
        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, verdict);

        Assert.True(delivery.Delivered);
        Assert.Equal(verdict, hands.Sent.Single().Text);
    }

    [Fact]
    public void A_measured_fact_arrives_labelled_as_the_tools_and_never_as_the_other_chairs()
    {
        // ⚠️ This is the product, not formatting. A gate reading folded into the supervisor's
        // message reads as the supervisor's judgement, and the one thing that escalates straight
        // to a deep audit — a claim disagreeing with a measurement — cannot be seen at all if the
        // two arrive in one voice.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var courier = new Courier(host, hands, new FakeClock(Noon));

        courier.Send(ChairKind.Worker, ChairKind.Supervisor, "build failed: 3 errors", LetterKind.FromTool);

        var text = hands.Sent.Single().Text;
        Assert.StartsWith("[SISYPHOS measured, about the Worker chair,", text, StringComparison.Ordinal);
        Assert.EndsWith("build failed: 3 errors", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_postman_keeps_a_copy_of_everything_that_went_out()
    {
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var courier = new Courier(host, hands);

        courier.Send(ChairKind.Supervisor, ChairKind.Worker, "first");
        courier.Send(ChairKind.Worker, ChairKind.Supervisor, "second");

        Assert.Equal(new[] { "first", "second" }, courier.Sent.Select(l => l.Body).ToArray());
        Assert.Equal(new[] { "m00001", "m00002" }, courier.Sent.Select(l => l.Id).ToArray());
    }

    [Fact]
    public void A_letter_waits_for_a_gap_in_the_operators_typing()
    {
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        hands.Idle = TimeSpan.Zero;

        var beats = 0;
        var courier = new Courier(host, hands, clock)
        {
            QuietEnough = TimeSpan.FromSeconds(2),
            Patience = TimeSpan.FromSeconds(30),
            Beat = TimeSpan.FromMilliseconds(250),

            // The machine goes quiet after a second of waiting.
            Rest = by =>
            {
                clock.Advance(by);
                if (++beats == 4)
                {
                    hands.Idle = TimeSpan.FromSeconds(5);
                }
            },
        };

        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "next mission");

        Assert.True(delivery.Delivered);
        Assert.False(delivery.LandedOnTyping);
        Assert.Equal(TimeSpan.FromSeconds(1), delivery.Waited);
        Assert.Equal(0, courier.LandedOnTyping);
    }

    [Fact]
    public void When_the_gap_never_comes_the_letter_goes_in_anyway_and_is_counted()
    {
        // ⚠️ The loop not stopping is the point. A message that waits forever for an idle machine
        // is a cycle that waits forever, and the operator went to bed so that would not happen.
        // The cost is counted rather than hidden: this counter over a week is what decides whether
        // to pay for hosting a terminal inside SISYPHOS.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        hands.Idle = TimeSpan.Zero;

        var courier = new Courier(host, hands, clock)
        {
            Patience = TimeSpan.FromSeconds(30),
            Rest = by => clock.Advance(by),
        };

        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "next mission");

        Assert.True(delivery.Delivered);
        Assert.True(delivery.LandedOnTyping);
        Assert.Equal(1, courier.LandedOnTyping);
        Assert.True(delivery.Waited >= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void The_never_steal_mode_queues_instead_of_taking_the_foreground()
    {
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var clock = new FakeClock(Noon);
        hands.Idle = TimeSpan.Zero;

        var courier = new Courier(host, hands, clock)
        {
            Policy = FocusPolicy.NeverSteal,
            Patience = TimeSpan.FromSeconds(5),
            Rest = by => clock.Advance(by),
        };

        var first = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "verdict");
        var second = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "next mission");

        Assert.False(first.Delivered);
        Assert.Empty(hands.Sent);
        Assert.Equal(new[] { "verdict", "next mission" }, courier.Queued.Select(l => l.Body).ToArray());
        Assert.Equal(0, courier.LandedOnTyping);
        Assert.False(second.Delivered);

        hands.Idle = TimeSpan.FromMinutes(3);
        var drained = courier.Drain();

        // Oldest first: a next mission arriving before the verdict explaining it is worse than
        // both arriving late.
        Assert.Equal(new[] { "verdict", "next mission" }, drained.Select(d => d.Letter.Body).ToArray());
        Assert.Equal(new[] { "verdict", "next mission" }, hands.Sent.Select(s => s.Text).ToArray());
        Assert.Empty(courier.Queued);
    }

    [Fact]
    public void A_chair_with_no_window_is_a_failed_delivery_and_not_a_crash()
    {
        using var space = TestWorkspace.Create();
        space.Host.Seat(ChairKind.Worker);
        var courier = new Courier(space.Host, new FakeHands());

        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "hello");

        Assert.False(delivery.Delivered);
        Assert.Empty(courier.Sent);
    }

    [Fact]
    public void A_foreground_that_refuses_to_move_is_a_failed_delivery_and_nothing_is_typed()
    {
        // ⚠️ This is what UIPI looks like from here: no error, no exception, the input simply does
        // not arrive. Treating a refused foreground as success would record a verdict as delivered
        // that the worker never saw, and the cycle would wait on an answer to a message nobody got.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        hands.FocusMoves = false;
        var courier = new Courier(host, hands);

        var delivery = courier.Send(ChairKind.Supervisor, ChairKind.Worker, "hello");

        Assert.False(delivery.Delivered);
        Assert.Empty(hands.Sent);
        Assert.Empty(courier.Sent);
    }

    [Fact]
    public void A_letter_goes_to_the_window_the_chair_has_now_not_the_one_it_had_when_it_was_written()
    {
        // A chair rotates between the verdict being written and it being typed — the ordinary case
        // in a long night. Delivering to the handle captured at writing time would type the next
        // mission into a window that has already closed.
        using var space = TestWorkspace.Create();
        var (host, hands) = Seated(space);
        var courier = new Courier(host, hands);

        var letter = courier.Write(ChairKind.Supervisor, ChairKind.Worker, "next mission");
        var newWindow = new ChairWindow(0x777, 4, "SISYPHOS Worker #2", "CASCADIA_HOSTING_WINDOW_CLASS");
        host.AttachWindow(ChairKind.Worker, newWindow);

        courier.Deliver(letter);

        Assert.Equal(newWindow, hands.Sent.Single().Window);
    }
}
/// <summary>A proof the test decides for itself.</summary>
internal sealed class FakeProof : IDeliveryProof
{
    /// <summary>How many times it is asked before it says the prompt arrived. -1 means never.</summary>
    public int LandsAfter { get; set; } = -1;

    public int Asked { get; private set; }

    public bool Landed(ChairKind chair, DateTimeOffset after) => LandsAfter >= 0 && ++Asked > LandsAfter;
}
