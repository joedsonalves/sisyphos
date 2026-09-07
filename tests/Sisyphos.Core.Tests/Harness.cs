using Sisyphos.Core.Launch;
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

    /// <summary>
    /// A Claude Code profile that already trusts this workspace.
    /// </summary>
    /// <remarks>
    /// A real <c>.claude.json</c> in a throwaway home rather than a fake, for the same reason the
    /// workspace itself is a real directory: the thing under test is whether the key SISYPHOS
    /// writes is the key Claude Code reads, and a fake would only assert that the fake agrees with
    /// itself.
    /// </remarks>
    public FolderTrust Trust(bool trusted = true)
    {
        var home = Path.Combine(Root, "home");
        Directory.CreateDirectory(home);

        var trust = new FolderTrust(home);
        if (trusted)
        {
            trust.Grant(Host.Paths.RepositoryRoot, "the test", "so that a launch test is testing the launch");
        }

        return trust;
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
