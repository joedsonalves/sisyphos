using System.Globalization;

namespace Sisyphos.Core.Localization;

/// <summary>
/// What language this machine's owner reads, worked out without trusting one source.
/// </summary>
/// <remarks>
/// ⚠️ <b>Not <c>CultureInfo.CurrentUICulture</c> alone, and that is the inherited trap.</b> With
/// <c>InvariantGlobalization=true</c> — which RolloutLoud ships and this project deliberately does
/// not — that property becomes the invariant culture, <c>TwoLetterISOLanguageName</c> reads "iv",
/// no language table matches, and the window comes out in English on every machine on earth.
///
/// The part that made it survive: <b>every localization test passed</b>, because a test calls the
/// initialiser with an explicit tag. The only path nobody exercises is the one that runs at
/// startup, and it is the only path a user ever takes.
///
/// So the reading is checked, and an invariant answer is treated as no answer rather than as
/// English.
/// </remarks>
public static class MachineLanguage
{
    /// <summary>The languages the interface exists in.</summary>
    public static IReadOnlyList<string> Supported { get; } = ["en", "pt"];

    public const string Fallback = "en";

    /// <summary>The two-letter tag to start in, from the machine rather than from a setting.</summary>
    /// <param name="uiCulture">Overridable so a test can exercise the startup path itself.</param>
    public static string Detect(CultureInfo? uiCulture = null)
    {
        var culture = uiCulture ?? CultureInfo.CurrentUICulture;

        // ⚠️ The invariant culture is not a language. Reading it as one is how the window ends up
        // in English on a Portuguese machine, silently, with every test green.
        if (culture.Equals(CultureInfo.InvariantCulture) ||
            string.IsNullOrWhiteSpace(culture.TwoLetterISOLanguageName) ||
            culture.TwoLetterISOLanguageName is "iv")
        {
            return FromEnvironment() ?? Fallback;
        }

        return Normalise(culture.TwoLetterISOLanguageName);
    }

    /// <summary>A last resort when the culture is unreadable: what the shell says.</summary>
    /// <remarks>
    /// It is the same question asked of a different source. On a machine where globalization has
    /// been switched off, the environment still knows, and a second source is what turns a silent
    /// wrong answer into a right one.
    /// </remarks>
    private static string? FromEnvironment()
    {
        foreach (var name in (string[])["LANG", "LC_ALL", "LANGUAGE"])
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: >= 2 } value)
            {
                return Normalise(value[..2]);
            }
        }

        return null;
    }

    /// <summary>Maps a tag onto a language the interface actually has.</summary>
    public static string Normalise(string tag)
    {
        var two = (tag.Length >= 2 ? tag[..2] : tag).ToLowerInvariant();
        return Supported.Contains(two) ? two : Fallback;
    }
}
