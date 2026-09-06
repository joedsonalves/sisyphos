using System.Diagnostics;
using System.Text;

namespace Sisyphos.Core.Gate;

/// <param name="ExitCode">What the process returned. -1 when it never got to return anything.</param>
/// <param name="Output">Standard output and error, interleaved as they arrived.</param>
/// <param name="Took">Wall clock.</param>
/// <param name="TimedOut">True when it was killed for running too long.</param>
public sealed record Ran(int ExitCode, string Output, TimeSpan Took, bool TimedOut)
{
    public bool Ok => ExitCode == 0 && !TimedOut;

    /// <summary>The last <paramref name="lines"/> lines, which is where a build puts its verdict.</summary>
    public string Tail(int lines)
    {
        var all = Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        return string.Join(Environment.NewLine, all.Length <= lines ? all : all[^lines..]);
    }
}

/// <summary>
/// Runs a command and reports what happened, without believing anything about it.
/// </summary>
/// <remarks>
/// ⚠️ <b>Clean process, every time, and the environment is washed on the way in.</b> The gate exists
/// to produce a fact that neither chair can influence. Inheriting the environment of whatever
/// started SISYPHOS is how a build passes because of a variable somebody set three hours ago in a
/// session that has since died — and a gate that passes for a reason nobody can name is worth less
/// than no gate, because the record says "measured".
/// </remarks>
public static class Shell
{
    /// <summary>How long a step may run before it is treated as hung.</summary>
    /// <remarks>
    /// Generous, because a cold restore on a first run is genuinely slow, and a gate that kills a
    /// legitimate build reports a failure that never happened — which then contradicts an honest
    /// worker and escalates the cycle to a deep audit for nothing.
    /// </remarks>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(15);

    public static Ran Run(string file, string arguments, string workingDirectory, TimeSpan? timeout = null)
    {
        var started = Stopwatch.StartNew();
        var output = new StringBuilder();

        var info = new ProcessStartInfo
        {
            FileName = file,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        // ⚠️ The same wash the chair launcher does, for the same reason and one more: a build that
        // reads CLAUDE_* is a build whose result depends on who started it.
        foreach (var name in info.Environment.Keys
            .Where(Launch.EnvironmentWash.IsPoisoned)
            .ToList())
        {
            info.Environment.Remove(name);
        }

        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // A missing tool is a fact about this machine, not a crash. It reaches the supervisor
            // as a failed step with the reason in it, which is what a supervisor can act on.
            return new Ran(-1, $"could not start '{file}': {e.Message}", started.Elapsed, false);
        }

        using (process)
        {
            var sink = new object();
            process.OutputDataReceived += (_, e) => Collect(sink, output, e.Data);
            process.ErrorDataReceived += (_, e) => Collect(sink, output, e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var finished = process.WaitForExit((int)(timeout ?? DefaultTimeout).TotalMilliseconds);

            if (!finished)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // It finished between the timeout and the kill. Nothing to do.
                }

                return new Ran(-1, output.ToString(), started.Elapsed, true);
            }

            // Lets the async readers drain: without it the tail of a failing build — the part with
            // the error in it — is missing exactly when it matters.
            process.WaitForExit();

            lock (sink)
            {
                return new Ran(process.ExitCode, output.ToString(), started.Elapsed, false);
            }
        }
    }

    private static void Collect(object sink, StringBuilder output, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (sink)
        {
            output.AppendLine(line);
        }
    }
}
