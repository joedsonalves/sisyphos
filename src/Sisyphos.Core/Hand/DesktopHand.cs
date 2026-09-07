using System.Text.Json;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Hand;

/// <summary>How the hand found what it clicked. In order of precision, never of permission.</summary>
public enum HowItFound
{
    /// <summary>By the control's own name inside the named window. Survives everything.</summary>
    ByName,

    /// <summary>By a point measured from the named window's corner. Last resort.</summary>
    RelativeToTheWindow,

    /// <summary>It did not.</summary>
    NotFound,
}

/// <param name="WindowTitle">The window to act in. Never the whole desktop.</param>
/// <param name="ElementName">The control's text, when going by name.</param>
/// <param name="RelativeX">Offset from the window's left edge, when going by point.</param>
/// <param name="RelativeY">Offset from the window's top edge.</param>
public sealed record HandTarget(string WindowTitle, string? ElementName, int? RelativeX = null, int? RelativeY = null);

/// <param name="Clicked">Whether anything was clicked.</param>
/// <param name="How">How it was found.</param>
/// <param name="Says">What happened, for the log and for the agent that asked.</param>
/// <param name="Before">Screenshot taken before, or empty.</param>
/// <param name="After">Screenshot taken after.</param>
public sealed record HandResult(bool Clicked, HowItFound How, string Says, string Before = "", string After = "")
{
    public static HandResult Refused(string says) => new(false, HowItFound.NotFound, says);
}

/// <summary>The hand, as Core sees it. Everything below this needs a desktop.</summary>
public interface IDesktopHand
{
    /// <summary>Clicks inside the named window, by the most precise route that works.</summary>
    HandResult Click(HandTarget target, string capturesDirectory);

    /// <summary>Every visible control name inside the named window, for an agent that is guessing.</summary>
    IReadOnlyList<string> WhatIsInThere(string windowTitle);
}

/// <summary>
/// The record of everything the hand did, and the rule about what it may aim at.
/// </summary>
/// <remarks>
/// ⚠️ <b>Screenshots before and after, always, and they are not for the operator.</b> They are for
/// the agent: a click that did not do what it thought is indistinguishable from one that did, if
/// nobody looked. The pair works at night with nobody looking, so the looking has to be something
/// the tool did.
///
/// ⚠️ <b>There is no absolute screen coordinate anywhere in this design.</b> Not discouraged — not
/// expressible. A point on the screen is a point on whatever happens to be there, and "whatever
/// happens to be there" at 3am is a window the operator left open. Every target names a window
/// first.
/// </remarks>
public sealed class HandLog(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string Directory => Path.Combine(paths.StateRoot, "hand");

    private string File => Path.Combine(Directory, "hand.json");

    /// <param name="When">When it happened.</param>
    /// <param name="Window">The window it acted in.</param>
    /// <param name="Element">What it aimed at.</param>
    /// <param name="How">How it found it.</param>
    /// <param name="Clicked">Whether it clicked.</param>
    /// <param name="Says">What happened.</param>
    /// <param name="Before">Screenshot before.</param>
    /// <param name="After">Screenshot after.</param>
    public sealed record Entry(
        string When,
        string Window,
        string? Element,
        string How,
        bool Clicked,
        string Says,
        string Before,
        string After);

    /// <summary>
    /// Decides whether the hand may act, and records what happened either way.
    /// </summary>
    /// <remarks>
    /// The refusal is recorded too. An agent that asked to click something on the never-list and got
    /// silence would try a different route to the same click; an agent that gets a written refusal
    /// with the reason writes it into its envelope instead, which is where the operator will see it.
    /// </remarks>
    public HandResult Act(IDesktopHand hand, HandTarget target)
    {
        var refusal = NeverClick.Check(target.WindowTitle, target.ElementName);

        if (refusal.Refused)
        {
            var refused = HandResult.Refused(refusal.Because);
            Record(target, refused);
            return refused;
        }

        System.IO.Directory.CreateDirectory(Directory);
        var result = hand.Click(target, Directory);
        Record(target, result);
        return result;
    }

    public IReadOnlyList<Entry> All()
    {
        if (!System.IO.File.Exists(File))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<Entry>>(System.IO.File.ReadAllText(File), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Record(HandTarget target, HandResult result)
    {
        var entries = All().ToList();
        entries.Add(new Entry(
            _clock.GetUtcNow().ToString("O"),
            target.WindowTitle,
            target.ElementName,
            result.How.ToString(),
            result.Clicked,
            result.Says,
            result.Before,
            result.After));

        System.IO.Directory.CreateDirectory(Directory);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(entries.TakeLast(500), Json));
    }
}
