using Xunit;

using Sisyphos.Core.Localization;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The window's theme and language, remembered between openings — and never a reason not to open.
/// </summary>
/// <remarks>
/// Asked for on 24/09/2026: "vamos adicione um theme light tambem".
/// </remarks>
public sealed class WindowPreferencesTests
{
    [Fact]
    public void Nothing_chosen_is_the_dark_window_in_the_machines_language()
    {
        using var space = TestWorkspace.Create();

        Assert.Equal(WindowPreferences.Default, new WindowPreferencesStore(space.Root).Read());
        Assert.Equal(WindowTheme.Dark, WindowPreferences.Default.Theme);
        Assert.Null(WindowPreferences.Default.Language);
    }

    [Fact]
    public void What_is_chosen_is_what_the_next_opening_reads()
    {
        using var space = TestWorkspace.Create();
        var store = new WindowPreferencesStore(space.Root);

        store.Write(new WindowPreferences(WindowTheme.Light, "en"));

        Assert.Equal(new WindowPreferences(WindowTheme.Light, "en"), store.Read());
        Assert.Contains("\"light\"", File.ReadAllText(store.File), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "theme": "sepia" }""")]
    [InlineData("null")]
    [InlineData("")]
    public void Anything_that_does_not_read_is_the_default_and_the_window_still_opens(string written)
    {
        using var space = TestWorkspace.Create();
        var store = new WindowPreferencesStore(space.Root);
        File.WriteAllText(store.File, written);

        Assert.Equal(WindowPreferences.Default, store.Read());
    }
}
