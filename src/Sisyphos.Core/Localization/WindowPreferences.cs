using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sisyphos.Core.Localization;

/// <summary>How the operator's window looks.</summary>
public enum WindowTheme
{
    /// <summary>The dark window SISYPHOS always had.</summary>
    Dark,

    /// <summary>Light, for a bright room or a light desktop.</summary>
    Light,

    /// <summary>Whatever Windows is set to, following it when it changes.</summary>
    System,
}

/// <param name="Theme">Dark, light, or as Windows is.</param>
/// <param name="Language">The operator's pick, or null to follow the machine's language.</param>
public sealed record WindowPreferences(WindowTheme Theme, string? Language)
{
    /// <summary>Nothing chosen yet: the dark window, in the machine's language — what it always was.</summary>
    public static WindowPreferences Default { get; } = new(WindowTheme.Dark, null);
}

/// <summary>
/// Where the window remembers the operator's theme and language: <c>%LOCALAPPDATA%\Sisyphos\window.json</c>.
/// </summary>
/// <remarks>
/// ⚠️ <b>Anything it cannot read is the default, never an error.</b> These are how the window looks,
/// not what the pair does; a window that refused to open over a mangled preference would be the most
/// expensive way to lose a colour. The opposite of <c>pair.json</c> on purpose, where a typo has to be
/// loud because it changes what the night costs.
///
/// Per machine, beside the session list, because it is how this operator likes this screen — not a
/// fact about any project.
/// </remarks>
public sealed class WindowPreferencesStore(string? folder = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _folder = folder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Sisyphos");

    public string File => Path.Combine(_folder, "window.json");

    public WindowPreferences Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return WindowPreferences.Default;
        }

        try
        {
            return JsonSerializer.Deserialize<WindowPreferences>(System.IO.File.ReadAllText(File), Json) ?? WindowPreferences.Default;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return WindowPreferences.Default;
        }
    }

    public void Write(WindowPreferences preferences)
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(preferences, Json), new UTF8Encoding(false));
    }
}
