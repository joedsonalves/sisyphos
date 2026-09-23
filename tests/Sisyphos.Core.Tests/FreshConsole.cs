using System.Diagnostics;
using System.Text;

namespace Sisyphos.Core.Tests;

/// <summary>Runs a generated .cmd the way a fresh window would: console at this machine's OEM code page.</summary>
/// <remarks>
/// ⚠️ The terminal these tests usually run from is already at 65001, and a launcher that is broken at
/// 850 passes there. A new window on this machine starts at 850 (OEMCP), so that is where this runs it.
/// </remarks>
internal static class FreshConsole
{
    public static string Run(string script, string folder)
    {
        var file = Path.Combine(folder, "launch.cmd");
        File.WriteAllText(file, script.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));

        // A raw string, never ArgumentList: that escapes quotes as \" for the C runtime, and cmd.exe has
        // no backslash escape — the chair launcher's own comment about the same trap.
        var info = new ProcessStartInfo("cmd.exe", $"/s /c \"chcp 850 >nul & \"{file}\"\"")
        {
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        using var cmd = Process.Start(info)!;
        var output = cmd.StandardOutput.ReadToEnd();
        cmd.WaitForExit(20_000);
        return output;
    }
}
