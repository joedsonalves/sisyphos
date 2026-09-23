using System.Globalization;
using System.Text;
using System.Text.Json;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Reporting;

/// <summary>
/// What the operator reads in the morning: what left the machine, how hard it was judged, what was
/// asked without them, and whether anything is holding the pair still.
/// </summary>
/// <remarks>
/// The operator asked, on 23/09/2026, to wake up to "the git log with one commit per update in my
/// voice; what was decided without me and why; what was asked in SISYPHOS.md; and how much it cost,
/// with the rung the supervisor spent it at". Every line here is read from something the tool wrote
/// — git, the verdict log, the clock's log, the interview file, the stop and the park — and not one
/// of them is obtained by asking a chair, which would cost a turn to learn what is already on disk.
///
/// ⚠️ <b>The rungs are the cost, until a real meter exists.</b> There is no spend meter in this
/// codebase; what there is, is the rung each verdict was given at, which decides the model and
/// roughly the price. §11 asks two questions of that distribution, and the report asks them too:
/// audit near zero means the ladder became a stamp, and above about a tenth the supervisor became a
/// second worker.
/// </remarks>
public static class MorningReport
{
    public static string Compose(SisyphosPaths paths, DateTimeOffset since, DateTimeOffset now)
    {
        var text = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;

        text.AppendLine($"SISYPHOS · {paths.RepositoryRoot}");
        text.AppendLine(string.Create(invariant, $"since {WakeCall.Clock(since)} — {Durations.Describe(now - since)}"));
        text.AppendLine();

        State(paths, now, text);
        Verdicts(paths, since, text);
        History(paths, since, text);
        Asked(paths, text);
        Clock(paths, since, text);

        return text.ToString().TrimEnd();
    }

    private static void State(SisyphosPaths paths, DateTimeOffset now, StringBuilder text)
    {
        if (new StopSign(paths).Current() is { } stop)
        {
            text.AppendLine($"⏹  STOPPED by {stop.By} at {WakeCall.Clock(stop.At)}: {stop.Why}");
            text.AppendLine("   Nothing moves until you start it again: sisyphos go --i-am-the-operator \"yes, resume the pair\"");
            text.AppendLine();
        }

        if (new QuotaWatch(paths).Current() is { } park)
        {
            text.AppendLine($"⏸  parked on the allowance until {WakeCall.Clock(park.Until)} — nothing failed, the meter ran out");
            text.AppendLine();
        }

        var publication = new PublicationStore(paths).Read();
        text.AppendLine($"publication  {publication.Mode} — {publication.Because}");
        text.AppendLine();
    }

    private static void Verdicts(SisyphosPaths paths, DateTimeOffset since, StringBuilder text)
    {
        var verdicts = Read(Path.Combine(paths.StateRoot, "verdicts.jsonl"))
            .Where(v => v.Given >= since)
            .ToList();

        text.AppendLine($"--- cycles judged: {verdicts.Count} ---");
        if (verdicts.Count == 0)
        {
            text.AppendLine("  none in this window.");
            text.AppendLine();
            return;
        }

        var accepted = verdicts.Count(v => v.Outcome == "Accepted");
        text.AppendLine($"  {accepted} accepted, {verdicts.Count - accepted} returned");
        text.AppendLine(
            $"  gate: {verdicts.Count(v => v.Gate == "passed")} passed, {verdicts.Count(v => v.Gate == "failed")} failed, " +
            $"{verdicts.Count(v => v.Gate == "nothing measured")} measured nothing" +
            (verdicts.Count(v => v.AgainstTheGate) is > 0 and var against ? $" · {against} accepted AGAINST the gate" : string.Empty));

        var rungs = new[] { "Reading", "Sample", "Inspection", "Audit" }
            .Select((rung, i) => (Label: $"T{i} {rung.ToLowerInvariant()}", Count: verdicts.Count(v => v.Rung == rung)))
            .ToList();

        text.AppendLine("  depth: " + string.Join(" · ", rungs.Select(r => $"{r.Label} {r.Count}")));

        var audits = rungs[3].Count / (double)verdicts.Count;
        if (verdicts.Count >= 10 && audits == 0)
        {
            text.AppendLine("  ⚠️ no audit in ten cycles or more: the ladder may have become a stamp (§11)");
        }
        else if (audits > 0.10)
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  ⚠️ {audits:P0} of cycles went to audit: the supervisor may have become a second worker (§11)"));
        }

        var flags = verdicts
            .SelectMany(v => v.Flags)
            .GroupBy(f => f)
            .OrderByDescending(g => g.Count())
            .Take(4)
            .Select(g => $"{g.Key} ×{g.Count()}")
            .ToList();

        if (flags.Count > 0)
        {
            text.AppendLine("  flagged: " + string.Join(", ", flags));
        }

