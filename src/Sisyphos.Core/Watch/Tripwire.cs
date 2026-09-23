using System.Text.RegularExpressions;

using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Watch;

/// <summary>What the tool has seen while the worker works. All of it free.</summary>
/// <param name="Chair">Whose turn is being watched.</param>
/// <param name="Turn">The open turn, if there is one.</param>
/// <param name="OpenFor">How long it has been open.</param>
/// <param name="QuietFor">How long since anything at all happened: file, command, or output.</param>
/// <param name="Changed">What has changed on disk since the turn opened.</param>
/// <param name="Commands">Command lines run through the bridge during this turn.</param>
/// <param name="GateBrokenFor">How long the gate has been failing, or null if it is not.</param>
/// <param name="MedianTurn">How long a turn usually takes here, from closed turns.</param>
/// <param name="MissionMentioned">Paths the mission named, when it named any.</param>
/// <param name="AsleepUntil">
/// When the chair asked the tool to wake it, if it is asleep on purpose. A declared sleep is not a
/// silence and not a turn that is running long: it is a chair waiting for a moment it named.
/// </param>
public sealed record WatchState(
    ChairKind Chair,
    Turn? Turn,
    TimeSpan OpenFor,
    TimeSpan QuietFor,
    RepoReading Changed,
    IReadOnlyList<string> Commands,
    TimeSpan? GateBrokenFor,
    TimeSpan? MedianTurn,
    IReadOnlyList<string> MissionMentioned,
    DateTimeOffset? AsleepUntil = null,
    bool KeptLocal = false);

/// <param name="Wire">Which wire.</param>
/// <param name="Says">What was seen, in words the supervisor reads.</param>
/// <param name="Urgent">
/// True for the one wire that is about losing work rather than about drifting.
/// </param>
public sealed record TripwireHit(string Wire, string Says, bool Urgent = false);

/// <summary>
/// Conditions that wake the supervisor in the middle of the worker's turn.
/// </summary>
/// <remarks>
/// ⚠️ <b>Touching a wire does not stop the worker.</b> The supervisor gets the fact and the current
/// state and decides: let it run, send a note, or interrupt. Stopping the worker by automatic rule
/// is how RolloutLoud used to end missions on a clock — a measure the work does not have — and it
/// is the failure this design is built to avoid repeating.
///
/// ⚠️ And every one of these is watched, not asked. A wire that needed a chair to report something
/// would cost a turn to check, which is the whole point of the second rule: watching is continuous
/// and free, judging is once and expensive.
/// </remarks>
public static class Tripwires
{
    /// <summary>How long a chair may say nothing at all before it is worth mentioning.</summary>
    public static TimeSpan Silence { get; } = TimeSpan.FromMinutes(20);

    /// <summary>How long a red gate may stay red while work continues.</summary>
    /// <remarks>
    /// Building on top of broken multiplies the repair: every turn after the break is written
    /// against a state nobody has verified, and untangling which change caused what costs more
    /// than the original fix by an order of magnitude.
    /// </remarks>
    public static TimeSpan BrokenBuild { get; } = TimeSpan.FromMinutes(15);

    /// <summary>How many times the median a turn may run before it is worth mentioning.</summary>
    public static int TooLongMultiple { get; } = 3;

