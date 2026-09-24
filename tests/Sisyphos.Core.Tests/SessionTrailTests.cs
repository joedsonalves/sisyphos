using Xunit;

using Sisyphos.Core.Context;
using Sisyphos.Core.Pair;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Which transcript belongs to which chair, as the bridge reads it from more than one thread.
/// </summary>
public sealed class SessionTrailTests
{
    [Fact]
    public void Two_timers_reading_and_tying_at_once_do_not_trip_over_the_file()
    {
        // ⚠️ Measured 24/09/2026 in a live run of the session window: the bridge's rotation timer and
        // its sweep both read and rewrite transcripts.json, on their own threads, and one of them lost:
        // "rotation: The process cannot access the file '...\transcripts.json' because it is being used
        // by another process." Caught and logged — and the rotation step for that tick simply did not
        // happen, which on a full chair is the rotation that was due.
        using var space = TestWorkspace.Create();
        var paths = space.Host.Paths;
        var home = Path.Combine(space.Root, "home");
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var worker = host.Seat(ChairKind.Worker);
        var supervisor = host.Seat(ChairKind.Supervisor);

        var folder = ContextMeter.FolderFor(paths.RepositoryRoot, home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, Guid.NewGuid().ToString("D") + ".jsonl"), "{}");
        File.WriteAllText(Path.Combine(folder, Guid.NewGuid().ToString("D") + ".jsonl"), "{}");

        var failures = new List<Exception>();

        void Hammer(ChairKind chair, Session session)
        {
            var trail = new SessionTrail(paths);
            for (var i = 0; i < 150; i++)
            {
                try
                {
                    trail.Learn(chair, session, home);
                    trail.TranscriptFor(chair, session.Id);
                    trail.LearnPair([(ChairKind.Worker, worker), (ChairKind.Supervisor, supervisor)], home);
                }
                catch (IOException e)
                {
                    lock (failures)
                    {
                        failures.Add(e);
                    }
                }
            }
        }

        Parallel.Invoke(
            () => Hammer(ChairKind.Worker, worker),
            () => Hammer(ChairKind.Supervisor, supervisor),
            () => Hammer(ChairKind.Worker, worker),
            () => Hammer(ChairKind.Supervisor, supervisor));

        Assert.Empty(failures);
    }
}
