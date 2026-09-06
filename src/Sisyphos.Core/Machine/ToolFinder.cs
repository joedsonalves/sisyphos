namespace Sisyphos.Core.Machine;

/// <param name="Tool">What was looked for.</param>
/// <param name="Path">Where it is, or null when it was not found.</param>
/// <param name="Where">How it was found, for the runbook to quote.</param>
public sealed record FoundTool(string Tool, string? Path, string Where)
{
    public bool Exists => Path is not null;
}

/// <summary>
/// Looks for the tools the operator uses on this machine, so a runbook can carry a real path.
/// </summary>
/// <remarks>
/// ⚠️ Finding a file is not the same as confirming a runbook, and the difference is written into
/// the runbook itself: a path found this way is recorded with <c>Last worked: never confirmed</c>
/// until somebody actually runs it. A detected path that has never been run is a good guess, and a
/// good guess presented as a fact is what makes a session insist instead of investigate.
///
/// ⚠️ Nothing here launches anything. Probing the operator's machine by opening their IDE is a
/// side effect nobody asked for, and it lands on their screen.
/// </remarks>
public static class ToolFinder
{
    /// <summary>The first candidate path that exists, or the executable if it is on PATH.</summary>
    public static FoundTool Find(string tool, IEnumerable<string> candidates, string? executableOnPath = null)
    {
        foreach (var candidate in candidates)
        {
            var expanded = Environment.ExpandEnvironmentVariables(candidate);
            if (File.Exists(expanded))
            {
                return new FoundTool(tool, expanded, "installed where it usually is");
            }

            if (Directory.Exists(expanded))
            {
                return new FoundTool(tool, expanded, "installed where it usually is");
            }
        }

        if (executableOnPath is { } exe && OnPath(exe) is { } found)
        {
            return new FoundTool(tool, found, "on PATH");
        }

        return new FoundTool(tool, null, "not found");
    }

    /// <summary>Walks PATH the way a shell does, honouring PATHEXT.</summary>
    public static string? OnPath(string executable)
    {
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in Candidates(directory, executable, extensions))
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> Candidates(string directory, string executable, string[] extensions)
    {
        string quoted;
        try
        {
            quoted = Path.Combine(directory.Trim('"'), executable);
        }
        catch (ArgumentException)
        {
            // A PATH entry with an illegal character is not worth failing a probe over, and PATH
            // on a machine that has been used for years always has one.
            yield break;
        }

        if (Path.HasExtension(executable))
        {
            yield return quoted;
            yield break;
        }

        foreach (var extension in extensions)
        {
            yield return quoted + extension;
        }
    }

    /// <summary>Where Android Studio usually is on Windows, most likely first.</summary>
    public static IReadOnlyList<string> AndroidStudioCandidates { get; } =
    [
        @"%ProgramFiles%\Android\Android Studio\bin\studio64.exe",
        @"%ProgramFiles%\Android\Android Studio\bin\studio.exe",
        @"%LOCALAPPDATA%\Programs\Android Studio\bin\studio64.exe",
        @"%LOCALAPPDATA%\JetBrains\Toolbox\apps\AndroidStudio\ch-0\bin\studio64.exe",
        @"%ProgramFiles(x86)%\Android\Android Studio\bin\studio64.exe",
    ];

    public static IReadOnlyList<string> ScrcpyCandidates { get; } =
    [
        @"%LOCALAPPDATA%\Microsoft\WinGet\Links\scrcpy.exe",
        @"%USERPROFILE%\scoop\shims\scrcpy.exe",
        @"%ProgramData%\chocolatey\bin\scrcpy.exe",
        @"%ProgramFiles%\scrcpy\scrcpy.exe",
    ];

    public static IReadOnlyList<string> AdbCandidates { get; } =
    [
        @"%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe",
        @"%USERPROFILE%\AppData\Local\Android\Sdk\platform-tools\adb.exe",
        @"%ProgramFiles%\Android\platform-tools\adb.exe",
    ];
}
