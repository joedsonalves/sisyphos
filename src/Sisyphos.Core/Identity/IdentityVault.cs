using System.Text;
using System.Text.Json;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Identity;

/// <param name="Site">What it is for, as the operator named it.</param>
/// <param name="Fields">Whatever they attached: a username, a token, an email. Never invented.</param>
/// <param name="Note">Anything they wanted the pair to know about using it.</param>
public sealed record AttachedIdentity(string Site, IReadOnlyDictionary<string, string> Fields, string Note = "");

/// <param name="Granted">Whether the pair gets it.</param>
/// <param name="Because">Why, always, and phrased for an agent that will act on it.</param>
/// <param name="Identity">The details, when granted.</param>
public sealed record IdentityAnswer(bool Granted, string Because, AttachedIdentity? Identity = null)
{
    public static IdentityAnswer No(string because) => new(false, because);
}

/// <summary>
/// What the operator lent the pair, and the record of every time it was handed over.
/// </summary>
/// <remarks>
/// The authorisation is narrow and its edges are the whole design:
///
/// <i>"Se eu anexar credenciais e pedir, usem. Criem conta se eu pedir. Tenho plena ciência de que
/// dado anexado pode vazar, e por isso uso credenciais descartáveis. Sem eu anexar e sem eu pedir,
/// a resposta é não — não inventem e-mail, não criem conta por iniciativa própria."</i>
///
/// ⚠️ <b>Absence is a no, not a gap to fill.</b> The failure this prevents is not a leak — it is an
/// agent that, finding no credential for a site, invents an email address and signs up, because
/// that is the helpful thing to do and nothing said otherwise. There is no method here that creates
/// an identity, only ones that read what the operator attached.
///
/// ⚠️ <b>Every read is written down, before the value is returned.</b> Recorded first on purpose:
/// a log written after the handover is a log that misses exactly the handovers that crashed
/// something, which are the ones worth having.
///
/// ⚠️ <b>The file lives under the git-ignored state root and the values are never rendered into a
/// briefing, an envelope, a dossier or a commit.</b> Clause I5 is the one that, when it fails, has
/// already failed by the time anybody notices — so what leaves this class is the identity itself,
/// to one caller, once, recorded; never a summary that happens to quote it.
/// </remarks>
public sealed class IdentityVault(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string File => Path.Combine(paths.StateRoot, "identity.json");

    private string AuditFile => Path.Combine(paths.StateRoot, "identity-access.log");

    /// <summary>Which sites the operator has attached something for. Names only, never values.</summary>
    /// <remarks>
    /// Safe to show on screen and to put in a briefing: a chair knowing that a credential exists for
    /// "the staging dashboard" is what stops it inventing one, and the name alone leaks nothing.
    /// </remarks>
    public IReadOnlyList<string> Attached() => [.. Read().Keys.OrderBy(k => k, StringComparer.Ordinal)];

    /// <summary>The operator attaches something. Only they call this.</summary>
    public void Attach(AttachedIdentity identity)
    {
        var all = Read();
        all[identity.Site] = identity;

        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(all, Json), new UTF8Encoding(false));
    }

    /// <summary>The operator takes it back. Deleting the file withdraws everything at once.</summary>
    public void Detach(string site)
    {
        var all = Read();
        if (all.Remove(site))
        {
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(all, Json), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// A chair asks for what it needs to sign in somewhere.
    /// </summary>
    /// <remarks>
    /// ⚠️ The refusal says <b>what to do instead</b>, because an agent that gets a bare "no" tries
    /// another route to the same place — and the other routes are inventing an address or creating
    /// an account, which is precisely what the operator ruled out.
    /// </remarks>
    /// <param name="site">What it is asking for.</param>
    /// <param name="chair">Who is asking.</param>
    /// <param name="why">What it is about to do with it. Recorded verbatim.</param>
    public IdentityAnswer Ask(string site, ChairKind chair, string why)
    {
        if (string.IsNullOrWhiteSpace(why))
        {
            return IdentityAnswer.No(
                "Say what you are about to do with it. Every handover is recorded with its reason, " +
                "and a reason nobody wrote is one the operator cannot judge in the morning.");
        }

        var all = Read();

        if (!all.TryGetValue(site, out var identity))
        {
            // Recorded too: an attempt to use something that was never attached is worth seeing.
            Record(site, chair, why, granted: false);

            return IdentityAnswer.No(
                $"The operator has attached nothing for '{site}', and absence is a no. " +
                "Do not invent an email address and do not create an account — that is ruled out " +
                "explicitly. Ask for it with `sisyphos ask`, say what you are doing meanwhile, and " +
                "carry on. " +
                (Attached().Count > 0
                    ? "What is attached: " + string.Join(", ", Attached())
                    : "Nothing is attached at all."));
        }

        // ⚠️ Written before the value is returned. A log written afterwards misses exactly the
        // handovers that crashed something, which are the ones worth having.
        Record(site, chair, why, granted: true);
        return new IdentityAnswer(true, $"Attached by the operator for '{site}'.", identity);
    }

    /// <summary>Every time a chair asked, and whether it got it.</summary>
    public IReadOnlyList<string> Audit() =>
        System.IO.File.Exists(AuditFile) ? System.IO.File.ReadAllLines(AuditFile) : [];

    private void Record(string site, ChairKind chair, string why, bool granted)
    {
        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.AppendAllText(
            AuditFile,
            $"{_clock.GetUtcNow():O}  {(granted ? "GAVE   " : "REFUSED")}  {chair,-11} {site,-24} {why.ReplaceLineEndings(" ")}" +
            Environment.NewLine,
            new UTF8Encoding(false));
    }

    private Dictionary<string, AttachedIdentity> Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return new Dictionary<string, AttachedIdentity>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, AttachedIdentity>>(
                System.IO.File.ReadAllText(File), Json)
                ?? new Dictionary<string, AttachedIdentity>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            // ⚠️ Unreadable reads as nothing attached, which is the safe direction here and the
            // uncomfortable one everywhere else in this codebase: the pair is blocked rather than
            // handed a half-parsed credential. Blocked costs a turn; the other costs the account.
            return new Dictionary<string, AttachedIdentity>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
