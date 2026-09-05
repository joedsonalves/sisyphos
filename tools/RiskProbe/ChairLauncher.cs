using System.Diagnostics;
using System.Text;

namespace Sisyphos.RiskProbe;

/// <summary>
/// Opens a chair: one Windows Terminal window running one command, identified by its window rather
/// than by its process.
/// </summary>
/// <remarks>
/// This is the seed of the real launcher, and every shape in it is a measurement rather than a
/// preference. The three that cost the most to find:
///
/// <list type="number">
/// <item><b>The window is not the process I start.</b> wt.exe hands off to a WindowsTerminal.exe
/// that is usually already running — the operator's own — and exits with code 0 in under a second.
/// Measured: two chairs opened this way share ONE owning pid. So the chair is the HWND, the handle
/// I keep is the HWND, and closing is WM_CLOSE. Killing by pid would close the operator's windows
/// along with mine.</item>
///
/// <item><b>The environment cannot be set on the launch.</b> Same reason: the shell inherits the
/// terminal process's environment, not mine. So it goes through a generated .cmd, which also
/// retires two layers of quoting over a path with spaces in it — the exact rock RolloutLoud already
/// bled on.</item>
///
/// <item><b>What must NOT be inherited is read at runtime, never listed by hand.</b> A session that
/// inherits CLAUDE_CODE_CHILD_SESSION believes it is a nested child and writes no transcript at
/// all. It still answers and still edits files; only the measurement disappears. A hand-written
/// list would go stale the first time Claude Code adds a variable, and it would go stale
/// silently — reproducing exactly this bug.</item>
/// </list>
/// </remarks>
internal static class ChairLauncher
{
    /// <summary>Environment I must not pass on. Prefix match, so a new variable is covered on sight.</summary>
    public static string[] PoisonedNames() =>
        [.. Environment.GetEnvironmentVariables()
            .Keys.Cast<string>()
            .Where(k => k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("AI_AGENT", StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Writes the launcher for a chair. It is a file rather than a command line so the operator can
    /// read exactly what was opened — and so a bridge token and a path with spaces never have to
    /// survive being quoted through wt.exe and then through cmd.exe.
    /// </summary>
    public static string WriteLauncher(
        string directory,
        string fileName,
        string workingDirectory,
        string command,
        IReadOnlyDictionary<string, string> variables)
    {
        Directory.CreateDirectory(directory);

        var script = new StringBuilder();
        script.AppendLine("@echo off");
        script.AppendLine("rem SISYPHOS chair launcher. Generated per session; read it, it is the whole truth.");

        foreach (var name in PoisonedNames())
        {
            script.AppendLine($"set \"{name}=\"");
        }

        foreach (var (key, value) in variables)
        {
            script.AppendLine($"set \"{key}={value}\"");
        }

        script.AppendLine($"cd /d \"{workingDirectory}\"");
        script.AppendLine(command);

        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, script.ToString());
        return path;
    }

    /// <summary>
    /// The title is the chair's identity, so it is filtered before it goes anywhere near a shell —
    /// and --suppressApplicationTitle is not optional. Without it, Claude Code writes its own title
    /// over mine and the courier starts delivering to whichever window still matches.
    /// </summary>
    public static string SafeTitle(string title)
    {
        var safe = new string([.. title.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '#')]).Trim();
        return safe.Length == 0 ? "SISYPHOS" : safe;
    }

    public static Win32.Found? Open(string title, string workingDirectory, string launcher, TimeSpan timeout)
    {
        var safe = SafeTitle(title);
        var arguments =
            $"-w new --title \"{safe}\" --suppressApplicationTitle -d \"{workingDirectory}\" -- cmd /k \"{launcher}\"";

        Process.Start(new ProcessStartInfo
        {
            FileName = "wt.exe",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        });

        return Win32.WaitForWindow(safe, timeout);
    }

    /// <summary>Closes the window, never the process. The process is shared with the operator.</summary>
    public static bool Close(Win32.Found chair, TimeSpan grace)
    {
        Win32.PostMessageW(chair.Hwnd, Win32.WM_CLOSE, 0, 0);

        var deadline = DateTime.UtcNow + grace;
        while (DateTime.UtcNow < deadline)
        {
            if (!Win32.IsWindow(chair.Hwnd))
            {
                return true;
            }

            Thread.Sleep(200);
        }

        return !Win32.IsWindow(chair.Hwnd);
    }
}
