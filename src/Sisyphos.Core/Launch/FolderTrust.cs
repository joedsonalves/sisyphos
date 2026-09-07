using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sisyphos.Core.Launch;

/// <summary>Whether Claude Code will open in a folder without stopping to ask.</summary>
public enum TrustState
{
    /// <summary>The session starts working. This is the only state a chair can be opened in.</summary>
    Trusted,

    /// <summary>The session will open on a modal picker and wait for a person.</summary>
    NotTrusted,

    /// <summary>The config could not be read, so nothing can be said either way.</summary>
    Unknown,
}

/// <param name="State">What was found.</param>
/// <param name="Says">What to tell the operator.</param>
/// <param name="Key">The exact key looked up, so a miss can be seen rather than guessed at.</param>
/// <param name="ConfigFile">Where it was looked up.</param>
public sealed record TrustCheck(TrustState State, string Says, string Key, string ConfigFile)
{
    public bool Trusted => State is TrustState.Trusted;
}

/// <summary>
/// Whether Claude Code trusts the folder a chair is about to open in.
/// </summary>
/// <remarks>
/// ⚠️ <b>Measured 07/09/2026, on the first chair opened in a folder Claude Code had never seen.</b>
/// The window opened, and instead of a session there was a modal picker:
///
/// <code>
///   Quick safety check: Is this a project you created or one you trust?
///   > No, exit
///     Yes, I trust this folder
/// </code>
///
/// This is the worst shape a failure can have here, and it is worth being precise about why. The
/// window appears, so the launcher reports success. The title is right, so the courier finds it.
/// The briefing is pasted — into a two-item picker, where the text is discarded and the newlines
/// press Enter on whatever is highlighted. <b>The highlighted item is "No, exit".</b> So the chair
/// closes itself, having been handed a mission it never read, and the loop goes quiet with every
/// reading saying it started fine.
///
/// It costs nothing on the tool's own repository, which was accepted by hand long ago, and it
/// happens on <i>every</i> new project the operator points SISYPHOS at — which is to say, on
/// exactly the first night of exactly the work this product exists to do.
///
/// ⚠️ <b>Trust is never granted as a side effect of opening a chair.</b> It is a security question
/// Claude Code asks the operator, and answering it quietly on their behalf because it was in the
/// way is the same move as an agent editing its own charter. The launch refuses and says what to
/// run; <c>Grant</c> exists, is a separate act, and writes down who asked for it and why.
/// </remarks>
public sealed class FolderTrust(string? home = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The operator's Claude Code config. Not ours: we read one key and write one key.</summary>
    public string ConfigFile => Path.Combine(_home, ".claude.json");

    /// <summary>Where a grant is written down, in this project, for the operator to read back.</summary>
    public static string AuditFile(string root) => Path.Combine(root, ".sisyphos", "trust.log");

    /// <summary>
    /// The key Claude Code files a project under.
    /// </summary>
    /// <remarks>
    /// ⚠️ Forward slashes, no trailing separator — checked against all 32 entries in the operator's
    /// own config on 07/09/2026, where every one was in that shape. A key written with backslashes
    /// lands beside the real entry instead of on it, and the failure is silent in the direction
    /// that hurts: the config says trusted, the picker still appears.
    /// </remarks>
    public static string KeyFor(string root)
    {
        var full = Path.GetFullPath(root).Replace('\\', '/');

        // A drive root keeps its slash ("C:/"); everything else loses it.
        return full.Length > 3 ? full.TrimEnd('/') : full;
    }

    public TrustCheck Check(string root)
    {
        var key = KeyFor(root);

        if (!File.Exists(ConfigFile))
        {
            return new TrustCheck(
                TrustState.Unknown,
                $"There is no {ConfigFile}, so whether Claude Code trusts this folder cannot be read. " +
                "It is written the first time Claude Code runs as this user.",
                key,
                ConfigFile);
        }

        try
        {
            var trusted = JsonNode.Parse(File.ReadAllText(ConfigFile))
                ?["projects"]?[key]?["hasTrustDialogAccepted"]?.GetValue<bool>() ?? false;

            return trusted
                ? new TrustCheck(TrustState.Trusted, "Claude Code opens straight into this folder.", key, ConfigFile)
                : new TrustCheck(
                    TrustState.NotTrusted,
                    "Claude Code has not been told it trusts this folder, so a chair opened here stops on " +
                    "\"Is this a project you trust?\" with \"No, exit\" highlighted — and the briefing pasted " +
                    "into that picker presses it. The operator answers this once, either in a Claude Code " +
                    "window opened here by hand, or with: sisyphos trust --grant",
                    key,
                    ConfigFile);
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException)
        {
            return new TrustCheck(
                TrustState.Unknown,
                $"{ConfigFile} could not be read ({e.Message}), so trust is unknown and no chair is opened on a guess.",
                key,
                ConfigFile);
        }
    }

    /// <summary>
    /// Records that the operator trusts this folder, as the operator.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The whole config is loaded and written back, not appended to.</b> That file is the
    /// operator's own — 32 projects, MCP servers, allowed tools, session history — and every
    /// Claude Code session on this machine reads it. A partial write breaks all of them, so it goes
    /// out to a temporary file and is moved over the original in one step, with a copy kept beside
    /// it the first time.
    ///
    /// ⚠️ <b>A Claude Code session running right now can overwrite this.</b> It holds its own idea
    /// of the file and saves it whole on its own schedule, so a grant made while sessions are open
    /// can be undone by one of them. Granting <i>before</i> the chairs open is therefore not a
    /// preference — it is the only ordering that survives, and part of why this refuses at launch
    /// rather than repairing at launch.
    /// </remarks>
    public TrustCheck Grant(string root, string who, string because)
    {
        if (string.IsNullOrWhiteSpace(because))
        {
            throw new ArgumentException(
                "A grant with no reason is a record nobody can audit later. Say why this folder is trusted.",
                nameof(because));
        }

        var key = KeyFor(root);
        var config = File.Exists(ConfigFile)
            ? JsonNode.Parse(File.ReadAllText(ConfigFile))?.AsObject() ?? []
            : [];

        if (config["projects"] is not JsonObject projects)
        {
            projects = [];
            config["projects"] = projects;
        }

        if (projects[key] is not JsonObject project)
        {
            project = [];
            projects[key] = project;
        }

        project["hasTrustDialogAccepted"] = true;

        Save(config);
        Record(root, key, who, because);

        return Check(root);
    }

    private void Save(JsonObject config)
    {
        var backup = ConfigFile + ".before-sisyphos";
        if (File.Exists(ConfigFile) && !File.Exists(backup))
        {
            File.Copy(ConfigFile, backup);
        }

        var staged = ConfigFile + ".sisyphos-tmp";
        File.WriteAllText(staged, config.ToJsonString(Json));
        File.Move(staged, ConfigFile, overwrite: true);
    }

    private static void Record(string root, string key, string who, string because)
    {
        var file = AuditFile(root);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(
            file,
            $"{DateTimeOffset.UtcNow:u}  GRANTED  {key}  asked for by {who}: {because.Trim()}{Environment.NewLine}");
    }
}