    /// <summary>What publishes a project: a push, a new remote, a repository, a pull request, a release.</summary>
    private static readonly Regex Publishes = new(
        @"\bgit\b.*\b(push|remote\s+(add|set-url))\b|\bgh\s+(repo\s+create|pr\s+create|release\s+create)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyList<TripwireHit> Check(WatchState state)
    {
        var hits = new List<TripwireHit>();

        // 1. Destructive git. The only urgent one, because it is the only one that destroys work
        //    that already exists rather than risking work that does not yet.
        foreach (var command in state.Commands)
        {
            if (RepoJournal.WhatI4Forbids(command) is { } forbidden)
            {
                hits.Add(new TripwireHit(
                    "destructive-git",
                    $"The {state.Chair} chair ran something clause I4 forbids ({forbidden}): {Short(command)}. " +
                    "That is the class of command that loses earlier cycles' work.",
                    Urgent: true));
            }
        }

        // 1b. A project the operator keeps local, being published. Urgent for the same reason as
        //     destructive git and worse: a push can be reverted, and publishing cannot be unpublished.
        //     The operator chose this project stays on the machine; no chair may decide otherwise.
        if (state.KeptLocal && state.Commands.FirstOrDefault(Publishes.IsMatch) is { } published)
        {
            hits.Add(new TripwireHit(
                "publishing-a-local-project",
                $"The operator keeps this project on this machine, and the {state.Chair} chair ran: {Short(published)}. " +
                "Publishing cannot be undone the way a commit can.",
                Urgent: true));
        }

        // 2. Drift: a file changed that the mission did not mention. Honest drift is the ordinary
        //    kind — a session follows a thread and ends up somewhere nobody agreed to.
        if (state.MissionMentioned.Count > 0)
        {
            var strayed = state.Changed.Files
                .Select(f => f.Path)
                .Where(p => !state.MissionMentioned.Any(m => p.Contains(m, StringComparison.OrdinalIgnoreCase)))
                .Take(6)
                .ToArray();

            if (strayed.Length > 0)
            {
                hits.Add(new TripwireHit(
                    "outside-the-mission",
                    $"Files changed that the mission did not mention: {string.Join(", ", strayed)}."));
            }
        }

        // ⚠️ A chair asleep until a moment it named is neither quiet nor slow. Without this, the
        // first hourly candle a trading chair sleeps through would wake the supervisor to say the
        // worker had gone dead — and the supervisor, reasonably, would go and poke it awake. The
        // two wires about losing work, drift and destructive git, still speak while it sleeps.
        var asleep = state.AsleepUntil is not null;

        // 3. Nothing at all for a long time. Stuck, or in a dead end and not saying so.
        if (!asleep && state.QuietFor >= Silence)
        {
            hits.Add(new TripwireHit(
                "gone-quiet",
                $"Nothing for {state.QuietFor.TotalMinutes:F0} minutes: no file changed, no command run, " +
                "nothing written. Either it is thinking hard or it is stuck, and from out here those look the same."));
        }

        // 4. Building on top of broken.
        if (state.GateBrokenFor is { } broken && broken >= BrokenBuild)
        {
            hits.Add(new TripwireHit(
                "building-on-broken",
                $"The gate has been failing for {broken.TotalMinutes:F0} minutes and work has continued. " +
                "Every change after the break is written against a state nobody has verified."));
        }

        // 5. Far longer than a turn usually takes here.
        if (!asleep && state.MedianTurn is { } median && median > TimeSpan.Zero && state.OpenFor > median * TooLongMultiple)
        {
            hits.Add(new TripwireHit(
                "much-longer-than-usual",
                $"This turn has run {state.OpenFor.TotalMinutes:F0} minutes against a median of " +
                $"{median.TotalMinutes:F0}. Either it is too big or it is stuck."));
        }

        return hits;
    }

    /// <summary>The median of what turns have actually taken here, rather than a number in a config.</summary>
    /// <remarks>
    /// ⚠️ Median rather than mean, and measured rather than configured. One eight-hour turn that
    /// went wrong would drag a mean up far enough that nothing ever trips again — which is the
    /// quiet way a watchdog stops working.
    /// </remarks>
    public static TimeSpan? MedianOf(IEnumerable<Turn> closed)
    {
        var durations = closed
            .Select(t => t.Duration)
            .Where(d => d is { } value && value > TimeSpan.Zero)
            .Select(d => d!.Value.Ticks)
            .OrderBy(t => t)
            .ToArray();

        if (durations.Length == 0)
        {
            return null;
        }

        return TimeSpan.FromTicks(durations[durations.Length / 2]);
    }

    private static string Short(string command) =>
        command.Length <= 100 ? command : command[..100] + " …";
}
