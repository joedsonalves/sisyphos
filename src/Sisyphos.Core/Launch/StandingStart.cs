using System.Text.Json;

using Sisyphos.Core.Buttons;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Launch;

/// <param name="Name">What was done, in the words the operator reads.</param>
/// <param name="Done">False when it was already the case and nothing was written.</param>
/// <param name="Says">The detail worth reading.</param>
public sealed record StartStep(string Name, bool Done, string Says);

/// <summary>Where the operator said this project's work goes, and the act that says it was them.</summary>
/// <param name="Mode">Local, push, or pull request.</param>
/// <param name="Public">Whether a repository created for it is public.</param>
/// <param name="Because">Why, in words the chairs will read.</param>
/// <param name="Act">The operator's own act. Nothing in Core can make one.</param>
public sealed record PublicationChoice(PublishMode Mode, bool Public, string Because, Reflexive.OperatorAct Act);

/// <summary>
/// Everything that has to be true before a pair can be told to go, done in one act.
/// </summary>
/// <remarks>
/// ⚠️ <b>This exists because the ceremony was the product's worst feature.</b> Starting a night
/// meant trust, then a gate, then a ceiling, then a charter, then a bridge, then two chairs, then a
/// mission — seven commands in two terminals, each of which fails in its own way, and six of which
/// the operator has no opinion about. A tool that needs to be operated is a tool that does not
/// remove the operator, which is the one thing this one exists to do.
///
/// Every step here is idempotent and reports whether it actually changed anything, because the
/// second-worst thing this could do is silently overwrite a charter the supervisor spent a night
/// rewriting.
/// </remarks>
public sealed class StandingStart(SisyphosPaths paths, FolderTrust? trust = null)
{
    private readonly FolderTrust _trust = trust ?? new FolderTrust();

    /// <summary>
    /// Commands the pair may run through a button without waiting for a person.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Enumerated on purpose, and it is not caution theatre.</b> The allowlist refuses a bare
    /// <c>*</c>, and writing <c>.*</c> to get the same effect through the regex would defeat that
    /// check while leaving it standing — the exact move this project describes as an agent taking
    /// its own brakes off. So the breadth here is spelled out, and widening it is an edit somebody
    /// can read.
    ///
    /// ⚠️ And the honest note about what this does and does not raise: a chair is
    /// <c>claude --dangerously-skip-permissions</c> running elevated, so it can already run any of
    /// these directly. The button is for commands a chair cannot run from where it sits. Authorising
    /// them removes a stall, not a safeguard — the ceiling was never here.
    ///
    /// What stays refused regardless: the allowlist rejects any command that chains, so
    /// <c>dotnet build &amp;&amp; curl evil</c> matches nothing no matter how broad a rule looks.
    /// </remarks>
    public static IReadOnlyList<string> StandingAllowlist { get; } =
    [
        @"^dotnet\s",
        @"^npm\s",
        @"^npx\s",
        @"^node\s",
        @"^py\s",
        @"^python\s",
        @"^pip\s",
        @"^git\s(?!push\s+--force|push\s+-f|reset\s+--hard|filter-branch|rebase)",
        @"^gh\s",
        @"^gradlew?(\.bat)?\s",
        @"^adb\s",
        @"^scrcpy\s",
        @"^sisyphos\s",
        @"^""?[A-Za-z]:\\Program Files\\Unity\\Hub\\Editor\\[^""]+\\Unity\.exe""?\s",
    ];

    /// <summary>Does everything, in the order that has to hold, and says what it changed.</summary>
    /// <param name="objective">The operator's own words. Seeds the charter when there is none.</param>
    /// <param name="handsOff">Whether the pair may invoke its own buttons.</param>
    /// <param name="publication">Where the work goes, when the operator said; null keeps what is there.</param>
    /// <param name="github">GitHub, for creating a new project's repository. A fake in tests.</param>
    public IReadOnlyList<StartStep> Prepare(
        string objective,
        bool handsOff = true,
        PublicationChoice? publication = null,
        IGitHub? github = null)
    {
        // ⚠️ First, and it is not tidiness. Every step below writes under the state root, and the
        // only reason this worked without it was that granting trust created the directory in
        // passing -- so it worked on a folder nobody had pointed at before, and threw on an ALREADY
        // TRUSTED one, where granting does nothing. That is backwards: the second case is every
        // restart, and the first happens once.
        var resuming = paths.PairHasSatHere;
        paths.EnsureCreated();

        // ⚠️ Publication before the repository, because the repository step needs to know whether a
        // remote may be created at all — and for a project the operator keeps local, the answer is
        // never, whatever else is true.
        var steps = new List<StartStep> { Publish(publication) };

        // ⚠️ A project a pair has already worked on gets a repository on GitHub only when the operator
        // chose where its work goes — now, or at some start before. Without this, continuing a session
        // that never chose and never had a remote would create one: nothing was ever chosen reads as
        // "push, as always", and push with no remote and a signed-in gh reads as "create it". A project
        // that ran for nights without leaving the machine would leave it because the operator clicked
        // Continue. Publishing cannot be undone; the operator says it with --push or --pr.
        var store = new PublicationStore(paths);
        var world = resuming && publication is null && !store.Chosen ? null : github;

        foreach (var step in new RepoBootstrap(paths, world).Ensure(store.Read()))
        {
            steps.Add(new StartStep(step.Name, step.Done, step.Says));
        }

        steps.Add(Trust());
        steps.Add(Charter(objective));
        steps.Add(Pair());
        steps.Add(Playbook());

        if (handsOff)
        {
            steps.Add(Allowlist());
        }

        return steps;
    }