        text.AppendLine();
    }

    private static void History(SisyphosPaths paths, DateTimeOffset since, StringBuilder text)
    {
        if (!Directory.Exists(Path.Combine(paths.RepositoryRoot, ".git")))
        {
            return;
        }

        var after = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var commits = Lines(paths, ["log", $"--since={after}", "--no-merges", "--format=%h %s"]);
        var merges = Lines(paths, ["log", $"--since={after}", "--merges", "--format=%s"]);
        var pulls = merges.Count(m => m.StartsWith("Merge pull request", StringComparison.Ordinal));

        text.AppendLine($"--- history: {commits.Count} commit(s)" + (pulls > 0 ? $", {pulls} pull request(s) merged" : string.Empty) + " ---");
        foreach (var commit in commits.Take(30))
        {
            text.AppendLine("  " + commit);
        }

        if (commits.Count > 30)
        {
            text.AppendLine($"  … and {commits.Count - 30} more (git log)");
        }

        var unpushed = new RepoJournal(paths).Unpushed();
        if (unpushed > 0 && new PublicationStore(paths).Read().LeavesTheMachine)
        {
            text.AppendLine($"  ⚠️ {unpushed} commit(s) have not left this machine: sisyphos journal --push");
        }

        text.AppendLine();
    }

    private static void Asked(SisyphosPaths paths, StringBuilder text)
    {
        var reading = new Interview(paths).Read();

        text.AppendLine($"--- asked without you: {reading.Open.Count} open, {reading.Answered.Count} answered (SISYPHOS.md) ---");
        foreach (var question in reading.Open.Take(10))
        {
            text.AppendLine($"  {question.Id} · {question.Title}");
            text.AppendLine($"       without an answer: {Short(question.WithoutAnAnswer)}");
        }

        if (reading.WasWrittenByHand)
        {
            text.AppendLine("  ⚠️ SISYPHOS.md carries text SISYPHOS did not write — read `sisyphos answers`");
        }

        text.AppendLine();
    }

    private static void Clock(SisyphosPaths paths, DateTimeOffset since, StringBuilder text)
    {
        var log = Path.Combine(paths.StateRoot, "clock.log");
        if (!File.Exists(log))
        {
            return;
        }

        var lines = File.ReadLines(log)
            .Where(line => line.Length > 20 &&
                           DateTimeOffset.TryParseExact(line[..20], "yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) &&
                           at >= since)
            .ToList();

        var fired = lines.Count(l => l.Contains(" fired ", StringComparison.Ordinal));
        var late = lines.Count(l => l.Contains(" fired ", StringComparison.Ordinal) && l.EndsWith(" late", StringComparison.Ordinal));
        var lost = lines.Count(l => l.Contains(" LOST ", StringComparison.Ordinal));

        text.AppendLine($"--- the clock: {fired} call(s)" + (late > 0 ? $", {late} late" : string.Empty) + (lost > 0 ? $", ⚠️ {lost} LOST" : string.Empty) + " ---");

        var alarms = new AlarmClock(paths).All();
        foreach (var alarm in alarms.Take(5))
        {
            text.AppendLine($"  pending {alarm.Id} {alarm.Kind.ToString().ToLowerInvariant()} for the {alarm.Chair.ToString().ToLowerInvariant()} at {WakeCall.Clock(alarm.At)}");
        }

        text.AppendLine();
    }

    private sealed record VerdictLine(
        string Outcome,
        string Rung,
        string Gate,
        bool AgainstTheGate,
        IReadOnlyList<string> Flags,
        DateTimeOffset Given);

    private static IEnumerable<VerdictLine> Read(string file)
    {
        if (!File.Exists(file))
        {
            yield break;
        }

        foreach (var line in File.ReadLines(file))
        {
            VerdictLine? verdict = null;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                verdict = new VerdictLine(
                    root.GetProperty("outcome").GetString() ?? string.Empty,
                    root.GetProperty("rung").GetString() ?? string.Empty,
                    root.GetProperty("gate").GetString() ?? string.Empty,
                    root.GetProperty("againstTheGate").GetBoolean(),
                    [.. root.GetProperty("flags").EnumerateArray().Select(f => f.GetString() ?? string.Empty)],
                    root.GetProperty("given").GetDateTimeOffset());
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                // A line that does not read is skipped, not fatal: this is a morning summary, and the
                // file it comes from is still there to be read by hand.
            }

            if (verdict is not null)
            {
                yield return verdict;
            }
        }
    }

    private static List<string> Lines(SisyphosPaths paths, IReadOnlyList<string> arguments)
    {
        var ran = Shell.Run("git", arguments, paths.RepositoryRoot, TimeSpan.FromSeconds(30));
        return ran.Ok
            ? [.. ran.Output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            : [];
    }

    private static string Short(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 110 ? line : line[..110] + " …";
    }
}
