using System.Text.RegularExpressions;

namespace Sisyphos.Core.Hand;

/// <param name="Refused">Whether the hand refuses to touch this.</param>
/// <param name="Because">Which entry matched, in words.</param>
public sealed record NeverClickVerdict(bool Refused, string Because)
{
    public static NeverClickVerdict Fine { get; } = new(false, string.Empty);
}

/// <summary>
/// The short list of things the hand will not click, whatever it is told.
/// </summary>
/// <remarks>
/// ⚠️ <b>This is not a list of dangerous things. It is a list of irreversible things and things
/// that kill the loop.</b> The operator authorised the hand to replace their click — "a dialog only
/// I could accept is a dialog you are authorised to accept" — so a list of everything scary would
/// be a list that contradicts the authorisation, and it would be right to ignore it.
///
/// ⚠️ <b>It is short on purpose, and keeping it short is the design.</b> A long list is the
/// allowlist with a <c>*</c> in it: nobody maintains it, everybody works around it, and it protects
/// nothing. Six entries can be read, argued with, and kept true. Sixty cannot.
///
/// Two kinds are in here and only two:
///
/// <b>Irreversible.</b> Formatting, BitLocker, resetting the PC, deleting an account. No commit
/// restores these and no revert undoes them, which puts them outside everything the operator's
/// "restore it from the pushes" covers.
///
/// <b>Kills the loop.</b> Uninstalling Windows Terminal, restarting now with work open. Not
/// catastrophic — but the pair cannot recover from having its own hands removed, and a tool that
/// can end itself by clicking is one that will, once, at four in the morning.
/// </remarks>
public static class NeverClick
{
    /// <param name="Name">What it is, for the refusal message.</param>
    /// <param name="Shape">What it looks like on a button or in a window title.</param>
    /// <param name="Why">Irreversible, or kills the loop.</param>
    private sealed record Entry(string Name, Regex Shape, string Why);

    private static readonly Entry[] Entries =
    [
        new(
            "formatting a disk",
            new Regex(@"\b(format(ar|ting)?|apagar tudo|erase (this )?(disk|drive)|wipe)\b.*\b(disk|drive|volume|unidade|disco|c:)\b|\bformat\s+[a-z]:", RegexOptions.IgnoreCase),
            "irreversible"),

        new(
            "turning BitLocker off, or decrypting",
            new Regex(@"\bbitlocker\b|\b(descriptografar|decrypt)\b.*\b(drive|unidade|disco)\b", RegexOptions.IgnoreCase),
            "irreversible"),

        new(
            "resetting or reinstalling Windows",
            new Regex(@"\breset this pc\b|\bredefinir (este )?pc\b|\breinstall windows\b|\brestaurar (o )?sistema\b", RegexOptions.IgnoreCase),
            "irreversible"),

        new(
            "deleting an account",
            new Regex(@"\b(delete|remove|excluir|apagar)\b.{0,20}\b(account|conta|user|usu[áa]rio|profile|perfil)\b", RegexOptions.IgnoreCase),
            "irreversible"),

        new(
            "uninstalling the terminal the pair lives in",
            new Regex(@"\b(uninstall|desinstalar|remove)\b.{0,20}\b(windows terminal|terminal)\b", RegexOptions.IgnoreCase),
            "kills the loop"),

        new(
            "restarting the machine now",
            new Regex(@"\brestart now\b|\breiniciar agora\b|\bshut ?down\b|\bdesligar agora\b", RegexOptions.IgnoreCase),
            "kills the loop"),
    ];

    /// <summary>Checks the window title and the element name together.</summary>
    /// <remarks>
    /// ⚠️ Both, and joined. A button that says only "Yes" is harmless; the same button in a window
    /// that says "Reset this PC" is not, and neither string alone would have said so. Checking them
    /// separately is how a hand ends up clicking Yes on the one dialog it must not.
    /// </remarks>
    public static NeverClickVerdict Check(string? windowTitle, string? elementName)
    {
        var text = $"{windowTitle} {elementName}".Trim();

        if (text.Length == 0)
        {
            return NeverClickVerdict.Fine;
        }

        foreach (var entry in Entries)
        {
            if (entry.Shape.IsMatch(text))
            {
                return new NeverClickVerdict(
                    true,
                    $"The hand does not touch {entry.Name} ({entry.Why}). " +
                    $"Matched on: \"{Short(text)}\". If this really has to happen, it happens with the " +
                    "operator's own hand.");
            }
        }

        return NeverClickVerdict.Fine;
    }

    /// <summary>The list, for the operator to read and argue with. Six entries, and that is the point.</summary>
    public static IReadOnlyList<string> Read() =>
        [.. Entries.Select(e => $"{e.Name} — {e.Why}")];

    private static string Short(string text) => text.Length <= 90 ? text : text[..90] + "…";
}
