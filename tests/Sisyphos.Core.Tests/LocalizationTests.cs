using System.Globalization;

using Xunit;

using Sisyphos.Core.Localization;

namespace Sisyphos.Core.Tests;

/// <summary>
/// The operator's interface in their language, and the two traps that make it English anyway.
/// </summary>
public sealed class LocalizationTests
{
    [Fact]
    public void Every_table_can_actually_be_found()
    {
        // ⚠️ The satellite-assembly trap. Strings.en.json matches MSBuild's name.culture.extension
        // pattern, so without WithCulture="false" it compiles into a satellite assembly: the build
        // succeeds, nothing warns, the stream is null at run time, and every label renders as its
        // own key. There is no error anywhere in that chain — this is the only way to catch it.
        Assert.Empty(Localizer.EveryTableLoads());
    }

    [Fact]
    public void The_invariant_culture_is_not_read_as_English()
    {
        // ⚠️ The other inherited trap. With InvariantGlobalization the UI culture becomes invariant,
        // TwoLetterISOLanguageName reads "iv", no table matches, and the window is English on every
        // machine on earth — while every localization test passes, because tests pass an explicit
        // tag and never take the startup path.
        var previous = Environment.GetEnvironmentVariable("LANG");
        try
        {
            Environment.SetEnvironmentVariable("LANG", "pt_BR.UTF-8");

            Assert.Equal("pt", MachineLanguage.Detect(CultureInfo.InvariantCulture));
        }
        finally
        {
            Environment.SetEnvironmentVariable("LANG", previous);
        }
    }

    [Fact]
    public void A_machine_in_Portuguese_gets_Portuguese()
    {
        Assert.Equal("pt", MachineLanguage.Detect(new CultureInfo("pt-BR")));
        Assert.Equal("pt", MachineLanguage.Detect(new CultureInfo("pt")));
    }

    [Fact]
    public void A_language_the_interface_does_not_have_falls_back_rather_than_breaking()
    {
        Assert.Equal("en", MachineLanguage.Detect(new CultureInfo("ja-JP")));
        Assert.Equal("en", MachineLanguage.Normalise("de-DE"));
    }

    [Fact]
    public void The_two_languages_say_different_things()
    {
        var english = Localizer.For("en");
        var portuguese = Localizer.For("pt");

        Assert.Equal("Worker", english["chair.worker"]);
        Assert.Equal("Trabalhador", portuguese["chair.worker"]);
        Assert.NotEqual(english["quota.nothingFailed"], portuguese["quota.nothingFailed"]);
    }

    [Fact]
    public void A_missing_key_shows_the_key_rather_than_a_blank()
    {
        // ⚠️ A label that renders as "chair.worker" gets reported. One that renders as empty space
        // does not.
        Assert.Equal("nothing.has.this", Localizer.For("pt")["nothing.has.this"]);
    }

    [Fact]
    public void Both_tables_carry_the_same_keys()
    {
        // A key present in one and missing in the other is a line that silently shows in English
        // for half the users, and nobody files a bug about a sentence that reads fine.
        var english = Localizer.For("en");
        var portuguese = Localizer.For("pt");

        foreach (var key in (string[])
        [
            "app.subtitle", "chair.idle", "chair.working", "cycle.gate.failed", "quota.parked",
            "journal.unpushed", "buttons.waiting", "elevation.explain", "watch.free",
        ])
        {
            Assert.NotEqual(key, english[key]);
            Assert.NotEqual(key, portuguese[key]);
        }
    }

    [Fact]
    public void A_hole_in_a_sentence_is_filled()
    {
        Assert.Equal("Cycle 7", Localizer.For("en").Format("cycle.number", 7));
        Assert.Equal("Ciclo 7", Localizer.For("pt").Format("cycle.number", 7));
    }

    [Fact]
    public void Each_language_names_itself_in_its_own_language()
    {
        // The person looking for it in a selector is reading in that language.
        var offered = Localizer.Offered();

        Assert.Contains(offered, l => l is { Tag: "en", Name: "English" });
        Assert.Contains(offered, l => l is { Tag: "pt", Name: "Português" });
    }

    [Fact]
    public void The_agents_language_is_not_this_one()
    {
        // Everything the pair reads is English always, because it crosses handoffs and is re-read
        // by every successor. This class is only the operator's window.
        Assert.Equal("en", MachineLanguage.Fallback);
        Assert.Contains("en", MachineLanguage.Supported);
    }
}
