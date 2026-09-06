namespace Sisyphos.Core.Launch;

/// <summary>
/// What must not be inherited by a session SISYPHOS opens.
/// </summary>
/// <remarks>
/// ⚠️ This is the correction for the worst thing the risk probe found, and the failure is worth
/// stating in full because nothing about it looks like a failure.
///
/// A Claude Code session that inherits <c>CLAUDE_CODE_CHILD_SESSION</c> — measured: eleven
/// <c>CLAUDE*</c> variables come through — understands itself as a nested child and <b>writes no
/// transcript at all</b>. It still answers, still edits files, still looks completely healthy.
/// Only the measurement disappears. And the transcript is where the context window is read, which
/// is what triggers the ceiling, which is what rotates the chair: the whole of §8 stops working,
/// silently, in the most ordinary configuration there is — SISYPHOS started from a Claude Code
/// session.
///
/// So the list is <b>read from the running environment by prefix</b>, never written by hand. A
/// hand-written list goes stale the first time Claude Code adds a variable, and it goes stale in
/// exactly the same silence.
/// </remarks>
public static class EnvironmentWash
{
    /// <summary>Variables carrying the parent session's identity. Prefix, so a new one is covered on sight.</summary>
    public const string Prefix = "CLAUDE";

    /// <summary>The one that is not a <c>CLAUDE*</c> and still marks the caller as an agent.</summary>
    public const string AgentFlag = "AI_AGENT";

    /// <summary>Picks the names that have to be cleared, out of whatever environment is handed in.</summary>
    /// <remarks>
    /// Takes the names rather than reading <see cref="Environment"/> itself, so a test can hand it
    /// an environment that does not exist on the machine running the suite. The caller that reads
    /// the real one is the launcher.
    /// </remarks>
    public static IReadOnlyList<string> Poisoned(IEnumerable<string> names) =>
        [.. names
            .Where(IsPoisoned)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The names to clear, read from the process that is running now.</summary>
    public static IReadOnlyList<string> PoisonedHere() =>
        Poisoned(Environment.GetEnvironmentVariables().Keys.Cast<string>());

    public static bool IsPoisoned(string name) =>
        name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(AgentFlag, StringComparison.OrdinalIgnoreCase);
}
