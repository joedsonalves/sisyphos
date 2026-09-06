using System.Text;

namespace Sisyphos.Core.Launch;

/// <summary>
/// Everything needed to open one chair, decided before anything is started.
/// </summary>
/// <remarks>
/// A value rather than a method that launches, because the two strings in it are the part that
/// cannot be checked from outside the process. A quoting bug in <see cref="TerminalArguments"/>
/// does not fail: <c>wt.exe</c> starts fine, and the failure surfaces as a dialog from <c>cmd</c>
/// in a window nobody is reading, or worse as a chair that opens in the wrong directory. The only
/// way to test it is to read the string before Windows sees it.
/// </remarks>
/// <param name="SessionId">The session this opens. Names the launcher file.</param>
/// <param name="Title">The window title, already filtered. This is the chair's identity.</param>
/// <param name="WorkingDirectory">Where the session starts: the project SISYPHOS was pointed at.</param>
/// <param name="LauncherPath">The generated <c>.cmd</c>.</param>
/// <param name="Script">Its full text. The operator can read exactly what was opened.</param>
/// <param name="TerminalArguments">The command line handed to <c>wt.exe</c>.</param>
public sealed record ChairLaunchPlan(
    string SessionId,
    string Title,
    string WorkingDirectory,
    string LauncherPath,
    string Script,
    string TerminalArguments)
{
    /// <summary>Writes the launcher to disk. Nothing is started by this.</summary>
    /// <remarks>
    /// ⚠️ Written as UTF-8 <b>without</b> a BOM and with CRLF. <c>cmd.exe</c> reads a BOM as three
    /// characters of the first command, and the first command here is <c>@echo off</c> — which
    /// then prints itself and everything after it. The BOM rule that applies to PowerShell scripts
    /// is the exact opposite of this one, which is why it is written down at both ends.
    /// </remarks>
    public void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LauncherPath)!);
        File.WriteAllText(LauncherPath, Script.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));
    }

    /// <summary>Deletes the launcher. It carries the bridge token in clear text.</summary>
    public void Erase()
    {
        try
        {
            File.Delete(LauncherPath);
        }
        catch (IOException)
        {
            // A launcher left behind is a token left behind, but failing the shutdown of a chair
            // over it would be worse. The state root is git-ignored and swept at startup.
        }
    }
}
