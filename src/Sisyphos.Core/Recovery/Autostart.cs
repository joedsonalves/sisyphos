using System.Security.Cryptography;
using System.Security;
using System.Text;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Recovery;

/// <summary>
/// What brings the pair back at logon after a reboot or a power cut, written down before Windows
/// ever sees it.
/// </summary>
/// <remarks>
/// ⚠️ <b>A reboot used to end the night.</b> <c>serve</c> already comes back from a power cut —
/// reopens the chairs that were seated and resumes their sessions — but only when somebody starts
/// it, and at 3 a.m. after a Windows update nobody does. The operator asked for a pair that brings
/// itself back without them; a scheduled task at logon is the one thing that runs when nobody is
/// there to run anything.
///
/// ⚠️ <b>The task runs a generated <c>.cmd</c>, and the task itself is XML.</b> The same lesson as
/// the chair launcher: a path with spaces through <c>schtasks /TR</c> is two layers of quoting, and a
/// quoting bug here does not fail — it registers a task that runs nothing, silently, at every logon.
/// In XML the command is an element, and there is nothing to quote.
///
/// Three settings in the XML carry the whole feature and each is a way it fails quietly without it:
/// highest run level (the broker has to be elevated, or UIPI lets it open the chairs and never type
/// into them), no execution time limit (the default is 72 hours, which kills the bridge on the third
/// night), and a minute's delay after logon (the desktop and the network are not there yet at the
/// instant the user logs on).
///
/// Nothing here registers anything. That is the command line's, on the operator's word.
/// </remarks>
public static class Autostart
{
    /// <summary>The task's name: the project's folder, and four characters of its full path.</summary>
    /// <remarks>
    /// Two projects called "app" in different places must not replace each other's task, and the
    /// operator reading Task Scheduler must still see which project it is.
    /// </remarks>
    public static string TaskName(SisyphosPaths paths)
    {
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(paths.RepositoryRoot));
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(paths.RepositoryRoot.ToLowerInvariant())))[..4];
        var safe = new string([.. folder.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')]).Trim();
        return $"SISYPHOS - {(safe.Length == 0 ? "project" : safe)} - {hash}";
    }

    /// <summary>Where the launcher the task runs is written.</summary>
    public static string LauncherFile(SisyphosPaths paths) => Path.Combine(paths.LaunchDirectory, "autostart.cmd");

    /// <summary>The launcher: into the project, and the bridge — which brings the chairs back itself.</summary>
    /// <param name="sisyphos">The CLI to run, as a full path.</param>
    /// <param name="self">True when the project is SISYPHOS itself, which must serve from a copy.</param>
    public static string Launcher(SisyphosPaths paths, string sisyphos, bool self)
    {
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(paths.RepositoryRoot));
        var text = new StringBuilder();

        text.AppendLine("@echo off");

        // ⚠️ Before any path: this file is UTF-8 and cmd reads it in the console's code page.
        text.AppendLine("chcp 65001 >nul");
        text.AppendLine("rem SISYPHOS wrote this. At logon it brings the pair for this project back: the bridge starts,");
        text.AppendLine("rem finds the chairs that were seated, reopens their windows and resumes their sessions.");
        text.AppendLine("rem `sisyphos autostart --off` removes it. A STOP left in place stays in force.");
        text.AppendLine($"title SISYPHOS bridge - {Cmd(folder)}");
        text.AppendLine($"cd /d \"{Cmd(paths.RepositoryRoot)}\"");

        // Serving SISYPHOS from its own bin locks the DLLs the pair is rebuilding: the copy is the
        // only way the reflexive case can build at all.
        text.AppendLine($"\"{Cmd(sisyphos)}\" serve{(self ? " --copy" : string.Empty)}");

        return text.ToString();
    }

    /// <summary>The task, as Task Scheduler imports it.</summary>
    /// <param name="user">DOMAIN\user the task runs as — the operator, interactively.</param>
    /// <param name="enabled">False only to try the registration itself without it ever running.</param>
    public static string TaskXml(SisyphosPaths paths, string user, bool enabled = true)
    {
        var launcher = SecurityElement.Escape(LauncherFile(paths));
        var root = SecurityElement.Escape(paths.RepositoryRoot);
        var who = SecurityElement.Escape(user);
        var on = enabled ? "true" : "false";

        return
            $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>SISYPHOS brings the pair for {root} back at logon, after a reboot or a power cut. Remove it with `sisyphos autostart --off`.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{who}</UserId>
                  <Delay>PT1M</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{who}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>{on}</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{launcher}</Command>
                  <WorkingDirectory>{root}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>A percent sign is the one character cmd expands even inside quotes.</summary>
    private static string Cmd(string text) => text.Replace("%", "%%", StringComparison.Ordinal);
}
