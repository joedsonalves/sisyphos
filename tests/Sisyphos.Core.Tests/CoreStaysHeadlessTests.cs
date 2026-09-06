using Xunit;

using System.Reflection;

namespace Sisyphos.Core.Tests;

/// <summary>
/// Core has no UI toolkit and no P/Invoke, and this is what keeps it that way.
/// </summary>
/// <remarks>
/// Not portability — SISYPHOS is Windows-only and says so. It is that the suite has to run in
/// seconds with no window and no display, and every one of these references is one that only
/// fails once a machine has no session to draw into: a build server, a headless run, the very
/// place the loop is supposed to prove itself.
///
/// ⚠️ A rule stated only in a document is one that gets broken by whoever needed a window handle
/// on a Tuesday and meant to move it later. This test is the version of that rule that fails.
/// </remarks>
public sealed class CoreStaysHeadlessTests
{
    /// <remarks>
    /// ⚠️ Named exactly, not by prefix, and that correction cost a real failure on 06/09/2026.
    /// The list used to ban anything starting with "Microsoft.Win32", and it fired the day Core
    /// started asking git whether a vault is ignored — because System.Diagnostics.Process pulls in
    /// Microsoft.Win32.Primitives, which is error codes, not a window.
    ///
    /// A guard that is broader than the rule it guards ends up blocking honest work, and the way
    /// that ends is somebody deleting the guard rather than narrowing it. The rule is "no UI
    /// toolkit, nothing that needs a display" — running a child process needs neither.
    /// </remarks>
    private static readonly string[] ForbiddenAssemblies =
    [
        "Avalonia",
        "PresentationCore",
        "PresentationFramework",
        "WindowsBase",
        "System.Drawing",
        "System.Drawing.Common",
        "System.Windows.Forms",
        "Microsoft.Win32.Registry",
        "Microsoft.Maui",
    ];

    private static Assembly Core => typeof(SisyphosHost).Assembly;

    [Fact]
    public void Core_references_no_ui_toolkit()
    {
        var offenders = Core
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => ForbiddenAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Core_declares_no_pinvoke()
    {
        // Catches [DllImport] and the [LibraryImport] source generator alike: both end up as a
        // method carrying PinvokeImpl. Everything that has to talk to Windows lives in
        // Sisyphos.Windows and reaches Core through an interface.
        var offenders = Core
            .GetTypes()
            .SelectMany(t => t.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }
}
