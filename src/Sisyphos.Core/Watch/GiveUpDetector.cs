using System.Text.RegularExpressions;

namespace Sisyphos.Core.Watch;

public enum GiveUpConfidence
{
    None,

    /// <summary>Reported a failure. On its own this is a fact, not a surrender.</summary>
    Reported,

    /// <summary>Handed the decision back to a human. This is the moment the loop dies.</summary>
    HandedBack,
}

public sealed record GiveUpSignal(GiveUpConfidence Confidence, string Phrase, string Excerpt)
{
    public static GiveUpSignal None { get; } = new(GiveUpConfidence.None, string.Empty, string.Empty);

    /// <summary>True when SISYPHOS should close the turn itself, marked abandoned.</summary>
    public bool ClosesTheTurn => Confidence is GiveUpConfidence.HandedBack;
}

/// <summary>
/// Spots the sentence where a session decides it is finished and waits for a human.
/// </summary>
/// <remarks>
/// Inherited from RolloutLoud, where it was the highest-value signal in the product and the
/// easiest to get wrong. The two tiers are the whole design:
///
/// <b>"I was unable to resolve DNS for this host" is a fact.</b> A session reporting it is working,
/// not quitting, and acting on that would interrupt a turn that is going fine — the failure where
/// the watchdog turns the tool into noise. A failure report alone is <see cref="GiveUpConfidence.Reported"/>
/// and changes nothing.
///
/// <b>"Let me know if you'd like me to try another approach" is a surrender.</b> It hands the next
/// decision to somebody who is asleep, which is the exact sentence this product exists to refuse.
///
/// The distinction is grammatical rather than semantic: the strong list is made entirely of
/// constructions that address a person and ask them to choose. Narrow enough to almost never fire
/// on a status report.
///
/// ⚠️ What differs here from the ancestor: this does not restart anything. It <b>closes the turn</b>
/// with an abandoned envelope and the raw text attached, and the supervisor gets it labelled. A
/// session that handed the decision back has not failed — it has stopped, and stopping is what the
/// supervisor is for. Restarting it would throw away the one turn that most needs judging.
/// </remarks>
public static class GiveUpDetector
{
    /// <summary>How much of the tail counts as "the closing statement".</summary>
    private const int TailLength = 700;

    private static readonly string[] HandsBack =
    [
        @"let me know if you",
        @"let me know whether",
        @"would you like me to",
        @"do you want me to",
        @"shall i (try|continue|proceed)",
        @"if you'?d like me to",
        @"please (let me know|advise|confirm)",
        @"i can try .{0,40} if you",
        @"how would you like",
        @"waiting for your (input|answer|decision|go)",

        @"me avise se",
        @"me avisa se",
        @"quer que eu",
        @"deseja que eu",
        @"gostaria que eu",
        @"posso tentar .{0,40} se voc",
        @"caso queira que eu",
        @"aguardo (sua |seu )?(retorno|orienta)",

        @"av[ií]same si",
        @"quieres que",
        @"deseas que",
        @"si lo prefieres",
        @"qued[oa] a la espera",
    ];

    private static readonly string[] Reports =
    [
        @"i (was|am) unable to",
        @"i (could not|couldn'?t|cannot|can'?t) (find|resolve|reproduce|reach|connect|access|build|run|get)",
        @"i did not (find|succeed|manage)",
        @"n[ãa]o consegui",
        @"n[ãa]o foi poss[ií]vel",
        @"n[ãa]o encontrei",
        @"no pude",
        @"no encontr[eé]",
    ];

    /// <summary>Reads the closing statement of whatever the window has been saying.</summary>
    /// <remarks>
    /// ⚠️ The tail, not the whole output — and this is the opposite of the quota detector on
    /// purpose. A limit notice can appear anywhere and be buried by later output; a surrender is by
    /// definition the last thing said. Searching the whole transcript for "would you like me to"
    /// would fire on a sentence the session wrote forty minutes ago and then carried on past.
    /// </remarks>
    public static GiveUpSignal Inspect(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return GiveUpSignal.None;
        }

        var tail = output.Length <= TailLength ? output : output[^TailLength..];

        foreach (var pattern in HandsBack)
        {
            if (Regex.Match(tail, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)) is { Success: true } hit)
            {
                return new GiveUpSignal(GiveUpConfidence.HandedBack, hit.Value.Trim(), Excerpt(tail, hit.Index));
            }
        }

        foreach (var pattern in Reports)
        {
            if (Regex.Match(tail, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)) is { Success: true } hit)
            {
                return new GiveUpSignal(GiveUpConfidence.Reported, hit.Value.Trim(), Excerpt(tail, hit.Index));
            }
        }

        return GiveUpSignal.None;
    }

    private static string Excerpt(string text, int around)
    {
        var start = Math.Max(0, around - 80);
        var length = Math.Min(text.Length - start, 200);
        return text.Substring(start, length).ReplaceLineEndings(" ").Trim();
    }
}
