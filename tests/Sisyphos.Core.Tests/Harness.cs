using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Tests;

/// <summary>A clock the test moves by hand, so durations are asserted rather than tolerated.</summary>
internal sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public FakeClock Advance(TimeSpan by)
    {
        _now += by;
        return this;
    }
}

/// <summary>
/// A host over a throwaway directory.
/// </summary>
/// <remarks>
/// Real directories rather than an abstraction over the file system, because
/// <see cref="SisyphosPaths"/>'s whole job is producing paths that exist on Windows with a space
/// in them — and a fake would be asserting that the fake agrees with itself. The temp root keeps
/// a space in its name on purpose, since the inherited quoting trap only ever appears when a path
/// has one.
/// </remarks>
internal sealed class TestWorkspace : IDisposable
{
    private TestWorkspace(string root, SisyphosHost host)
    {
        Root = root;
        Host = host;
    }

    public string Root { get; }

    public SisyphosHost Host { get; }

    public static TestWorkspace Create(TimeProvider? clock = null)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "sisyphos tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(root);
        return new TestWorkspace(root, new SisyphosHost(new SisyphosPaths(root), clock));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a suite over.
        }
    }
}
