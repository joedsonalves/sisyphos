using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Mail;

/// <param name="Asked">Whether a switch was actually sent.</param>
/// <param name="Model">The model the chair is now believed to be running.</param>
/// <param name="Said">What to show the operator.</param>
public sealed record ModelChange(bool Asked, string Model, string Said);

/// <summary>
/// Asks a chair to change model, by typing into its window like everything else.
/// </summary>
/// <remarks>
/// There is no API for this: a chair is a Claude Code session, and the way a session changes model
/// is <c>/model</c> typed at its prompt. The courier already types into that window, so this is the
/// same mechanism wearing a different sentence.
///
/// ⚠️ <b>Sent only when it differs from what SISYPHOS last asked for</b>, and that is not tidiness.
/// The prompt cache is per model, so every switch throws away the cached prefix that chair just
/// paid to build. Switching per turn would cost more than the cheaper model saves, which is why the
/// mapping is by rung and the rungs are stable.
///
/// ⚠️ <b>And it is a request, not a reading.</b> The operator can type in that window too. What is
/// recorded is the last thing the tool asked for; anything shown to them has to say so.
/// </remarks>
public sealed class ModelSwitch(SisyphosHost host, Courier courier)
{
    /// <summary>Puts a chair on a model, if it is not believed to be on it already.</summary>
    public ModelChange Ensure(ChairKind chair, string model)
    {
        var seat = host.ChairFor(chair);

        if (string.Equals(seat.Model, model, StringComparison.OrdinalIgnoreCase))
        {
            return new ModelChange(false, model, $"The {chair} chair is already on {model}. Nothing sent, cache kept.");
        }

        if (seat.Window is null)
        {
            // Recorded anyway: the chair has no window yet, and the launcher will open it on this
            // model. Refusing here would leave the first session of every chair unrecorded.
            host.SetModel(chair, model);
            return new ModelChange(false, model, $"The {chair} chair has no window yet. {model} recorded for when it opens.");
        }

        // ⚠️ Sent as a Command, which is the one letter kind delivered with nothing added. A
        // "[SISYPHOS measured]" label in front of /model turns a slash command into a sentence that
        // starts with a bracket, and the session answers it in prose instead of switching.
        var delivery = courier.Send(chair, chair, $"/model {model}", LetterKind.Command);

        if (delivery.Delivered)
        {
            host.SetModel(chair, model);
        }

        return new ModelChange(
            delivery.Delivered,
            delivery.Delivered ? model : seat.Model ?? "unknown",
            delivery.Delivered
                ? $"Asked the {chair} chair to switch to {model}."
                : $"Could not reach the {chair} chair's window, so it is still on {seat.Model ?? "whatever it started with"}.");
    }

    /// <summary>Puts a chair on an effort level, if it is not believed to be on it already.</summary>
    /// <param name="chair">Which chair.</param>
    /// <param name="effort">A level, or null for Claude Code's own default.</param>
    /// <remarks>
    /// Called where <see cref="Ensure"/> is — before a mission reaches the worker, before a dossier
    /// reaches the supervisor — so a level the operator changes in the window lands at the next turn,
    /// never in the middle of one.
    ///
    /// ⚠️ <b>Nothing is typed for a chair nobody asked about yet when the answer is the default.</b> After
    /// a restart the tool does not know what a window is running, and a session that was opened
    /// without <c>--effort</c> is already on the default; typing <c>/effort auto</c> into every window at
    /// every restart would be noise in a prompt that may be mid-thought. A level is always typed, because
    /// then the operator asked for something the default is not.
    /// </remarks>
    public ModelChange EnsureEffort(ChairKind chair, string? effort)
    {
        var seat = host.ChairFor(chair);
        var wanted = Effort.TryRead(effort, out var level) ? level ?? Effort.Automatic : Effort.Automatic;

        if (string.Equals(seat.Effort, wanted, StringComparison.OrdinalIgnoreCase) ||
            (seat.Effort is null && wanted == Effort.Automatic))
        {
            host.SetEffort(chair, wanted);
            return new ModelChange(false, wanted, $"The {chair} chair is already at effort {wanted}. Nothing sent.");
        }

        if (seat.Window is null)
        {
            host.SetEffort(chair, wanted);
            return new ModelChange(false, wanted, $"The {chair} chair has no window yet. Effort {wanted} recorded for when it opens.");
        }

        // A Command, like /model: a label in front of a slash command makes it a sentence.
        var delivery = courier.Send(chair, chair, $"/effort {wanted}", LetterKind.Command);

        if (delivery.Delivered)
        {
            host.SetEffort(chair, wanted);
        }

        return new ModelChange(
            delivery.Delivered,
            delivery.Delivered ? wanted : seat.Effort ?? "unknown",
            delivery.Delivered
                ? $"Asked the {chair} chair to think at effort {wanted}."
                : $"Could not reach the {chair} chair's window, so its effort is still {seat.Effort ?? "whatever it started with"}.");
    }
}
