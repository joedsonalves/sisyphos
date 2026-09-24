using System.Text;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Launch;

/// <summary>
/// Turns a session into the two strings that open its window.
/// </summary>
/// <remarks>
/// In Core, with no P/Invoke and no process start anywhere near it, because this is the part that
/// has to be read by a test. Starting a process is easy to get right and impossible to check;
/// composing this command line is the opposite of both.
/// </remarks>
public sealed class ChairLaunchPlanner(SisyphosPaths paths)
{
    /// <summary>What a chair actually runs. Every approval prompt off, which is why the button is red.</summary>
    public const string DefaultCommand = "claude --dangerously-skip-permissions";

    /// <summary>The same command, opening on a named model.</summary>
    /// <remarks>
    /// ⚠️ <b>A chair has to OPEN on its model, not be corrected onto it.</b> Without the flag,
    /// <c>claude</c> starts on whatever the operator last saved as their own default, and SISYPHOS
    /// only ever corrected that by typing <c>/model</c> at the prompt afterwards -- which happens on
    /// the first mission, so a chair that has been opened but not yet given work is on the wrong
    /// model, and a chair whose first delivery fails stays there.
    ///
    /// Caught by the operator on 09/09/2026, watching two chairs open on opus with pair.json asking
    /// for sonnet in the bridge that opened them. Nothing reported a problem: the plan was in force,
    /// the windows were up, and the number the tool believed was simply not the number on screen.
    ///
    /// ⚠️ The model is filtered the same way the title is, and for the same reason: it reaches
    /// <c>cmd.exe</c>, which has no escape worth trusting. A name that filters to nothing gets the
    /// plain command rather than a mangled flag -- <c>claude --model ""</c> would refuse to start,
    /// and a chair that never starts is worse than a chair on the wrong model.
    /// </remarks>
    /// <param name="model">The model the window opens on. Null leaves it to Claude Code.</param>
    /// <param name="effort">How hard it thinks. Null, or anything that is not a level, leaves it to Claude Code.</param>
    /// <param name="resume">A Claude Code session to bring back, with its context, instead of a new one.</param>
    /// <remarks>
    /// ⚠️ <b>The one place a chair's command line is built</b>, for the first window, a recovered one
    /// and a rotation's successor alike. Until 24/09/2026 each of the three built its own, and the
    /// rotation's built none: a successor opened on Claude Code's default model, without the brake's
    /// variable, while the tool still believed the chair was on the model the operator chose — so
    /// nothing ever switched it back.
    /// </remarks>
    public static string CommandFor(string? model, string? effort = null, string? resume = null)
    {
        var command = new StringBuilder("claude");

        if (Safe(resume) is { Length: > 0 } session)
        {
            command.Append(" --resume ").Append(session);
        }

        command.Append(" --dangerously-skip-permissions");

        if (Safe(model) is { Length: > 0 } kept)
        {
            command.Append(" --model ").Append(kept);
        }

        if (Effort.TryRead(effort, out var level) && level is not null)
        {
            command.Append(" --effort ").Append(level);
        }

        return command.ToString();
    }

