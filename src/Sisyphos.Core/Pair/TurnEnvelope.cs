namespace Sisyphos.Core.Pair;

/// <summary>Who ended the turn: the agent, or the tool giving up on waiting for it.</summary>
public enum TurnClosedBy
{
    /// <summary>The session ran <c>sisyphos turn</c>. The only well-behaved way out.</summary>
    Agent,

    /// <summary>
    /// The session stopped, went idle, or wrote a surrender phrase without closing its turn, and
    /// the detector closed it instead. Always reaches the supervisor labelled.
    /// </summary>
    GiveUpDetector,
}

/// <summary>
/// What a session says about the turn it just finished. Six fields, and no more.
/// </summary>
/// <remarks>
/// The turn closes on a command rather than on prose, which is a deliberate correction to
/// RolloutLoud — there the watchdog had to guess from the text whether the agent had finished,
/// given up, or was thinking.
///
/// ⚠️ Everything in here is an agent's claim, never a measurement. <see cref="Claims"/> in
/// particular is what the machine gate is run against, and the pair of them disagreeing is the
/// most expensive event this product has. Nothing in this type may ever be presented as fact.
/// </remarks>
/// <param name="Did">What actually changed.</param>
/// <param name="Why">The reasoning behind it.</param>
/// <param name="Files">Files the session says it touched.</param>
/// <param name="Claims">What it believes now works.</param>
/// <param name="Unsure">What it could not settle. The most important field of the six.</param>
/// <param name="Next">What it would do next, or none.</param>
public sealed record TurnEnvelope(
    string Did,
    string Why,
    IReadOnlyList<string> Files,
    string Claims,
    string Unsure,
    string Next)
{
    public TurnClosedBy ClosedBy { get; init; } = TurnClosedBy.Agent;

    /// <summary>
    /// The raw window text the detector salvaged, when nobody closed the turn properly.
    /// </summary>
    /// <remarks>
    /// Kept verbatim and never parsed into the six fields. Text that was going to be an envelope
    /// and text that was scraped off a window are different kinds of evidence, and flattening one
    /// into the other would hand the supervisor a tidy envelope for a turn that produced none.
    /// </remarks>
    public string RawText { get; init; } = string.Empty;

    public bool IsAbandoned => ClosedBy == TurnClosedBy.GiveUpDetector;

    /// <summary>
    /// True when the session settled everything it touched — which is rare, and is why it is
    /// surfaced.
    /// </summary>
    /// <remarks>
    /// A worker that never fills <c>--unsure</c> is either not thinking or not telling, and both
    /// readings cost it in the next cycle. This flag is what puts that in front of the supervisor
    /// instead of leaving it to be noticed.
    /// </remarks>
    public bool LeftNothingUnsure =>
        string.IsNullOrWhiteSpace(Unsure) ||
        Unsure.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds an envelope from the six command-line strings.</summary>
    public static TurnEnvelope From(
        string? did,
        string? why,
        string? files,
        string? claims,
        string? unsure,
        string? next) =>
        new(
            did?.Trim() ?? string.Empty,
            why?.Trim() ?? string.Empty,
            SplitFiles(files),
            claims?.Trim() ?? string.Empty,
            unsure?.Trim() ?? string.Empty,
            next?.Trim() ?? string.Empty);

    /// <summary>The envelope for a turn nobody closed. Never accepted; always triaged.</summary>
    public static TurnEnvelope Abandoned(string? rawText) =>
        new(string.Empty, string.Empty, [], string.Empty, string.Empty, string.Empty)
        {
            ClosedBy = TurnClosedBy.GiveUpDetector,
            RawText = rawText?.Trim() ?? string.Empty,
        };

    /// <summary>
    /// Splits the comma-separated <c>--files</c> list.
    /// </summary>
    /// <remarks>
    /// Blank entries are dropped rather than kept as empty strings: a trailing comma is the most
    /// ordinary typo there is, and an empty path reaching the sensitive-file check would be a
    /// path that matches nothing while looking like it was checked.
    /// </remarks>
    private static IReadOnlyList<string> SplitFiles(string? files) =>
        string.IsNullOrWhiteSpace(files)
            ? []
            : [.. files
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
}
