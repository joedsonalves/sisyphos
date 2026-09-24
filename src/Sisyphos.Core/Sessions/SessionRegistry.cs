using System.Text;
using System.Text.Json;

using Sisyphos.Core.Machine;

namespace Sisyphos.Core.Sessions;

/// <summary>
/// Every project a pair was started on, on this machine: the list the operator picks from.
/// </summary>
/// <remarks>
/// ⚠️ <b>A session is a folder with SISYPHOS state in it, not a line in this file.</b> The file
/// remembers where to look, and what is shown is only what is still there — so a project whose
/// <c>.sisyphos</c> was deleted, by the window or by hand, leaves the list without anybody having to
/// keep the two in step.
///
/// ⚠️ <b>It also looks where the machine already knew to look.</b> The pairs on this machine were
/// started before this file existed — EMBERWAKE ran for a night on 09/09/2026 — and a list that showed
/// only what had registered itself would open empty, on the one morning the operator came to decide
/// what to do with the pair that was left. Live state is adopted on load; the lesson RolloutLoud paid
/// for four times. The projects in the machine's own index are read for the same reason.
///
/// It lives in <c>%LOCALAPPDATA%\Sisyphos</c>, beside the machine's knowledge and outside every
/// repository, because which projects this computer has worked on is a fact about the computer.
/// </remarks>
public sealed class SessionRegistry
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _folder;
    private readonly MachineKnowledge? _machine;

    /// <param name="folder">Where the list is kept. Tests pass their own; nothing else should.</param>
    /// <param name="machine">The machine's index of projects. By default the real one, but only when the folder is too.</param>
    public SessionRegistry(string? folder = null, MachineKnowledge? machine = null)
    {
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Sisyphos");

        _machine = machine ?? (folder is null ? new MachineKnowledge() : null);
    }

    public string File => Path.Combine(_folder, "sessions.json");

    /// <summary>Where the operator's window leaves an order for <c>sisyphos start --text-file</c>.</summary>
    /// <remarks>
    /// Its own folder, so the command line can tell a file the window wrote — consumed once read —
    /// from a file the operator pointed it at, which is never touched.
    /// </remarks>
    public static string Inbox() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Sisyphos",
        "inbox");

    /// <summary>Every folder that still holds a session, by name.</summary>
    public IReadOnlyList<string> Roots() =>
        [.. Remembered()
            .Concat(_machine?.Projects().Select(p => p.Root) ?? [])
            .Select(Full)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(root => Directory.Exists(Path.Combine(root, ".sisyphos")))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Adds a project to the list. Safe to call on every start.</summary>
    public void Remember(string root)
    {
        if (Full(root) is not { } full)
        {
            return;
        }

        var kept = Remembered().Where(r => !string.Equals(Full(r), full, StringComparison.OrdinalIgnoreCase)).ToList();
        kept.Add(full);
        Save(kept);
    }

    /// <summary>Takes a project off the list. Its folder is not touched.</summary>
    public void Forget(string root)
    {
        var full = Full(root);
        Save([.. Remembered().Where(r => !string.Equals(Full(r), full, StringComparison.OrdinalIgnoreCase))]);
    }

    private List<string> Remembered()
    {
        if (!System.IO.File.Exists(File))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(System.IO.File.ReadAllText(File)) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // A list that does not read is an empty list, not a broken window: the folders are
            // still where they were, and the next start writes it again.
            return [];
        }
    }

    private void Save(List<string> roots)
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(roots, Json), new UTF8Encoding(false));
    }

    private static string? Full(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