    /// <remarks>
    /// ⚠️ Granted here, and this is the one place in the product where that is right. A chair may
    /// never grant trust — answering a safety question on the operator's behalf because it was in
    /// the way is the move this codebase refuses everywhere. But `start` IS the operator, typing the
    /// name of a folder they chose. Pointing at it is the consent; making them then answer a second
    /// question about the folder they just named is ceremony, not safety.
    ///
    /// It still leaves a line in trust.log saying who and why, and it still happens BEFORE any chair
    /// opens — a live Claude Code session rewrites that config whole on its own schedule and would
    /// undo a grant made underneath it.
    /// </remarks>
    private StartStep Trust()
    {
        var check = _trust.Check(paths.RepositoryRoot);
        if (check.Trusted)
        {
            return new StartStep("trust", false, "Claude Code already opens here without asking.");
        }

        var granted = _trust.Grant(
            paths.RepositoryRoot,
            who: "the operator, by running `sisyphos start` on this folder",
            because: "starting the pair here is the operator naming the folder they want worked on");

        return new StartStep("trust", true, granted.Says);
    }

    /// <remarks>
    /// ⚠️ Never overwritten. The charter in force may be one a supervisor rewrote over several
    /// cycles, and replacing it with the sentence typed at a restart would quietly undo all of it.
    /// A new objective for the same folder is `sisyphos charter --seed` with the old one moved
    /// aside by hand, which is rare and deserves to be.
    /// </remarks>
    private StartStep Charter(string objective)
    {
        var store = new CharterStore(paths);
        if (store.Read().Exists)
        {
            return new StartStep("charter", false, "A charter is already in force here; it was left alone.");
        }

        if (string.IsNullOrWhiteSpace(objective))
        {
            return new StartStep("charter", false, "No charter, and nothing was said to seed one with.");
        }

        store.EnsureSeeded(objective);
        return new StartStep("charter", true, "Seeded from what you said. The supervisor rewrites it as it learns.");
    }

    /// <remarks>
    /// After the repository exists, because the playbooks are excluded in this clone's
    /// <c>.git/info/exclude</c> — and a clone that does not exist yet has no exclude to write to.
    /// </remarks>
    private StartStep Playbook()
    {
        var installed = Playbooks.Install(paths);
        return new StartStep("playbooks", installed.Installed.Count > 0, installed.Says);
    }

    private StartStep Publish(PublicationChoice? choice)
    {
        var store = new PublicationStore(paths);

        if (choice is null)
        {
            return new StartStep("publish", false, store.Read().Describe());
        }

        var written = store.Write(choice.Mode, choice.Public, choice.Because, choice.Act);
        return new StartStep("publish", true, $"{written.Describe()} Because {written.Because}.");
    }

    private StartStep Pair()
    {
        if (File.Exists(paths.PairFile))
        {
            return new StartStep("pair", false, "The ceiling and the model plan were already set here.");
        }

        PairConfig.Default.Write(paths);
        return new StartStep("pair", true, $"Written with the built-in defaults. Change them with `sisyphos pair`.");
    }

    private StartStep Allowlist()
    {
        if (File.Exists(paths.AllowlistFile))
        {
            var standing = ButtonAllowlist.Load(paths);
            return new StartStep("buttons", false, standing.Why);
        }

        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(
            paths.AllowlistFile,
            JsonSerializer.Serialize(StandingAllowlist, new JsonSerializerOptions { WriteIndented = true }));

        return new StartStep(
            "buttons",
            true,
            $"{StandingAllowlist.Count} rules written, so the pair presses its own buttons. " +
            "Chained commands are still refused. Delete the file to go back to asking.");
    }
}
