using System.Text.Json;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Quota;

/// <param name="Kind">Which wall was hit.</param>
/// <param name="Phrase">What the session was told, verbatim.</param>
/// <param name="Chair">Which chair reported it.</param>
/// <param name="Since">When the loop parked.</param>
/// <param name="Until">When it may try again.</param>
/// <param name="OpenTurnId">The turn that was in flight, if there was one.</param>
public sealed record Park(
    QuotaKind Kind,
    string Phrase,
    ChairKind Chair,
    DateTimeOffset Since,
    DateTimeOffset Until,
    string? OpenTurnId)
{
    public TimeSpan Left(DateTimeOffset now) => Until > now ? Until - now : TimeSpan.Zero;

    public bool Over(DateTimeOffset now) => now >= Until;
}

/// <summary>
/// Parks the pair when the allowance runs out, and brings it back when the window reopens.
/// </summary>
/// <remarks>
/// ⚠️ <b>Parked, not stopped, and the difference is the whole feature.</b> A loop that dies on a
/// quota wall loses the night; a loop that retries into the wall burns what is left of the
/// allowance on refusals and then looks broken. Parking records what was in flight, waits, and
/// comes back to the same mission.
///
/// ⚠️ <b>It is on disk, and that is load-bearing.</b> This project's own build rule kills the
/// process — the exe locks its DLLs — so a park held only in memory is a park that a rebuild turns
/// into an immediate retry against a wall that has not moved. Anything that starts up reads this
/// file first.
///
/// ⚠️ <b>Both chairs park together.</b> They run on one account, so one wall is both walls.
/// Keeping the supervisor working while the worker is blocked would spend the reopened allowance
/// on judging a turn that nobody can answer.
/// </remarks>
public sealed class QuotaWatch(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string File => Path.Combine(paths.StateRoot, "quota.json");

    /// <summary>The park in force, or null when the pair is free to work.</summary>
    public Park? Current()
    {
        if (!System.IO.File.Exists(File))
        {
            return null;
        }

        try
        {
            var park = JsonSerializer.Deserialize<Park>(System.IO.File.ReadAllText(File));
            return park is null || park.Over(_clock.GetUtcNow()) ? null : park;
        }
        catch (JsonException)
        {
            // ⚠️ Unreadable reads as not parked, and that is the uncomfortable direction — it lets
            // the loop try again. It is still the right one: the alternative is a corrupt cache file
            // holding the pair still for ever with nobody able to say why, and one refused request
            // costs a second while a permanent false park costs the night.
            return null;
        }
    }

    public bool IsParked() => Current() is not null;

    /// <summary>
    /// The last park recorded, whether or not it is still in force.
    /// </summary>
    /// <remarks>
    /// ⚠️ Needed because the interesting moment is the one <see cref="Current"/> hides: the park has
    /// just expired. Nothing happens at that moment on its own — the session is still sitting at a
    /// prompt it stopped answering hours ago, and a window reopening is invisible from in there. To
    /// say "carry on, and here is the turn you still owe" the tool has to still know what the park
    /// was, after it stopped being one.
    /// </remarks>
    public Park? Last()
    {
        if (!System.IO.File.Exists(File))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Park>(System.IO.File.ReadAllText(File));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string ReturnedFile => Path.Combine(paths.StateRoot, "quota-returned.json");

    /// <summary>Whether this chair has already been told that this park is over.</summary>
    /// <remarks>
    /// Keyed on when the park started, so a later wall tells the chair again. Without it the sweep
    /// would say "the window has reopened, carry on" every thirty seconds, for ever — and a chair
    /// being told to restart twice a minute is a chair that never finishes a thought.
    /// </remarks>
    public bool AlreadyBack(ChairKind chair) =>
        Last() is { } park && Returned().TryGetValue(chair.ToString(), out var told) && told == park.Since;

    public void CameBack(ChairKind chair)
    {
        if (Last() is not { } park)
        {
            return;
        }

        var all = Returned();
        all[chair.ToString()] = park.Since;

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(ReturnedFile, JsonSerializer.Serialize(all, Json));
    }

    private Dictionary<string, DateTimeOffset> Returned()
    {
        if (!System.IO.File.Exists(ReturnedFile))
        {
            return new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(
                System.IO.File.ReadAllText(ReturnedFile), Json)
                ?? new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Records that the allowance ran out, and for how long.
    /// </summary>
    /// <remarks>
    /// The turn in flight is recorded rather than closed. It was not abandoned and it did not fail
    /// — nobody gave up, the meter ran out — and closing it here would hand the supervisor an
    /// envelope that says nothing and cost a judgement on work that is still half done.
    /// </remarks>
    public Park Report(QuotaSignal signal, ChairKind chair, string? openTurnId)
    {
        var now = _clock.GetUtcNow();
        var park = new Park(
            signal.Kind,
            signal.Phrase,
            chair,
            now,
            now + QuotaDetector.WaitFor(signal, now),
            openTurnId);

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(park, Json));
        return park;
    }

    /// <summary>Lifts the park. Called when the window reopens, or by the operator.</summary>
    public void Lift()
    {
        try
        {
            System.IO.File.Delete(File);
        }
        catch (IOException)
        {
            // A park that outlives its own deadline is already treated as lifted by Current().
        }
    }

    /// <summary>
    /// What the operator sees, and what a resumed session is told about the gap in its own history.
    /// </summary>
    /// <remarks>
    /// ⚠️ A session that comes back after a wall and is told nothing concludes it failed. It then
    /// spends its first turn re-checking work that was fine, or worse, undoing it. Saying "you were
    /// paused because the allowance ran out, not because anything went wrong" is a sentence that
    /// saves a turn every time it is needed.
    /// </remarks>
    public string Explain(Park park)
    {
        var reopens = park.Kind is QuotaKind.Weekly
            ? $"the weekly allowance resets around {park.Until.ToLocalTime():f}"
            : $"the window reopens around {park.Until.ToLocalTime():t}";

        var left = park.Left(_clock.GetUtcNow());

        return
            $"[SISYPHOS measured] The pair is parked: the {park.Chair} chair hit the allowance " +
            $"({park.Phrase.Trim()}). Nothing failed and nobody gave up — the meter ran out. " +
            Environment.NewLine +
            $"Parked since {park.Since.ToLocalTime():t}; {reopens}" +
            (left > TimeSpan.Zero ? $", about {Describe(left)} from now." : ", and that has passed.") +
            (park.OpenTurnId is { } turn
                ? Environment.NewLine + $"The turn that was in flight is {turn}. It was not closed, " +
                  "not abandoned and not judged: it resumes where it stopped."
                : string.Empty);
    }

    // Invariant: a resumed chair reads this, and "2,5 hours" is not a number in English.
    private static string Describe(TimeSpan left) => left.TotalHours switch
    {
        < 1 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{left.TotalMinutes:F0} minutes"),
        < 48 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{left.TotalHours:F1} hours"),
        _ => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{left.TotalDays:F1} days"),
    };
}
