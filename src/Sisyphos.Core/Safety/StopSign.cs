using System.Globalization;
using System.Text;
using System.Text.Json;

using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Safety;

/// <param name="By">Who stopped it: the operator, the window, or a chair pulling the brake.</param>
/// <param name="Why">In their words.</param>
/// <param name="At">When.</param>
public sealed record StopRecord(string By, string Why, DateTimeOffset At);

/// <summary>
/// Clause I3: the operator can stop everything, at any moment, and the stop is immediate.
/// </summary>
/// <remarks>
/// ⚠️ <b>I3 was an immutable clause with no code behind it.</b> Every other clause had a mechanism —
/// the gate, the journal, the refusal of force-push, the charter check. This one was a sentence in
/// the charter, and a pair that wakes itself on the hour and trades with the operator's money is the
/// wrong thing to leave running on a sentence.
///
/// ⚠️ <b>A file, because a file works when nothing else does.</b> The window can hang, the bridge
/// can be dead, the operator can be on another machine with only a synced folder. Creating
/// <c>.sisyphos/STOP</c> — by hand, by `sisyphos stop`, by the window's button, by a bot's own
/// safety check — stops the pair. An empty or unreadable STOP is still a STOP: a brake that needs the
/// right paperwork to work is not a brake.
///
/// ⚠️ <b>Anybody may stop it; only the operator starts it again.</b> A chair pulling the brake is the
/// safe direction — the worst it costs is a quiet night. A chair lifting it is the agent that edits
/// its own guidelines taking the brakes off first, so lifting takes an <see cref="OperatorAct"/>,
/// which nothing in Core can make. And a STOP that simply disappears without one is put back by the
/// bridge, rather than read as the operator changing their mind.
///
/// Stopping is immediate for delivery and polite for work: nothing new is typed into a chair, the
/// clock calls nobody, and each chair is told once to finish its sentence and close its envelope.
/// Killing a session mid-write would lose the only record of what it was doing.
/// </remarks>
public sealed class StopSign(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The sentinel. Its existence is the whole of the stop.</summary>
    public string File => Path.Combine(paths.StateRoot, "STOP");

    /// <summary>When the operator last lifted a stop, and how. Never written by anything else.</summary>
    public string LiftedFile => Path.Combine(paths.StateRoot, "STOP.lifted");

    public bool InForce => System.IO.File.Exists(File);

    /// <summary>The stop in force, or null. An unreadable STOP is still a stop.</summary>
    public StopRecord? Current()
    {
        if (!System.IO.File.Exists(File))
        {
            return null;
        }

        string text;
        DateTimeOffset written;
        try
        {
            text = System.IO.File.ReadAllText(File);
            written = new DateTimeOffset(System.IO.File.GetLastWriteTimeUtc(File), TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new StopRecord("somebody", "the STOP file exists and could not be read", _clock.GetUtcNow());
        }

        try
        {
            if (JsonSerializer.Deserialize<StopRecord>(text, Json) is { By.Length: > 0 } record)
            {
                return record;
            }
        }
        catch (JsonException)
        {
            // Written by hand, which is exactly the case this file exists for.
        }

        return new StopRecord(
            "somebody, by hand",
            text.Trim().Length > 0 ? text.Trim() : "(the STOP file says nothing, and it does not have to)",
            written);
    }

    /// <summary>Stops the pair. Anybody may; it is the safe direction.</summary>
    public StopRecord Raise(string by, string why)
    {
        var record = new StopRecord(
            string.IsNullOrWhiteSpace(by) ? "somebody" : by.Trim(),
            string.IsNullOrWhiteSpace(why) ? "no reason given, and none is needed" : why.Trim(),
            _clock.GetUtcNow());

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
        return record;
    }

    /// <summary>
    /// Starts the pair again. Only the operator's own act does it.
    /// </summary>
    /// <exception cref="ArgumentException">The act is about something else.</exception>
    public StopRecord? Lift(OperatorAct act)
    {
        if (!string.Equals(act.About, OperatorAct.TheResume, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"That act was about '{act.About}'. Starting the pair again takes an act about '{OperatorAct.TheResume}'.",
                nameof(act));
        }

        var lifted = Current();

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(
            LiftedFile,
            JsonSerializer.Serialize(new { act.What, When = act.When.ToString("O", CultureInfo.InvariantCulture), Lifted = lifted }, Json),
            new UTF8Encoding(false));

        try
        {
            System.IO.File.Delete(File);
        }
        catch (IOException)
        {
            // Being written at this very moment: the next read still sees a stop, which is the
            // safe way for this to be wrong.
        }

        return lifted;
    }

    /// <summary>Whether the operator lifted a stop at or after this moment.</summary>
    /// <remarks>
    /// What tells a stop the operator lifted apart from a stop file that simply vanished. The lift
    /// record is written before the sentinel is removed, so the two can never be seen the wrong way
    /// round.
    /// </remarks>
    public bool LiftedSince(DateTimeOffset since)
    {
        if (!System.IO.File.Exists(LiftedFile))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(System.IO.File.ReadAllText(LiftedFile));
            return document.RootElement.TryGetProperty("When", out var when) &&
                   DateTimeOffset.TryParse(when.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) &&
                   at >= since;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return false;
        }
    }

    /// <summary>What a chair is told, once, when the pair is stopped.</summary>
    public static string Notice(StopRecord stop) =>
        string.Create(CultureInfo.InvariantCulture, $"STOP — {stop.By} stopped the pair at {stop.At.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC: {stop.Why}") +
        Environment.NewLine + Environment.NewLine +
        "Finish the sentence you are writing. If a turn is open, close it with `sisyphos turn` and say in " +
        "--unsure that it was stopped. Then do nothing else: start nothing, sleep nothing, and stop any " +
        "process you started that is still running — a bot that keeps trading after a STOP is the worst " +
        "bug this project can have." +
        Environment.NewLine + Environment.NewLine +
        "Nothing new will be typed into this window until the operator starts the pair again. Only the " +
        "operator can; do not remove the STOP file.";
}
