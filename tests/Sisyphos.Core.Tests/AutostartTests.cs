using System.Text;
using System.Xml.Linq;

using Xunit;

using Sisyphos.Core.Recovery;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Coming back by itself at logon, and the launchers that have to survive a folder with an accent.
/// </summary>
public sealed class AutostartTests
{
    private static SisyphosPaths At(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "sisyphos tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(root);
        return new SisyphosPaths(root);
    }

    [Fact]
    public void The_task_is_named_after_the_project_and_two_projects_with_one_name_do_not_collide()
    {
        var one = Autostart.TaskName(At("app"));
        var other = Autostart.TaskName(At("app"));

        Assert.StartsWith("SISYPHOS - app - ", one, StringComparison.Ordinal);
        Assert.NotEqual(one, other);
    }

    [Fact]
    public void The_task_runs_elevated_at_logon_with_no_time_limit_and_a_minute_late()
    {
        // Each of these is a way the feature fails quietly: not elevated and UIPI lets it open the
        // chairs but never type into them; the default 72-hour limit kills the bridge on the third
        // night; at the instant of logon the desktop is not there yet.
        var paths = At("habit tracker");

        var xml = XDocument.Parse(Autostart.TaskXml(paths, @"DOM\operator"));
        XNamespace task = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal("HighestAvailable", xml.Descendants(task + "RunLevel").Single().Value);
        Assert.Equal("PT0S", xml.Descendants(task + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("PT1M", xml.Descendants(task + "Delay").Single().Value);
        Assert.Single(xml.Descendants(task + "LogonTrigger"));
        Assert.Equal(Autostart.LauncherFile(paths), xml.Descendants(task + "Command").Single().Value);
        Assert.Equal("true", xml.Descendants(task + "Settings").Single().Element(task + "Enabled")!.Value);
    }

    [Fact]
    public void A_path_with_an_ampersand_is_escaped_in_the_task_and_not_broken()
    {
        var paths = At("R&D");

        var xml = XDocument.Parse(Autostart.TaskXml(paths, @"DOM\operator"));
        XNamespace task = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal(paths.RepositoryRoot, xml.Descendants(task + "WorkingDirectory").Single().Value);
    }

    [Fact]
    public void SISYPHOS_itself_is_served_from_a_copy_so_the_pair_can_still_build_it()
    {
        var paths = At("SISYPHOS");

        Assert.EndsWith("serve --copy", Autostart.Launcher(paths, @"C:\tools\sisyphos.exe", self: true).TrimEnd(), StringComparison.Ordinal);
        Assert.EndsWith("serve", Autostart.Launcher(paths, @"C:\tools\sisyphos.exe", self: false).TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_autostart_launcher_reaches_a_folder_with_an_accent_from_a_fresh_console()
    {
        // ⚠️ Measured 23/09/2026: a UTF-8 .cmd read at code page 850 — a fresh window on this machine —
        // said "O sistema não conseguiu localizar o caminho especificado" and stayed where it was.
        var paths = At("app de hábitos");
        var probe = Path.Combine(paths.RepositoryRoot, "probe.cmd");
        File.WriteAllText(probe, "@echo [%CD%] %1\r\n", new UTF8Encoding(false));

        var output = FreshConsole.Run(Autostart.Launcher(paths, probe, self: false), paths.RepositoryRoot);

        Assert.Contains($"[{paths.RepositoryRoot}] serve", output, StringComparison.Ordinal);
    }
}
