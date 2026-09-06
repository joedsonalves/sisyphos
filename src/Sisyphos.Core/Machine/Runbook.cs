using System.Text;

namespace Sisyphos.Core.Machine;

/// <summary>
/// One thing this machine knows how to do, written down so no session has to find out again.
/// </summary>
/// <remarks>
/// The cheapest knowledge SISYPHOS has and the one no model brings with it: where Android Studio
/// is installed <i>here</i>, how to bring the phone on the cable up in <c>scrcpy</c>, which Python
/// is the machine's and which is the virtual environment's.
///
/// ⚠️ <b>A stale runbook is worse than no runbook.</b> A session with none investigates; a session
/// with a wrong one insists, and spends a turn being confident about a path that no longer exists.
/// That is why <see cref="LastWorked"/> is not optional and why a session that follows one and
/// finds it wrong fixes it in the same turn. It is the only kind of maintenance that survives
/// nobody watching.
/// </remarks>
/// <param name="Slug">File name, and how it is asked for.</param>
/// <param name="Title">What it does, in one line.</param>
/// <param name="Command">The exact command, with this machine's real paths.</param>
/// <param name="Preconditions">What has to be plugged in, running, or open first.</param>
/// <param name="LooksRight">How a session knows it worked, without asking anybody.</param>
/// <param name="GoesWrong">What has already gone wrong here, and what it was.</param>
/// <param name="LastWorked">When somebody last confirmed it. Null means nobody ever has.</param>
public sealed record Runbook(
    string Slug,
    string Title,
    string Command,
    IReadOnlyList<string> Preconditions,
    string LooksRight,
    IReadOnlyList<string> GoesWrong,
    DateOnly? LastWorked)
{
    /// <summary>How old a confirmation gets before it is worth doubting.</summary>
    /// <remarks>
    /// Ninety days is a guess, and it is labelled as one. What it is not is a silent guess: a
    /// runbook past it is shown as unconfirmed rather than removed, because the command is probably
    /// still right and being told "this has not been checked since May" is what a session needs to
    /// decide how much to trust it.
    /// </remarks>
    public static readonly int StaleAfterDays = 90;

    public bool NeverConfirmed => LastWorked is null;

    public bool IsStale(DateOnly today) =>
        LastWorked is not { } last || today.DayNumber - last.DayNumber > StaleAfterDays;

    /// <summary>One line for the index that goes into a briefing.</summary>
    public string IndexLine(DateOnly today) =>
        $"  - {Slug}: {Title}" +
        (NeverConfirmed ? "  [never confirmed]" : IsStale(today) ? $"  [unconfirmed since {LastWorked}]" : string.Empty);

    public string Render()
    {
        var text = new StringBuilder();
        text.AppendLine($"# {Title}");
        text.AppendLine();
        text.AppendLine("## Command");
        text.AppendLine();
        text.AppendLine("```");
        text.AppendLine(Command);
        text.AppendLine("```");
        text.AppendLine();

        Block(text, "Preconditions", Preconditions);

        text.AppendLine("## Looks like this when it works");
        text.AppendLine();
        text.AppendLine(LooksRight);
        text.AppendLine();

        Block(text, "Goes wrong like this", GoesWrong);

        text.AppendLine("## Last worked");
        text.AppendLine();
        text.AppendLine(LastWorked?.ToString("yyyy-MM-dd") ?? "never confirmed");
        text.AppendLine();
        text.AppendLine("*If you followed this and it was wrong, fix it in this same turn. A stale runbook");
        text.AppendLine("costs more than no runbook: without one you investigate, with a wrong one you insist.*");
        text.AppendLine();

        return text.ToString();
    }

    public static Runbook Parse(string slug, string markdown)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var title = slug;
        var current = string.Empty;

        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                title = line[2..].Trim();
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                current = line[3..].Trim();
                sections[current] = [];
                continue;
            }

            if (current.Length > 0)
            {
                sections[current].Add(line);
            }
        }

        var command = Lines(sections, "Command")
            .Where(l => !l.StartsWith("```", StringComparison.Ordinal))
            .ToArray();

        var lastWorked = Lines(sections, "Last worked").FirstOrDefault();

        return new Runbook(
            slug,
            title,
            string.Join(Environment.NewLine, command).Trim(),
            Bullets(sections, "Preconditions"),
            string.Join(Environment.NewLine, Lines(sections, "Looks like this when it works")).Trim(),
            Bullets(sections, "Goes wrong like this"),
            DateOnly.TryParse(lastWorked, out var parsed) ? parsed : null);
    }

    private static void Block(StringBuilder text, string heading, IReadOnlyList<string> items)
    {
        text.AppendLine($"## {heading}");
        text.AppendLine();

        foreach (var item in items.Count > 0 ? items : ["nothing recorded yet"])
        {
            text.AppendLine($"- {item}");
        }

        text.AppendLine();
    }

    private static List<string> Lines(Dictionary<string, List<string>> sections, string heading) =>
        sections.TryGetValue(heading, out var body)
            ? [.. body.Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('*'))]
            : [];

    private static IReadOnlyList<string> Bullets(Dictionary<string, List<string>> sections, string heading) =>
        [.. Lines(sections, heading)
            .Where(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            .Select(l => l.TrimStart()[2..].Trim())
            .Where(l => !l.Equals("nothing recorded yet", StringComparison.OrdinalIgnoreCase))];
}