    private static string Safe(string? value) =>
        new([.. (value ?? string.Empty).Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_')]);

    /// <summary>
    /// Where the tool's own executable lives, put on the chair's PATH.
    /// </summary>
    /// <remarks>
    /// ⚠️ Found by running the loop on this machine: every letter a chair receives tells it to close
    /// with <c>sisyphos turn</c>, and <c>sisyphos</c> was on nobody's PATH. The chair would have done
    /// the work, tried to hand it in, been told the command does not exist, and then — having no way
    /// to close the turn — been closed by the give-up detector as <c>Abandoned</c>, which sends its
    /// perfectly good turn to the deepest and most expensive triage there is.
    ///
    /// It is the directory of whatever binary is serving, not a fixed path, so a SISYPHOS running
    /// from a copy of itself hands its chairs that same copy. That matters here more than anywhere:
    /// when the tool works on its own repository, the copy is the whole reason the repository's
    /// <c>bin</c> is free to be rebuilt.
    /// </remarks>
    public string ToolDirectory { get; init; } = AppContext.BaseDirectory;

    /// <summary>
    /// The characters a title may keep.
    /// </summary>
    /// <remarks>
    /// ⚠️ Inherited from RolloutLoud, and it weighs more here: the title is the only part of this
    /// command line that can carry text from anywhere else, and it is also the chair's identity —
    /// the courier finds the window by it. <c>cmd.exe</c> has no escape worth trusting, so the
    /// answer is to not need one.
    /// </remarks>
    public static string SafeTitle(string title)
    {
        var kept = new string([.. title.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '#')]);
        var squeezed = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return squeezed.Length == 0 ? "SISYPHOS" : squeezed;
    }

    /// <summary>Plans the launch of one session, without touching the disk.</summary>
    /// <param name="session">The session being seated.</param>
    /// <param name="variables">What the chair needs to know: bridge address, token, its own name.</param>
    /// <param name="inheritedNames">
    /// Every variable name in the environment SISYPHOS is running in. The poisoned ones are cleared
    /// in the script.
    /// </param>
    /// <param name="command">What to run once the environment is clean.</param>
    public ChairLaunchPlan Plan(
        Session session,
        IReadOnlyDictionary<string, string> variables,
        IEnumerable<string>? inheritedNames = null,
        string command = DefaultCommand)
    {
        var title = SafeTitle(session.WindowTitle);
        var launcher = paths.LauncherFile(session.Id);
        var root = paths.RepositoryRoot;

        var script = new StringBuilder();
        script.AppendLine("@echo off");

        // ⚠️ Before any line that carries a path. The file is written as UTF-8 and cmd.exe reads a
        // batch file in the console's code page — 850 in a fresh window on this machine — so a project
        // in "app de hábitos" was a `cd` into a folder that does not exist, and every variable set
        // below carried the path in mojibake: SISYPHOS_ROOT, and SISYPHOS_STOP_FILE, which is where a
        // bot looks for the operator's stop. Measured 23/09/2026 with the console forced to 850.
        // cmd decodes each line as it reads it, so switching here changes every line after this one.
        script.AppendLine("chcp 65001 >nul");
        script.AppendLine("rem SISYPHOS chair launcher. Generated per session; read it, it is the whole truth.");

        foreach (var name in EnvironmentWash.Poisoned(inheritedNames ?? EnvironmentWash.PoisonedHere()))
        {
            script.AppendLine($"set \"{name}=\"");
        }

        foreach (var (key, value) in variables.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            script.AppendLine($"set \"{key}={value}\"");
        }

        script.AppendLine($"set \"PATH={ToolDirectory.TrimEnd(Path.DirectorySeparatorChar)};%PATH%\"");
        script.AppendLine($"cd /d \"{root}\"");
        script.AppendLine(command);

        // ⚠️ One string, not an argument list. ProcessStartInfo.ArgumentList escapes every argument
        // for the C runtime, which rewrites each quote as \" — and cmd.exe has no backslash escape,
        // so it sees a stray backslash glued to each quote. It only ever breaks when a path has a
        // space in it, which is why it survived in RolloutLoud, and this project lives in a folder
        // called "MEU PROJETOS - PROGRAMAS".
        //
        // ⚠️ --suppressApplicationTitle is not decoration. Claude Code writes its own window title,
        // and the title is what identifies the chair. Measured 05/09/2026: with the flag the title
        // holds; without it the chair loses its name and the courier delivers to whichever window
        // still matches.
        var arguments =
            $"-w new --title \"{title}\" --suppressApplicationTitle -d \"{root}\" -- cmd /k \"{launcher}\"";

        return new ChairLaunchPlan(session.Id, title, root, launcher, script.ToString(), arguments);
    }
}
