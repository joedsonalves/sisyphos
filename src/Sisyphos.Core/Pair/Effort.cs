namespace Sisyphos.Core.Pair;

/// <summary>
/// How hard a chair's session thinks: Claude Code's <c>--effort</c>, and <c>/effort</c> inside a session.
/// </summary>
/// <remarks>
/// ⚠️ <b>Validated here, because Claude Code does not refuse a wrong one.</b> Measured 24/09/2026 on
/// Claude Code 2.1.281: <c>claude --effort nonsense</c> starts anyway, prints "Unknown --effort value
/// 'nonsense' — ignoring it and using the default effort", and runs. In a chair's window nobody reads
/// that line, so a typo in the operator's setting would become a pair running on the default all night
/// while the configuration said otherwise. So a level SISYPHOS does not know is refused where it is
/// written, and never reaches the command line.
///
/// A model that does not take effort at all is not a failure: Claude Code drops the parameter, says
/// "Effort not supported" in its status line, and carries on.
/// </remarks>
public static class Effort
{
    /// <summary>The levels Claude Code 2.1.281 accepts, lowest first.</summary>
    public static IReadOnlyList<string> Levels { get; } = ["low", "medium", "high", "xhigh", "max"];

    /// <summary>What <c>/effort</c> is given to go back to Claude Code's own choice.</summary>
    public const string Automatic = "auto";

    /// <summary>Reads a level as written by a person.</summary>
    /// <param name="given">A level, or nothing — which means Claude Code's own default.</param>
    /// <param name="level">The level, lower-cased, or null for the default.</param>
    /// <returns>False when something was written and it is not a level.</returns>
    public static bool TryRead(string? given, out string? level)
    {
        level = null;

        if (string.IsNullOrWhiteSpace(given))
        {
            return true;
        }

        var trimmed = given.Trim().ToLowerInvariant();
        if (trimmed is "default" or Automatic)
        {
            return true;
        }

        if (!Levels.Contains(trimmed))
        {
            return false;
        }

        level = trimmed;
        return true;
    }
}

/// <summary>How hard each chair thinks. Null is Claude Code's own default.</summary>
/// <param name="Supervisor">The supervisor's level, whatever rung it is judging at.</param>
/// <param name="Worker">The worker's level.</param>
public sealed record EffortPlan(string? Supervisor, string? Worker)
{
    /// <summary>Nothing chosen: every chair on Claude Code's default, which is what SISYPHOS always did.</summary>
    public static EffortPlan Default { get; } = new(null, null);

    public string? For(ChairKind chair) => chair is ChairKind.Supervisor ? Supervisor : Worker;
}
