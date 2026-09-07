using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Sisyphos.Core.Localization;

/// <summary>
/// The operator's interface, in the language of their machine.
/// </summary>
/// <remarks>
/// Only the operator's interface. Everything the agents read — the charter, the briefing, the
/// envelope, the dossier, the commit — is English always, because it crosses chair handoffs and is
/// re-read by every successor, and a document half in Portuguese is one no successor summarises
/// back.
///
/// ⚠️ <b>The tables are embedded with <c>WithCulture="false"</c> and an explicit
/// <c>LogicalName</c>, and both are load-bearing.</b> <c>Strings.en.json</c> matches MSBuild's
/// <c>name.culture.extension</c> pattern — "en" is a real culture — so by default it is compiled
/// into a <b>satellite assembly</b> rather than into this one. The build succeeds, nothing warns,
/// <c>GetManifestResourceStream</c> returns null at run time, and every label in the window renders
/// as its own key. There is no error anywhere in that chain, which is why it costs a debugging
/// session every time somebody meets it.
///
/// <see cref="EveryTableLoads"/> is the test that fails if either table stops being found.
/// </remarks>
public sealed class Localizer
{
    private readonly Dictionary<string, string> _strings;
    private readonly Dictionary<string, string>? _fallback;

    private Localizer(string language, Dictionary<string, string> strings, Dictionary<string, string>? fallback)
    {
        Language = language;
        _strings = strings;
        _fallback = fallback;
    }

    public string Language { get; }

    /// <summary>Loads the table for a language, with English underneath it.</summary>
    /// <remarks>
    /// The fallback is per key rather than per file, so a translation that is missing one line
    /// shows that line in English instead of showing the whole window in English. A half-translated
    /// interface is a nuisance; a silently untranslated one is a bug nobody reports.
    /// </remarks>
    public static Localizer For(string? language = null)
    {
        var tag = language is null ? MachineLanguage.Detect() : MachineLanguage.Normalise(language);
        var strings = Table(tag) ?? [];
        var fallback = tag == MachineLanguage.Fallback ? null : Table(MachineLanguage.Fallback);

        return new Localizer(tag, strings, fallback);
    }

    /// <summary>The text for a key, or the key itself when nothing has it.</summary>
    /// <remarks>
    /// ⚠️ Returning the key rather than an empty string is deliberate: a missing label shows up as
    /// <c>chair.worker</c> on screen, which somebody reports. An empty one shows up as a blank
    /// space, which nobody does.
    /// </remarks>
    public string this[string key] =>
        _strings.TryGetValue(key, out var text) ? text
        : _fallback?.TryGetValue(key, out var english) == true ? english
        : key;

    /// <summary>The text for a key with <c>{0}</c> style holes filled.</summary>
    public string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, this[key], values);

    /// <summary>Every language the interface exists in, with its own name for itself.</summary>
    /// <remarks>
    /// Each language names itself in its own language — "Português", never "Portuguese" — because
    /// the person looking for it in a selector is reading in that language.
    /// </remarks>
    public static IReadOnlyList<(string Tag, string Name)> Offered() =>
        [.. MachineLanguage.Supported.Select(tag => (tag, For(tag)["language.name"]))];

    /// <summary>Checks that every table can actually be found at run time.</summary>
    /// <remarks>
    /// Exists so a test can call it. The satellite-assembly trap produces a build with no warnings
    /// and a window full of raw keys, and the only way to catch it is to ask, at run time, whether
    /// the stream is there.
    /// </remarks>
    public static IReadOnlyList<string> EveryTableLoads() =>
        [.. MachineLanguage.Supported.Where(tag => Table(tag) is not { Count: > 0 })];

    private static Dictionary<string, string>? Table(string tag)
    {
        var name = $"Sisyphos.Core.Strings.{tag}.json";

        using var stream = typeof(Localizer).GetTypeInfo().Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
