using System.Text.Json;

using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Reflexive;

/// <summary>
/// The operator's own act, and the only thing that opens promotion.
/// </summary>
/// <remarks>
/// ⚠️ <b>A type rather than a boolean flag, because a flag defaults.</b> Every method here that can
/// move the binary takes one of these, and there is no way to obtain one by accident: the
/// constructor is private and both factories name what the operator did and which candidate they
/// did it about. Nothing in <c>Sisyphos.Core</c> — which is where everything that runs by itself
/// lives, the pair engine, the watches, the bridge the chairs talk to, the self-build — calls
/// either factory, and <c>PromotionTests</c> walks the compiled IL of the whole assembly to prove
/// it rather than trusting anybody to keep it that way.
///
/// ⚠️ <b>An act is about exactly one candidate.</b> Promotion checks that, so an act recorded for
/// one build cannot be replayed onto another — which is what makes the generated swap script inert
/// the moment its candidate is no longer the staged one.
/// </remarks>
public sealed record OperatorAct
{
    private OperatorAct(string about, string what, DateTimeOffset when)
    {
        About = about;
        What = what;
        When = when;
    }

    /// <summary>The candidate this act is about, or <see cref="TheRollback"/>.</summary>
    public string About { get; }

    /// <summary>What the operator actually did, in the words that reach the record.</summary>
    public string What { get; }

    public DateTimeOffset When { get; }

    /// <summary>What an act to put the previous binary back is about. Never a candidate id.</summary>
    /// <remarks>
    /// Rollback is about the binary that is already kept, not about the build that failed to come
    /// up — that build may be exactly the thing nobody can name any more.
    /// </remarks>
    public const string TheRollback = "rollback";

    /// <summary>What an act to start a stopped pair again is about.</summary>
    /// <remarks>
    /// Clause I3 lets anybody pull the brake and only the operator release it. The release is an act
    /// like a promotion — typed or clicked, never made by anything that runs by itself.
    /// </remarks>
    public const string TheResume = "resume";

    /// <summary>The sentence the operator has to type to make this act from a terminal.</summary>
    /// <remarks>
    /// It names the candidate on purpose. The friction is the feature: a phrase that carries the id
    /// cannot be pasted from the last time, and it cannot be typed by somebody who has not read
    /// which build they are agreeing to.
    /// </remarks>
    public static string PhraseFor(string about) =>
        about == TheResume ? "yes, resume the pair" : $"yes, promote {about}";

    /// <summary>What an act that chooses where a project's work goes is about.</summary>
    public const string ThePublication = "publication";

    /// <summary>What an act that gives a pair already at work a new order is about.</summary>
    public const string TheOrder = "order";

    /// <summary>
    /// The operator ran a command of their own at a terminal — <c>sisyphos start</c>, <c>sisyphos publish</c>.
    /// </summary>
    /// <remarks>
    /// For choices that are the operator's by their nature and cost nothing to undo, where a typed
    /// sentence would be ceremony: naming the folder to work in, saying it stays local. The CLI refuses
    /// it inside a chair, and nothing in Core calls it — the same two guarantees as the other two.
    /// </remarks>
    public static OperatorAct Ran(string about, string command, TimeProvider? clock = null) =>
        Make(about, $"The operator ran `{Words(command, nameof(command))}` at a terminal.", clock);

    /// <summary>The operator clicked it, in their own window.</summary>
    public static OperatorAct Clicked(string about, string where, TimeProvider? clock = null) =>
        Make(about, $"The operator clicked it in {Words(where, nameof(where))}.", clock);

    /// <summary>
    /// The operator typed the sentence for this candidate, at a terminal.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>This is deliberately not proof that a human typed it, and pretending otherwise would be
    /// the dangerous part.</b> Anything with a shell can type a sentence. What it is: the one path
    /// that cannot be reached by the tool acting on its own — the phrase has to come in from
    /// outside, naming this build, and the CLI refuses it outright when it is running inside a
    /// chair. The structural guarantee is the one above: no code in Core can make one of these.
    /// </remarks>
    /// <exception cref="ArgumentException">The phrase is not the one for this candidate.</exception>
    public static OperatorAct Typed(string about, string phrase, TimeProvider? clock = null)
    {
        var wanted = PhraseFor(Words(about, nameof(about)));

        return string.Equals(phrase?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)
            ? Make(about, $"The operator typed \"{wanted}\".", clock)
            : throw new ArgumentException(
                $"That is not the sentence for '{about}'. It is: {wanted}", nameof(phrase));
    }

    private static OperatorAct Make(string about, string what, TimeProvider? clock) =>
        new(Words(about, nameof(about)), what, (clock ?? TimeProvider.System).GetUtcNow());

    private static string Words(string value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("An operator act with nothing in it is not an act.", name)
            : value.Trim();
}

/// <summary>How far a candidate got towards being the binary that runs next time.</summary>
public enum PromotionState
{
    /// <summary>Copied out of the worktree and sitting beside the running copy. Nothing swapped.</summary>
    Staged,

    /// <summary>The staged files are in place. Whether they run is the next thing to find out.</summary>
    Swapped,

    /// <summary>It did not happen, and the record says how far it got and what was put back.</summary>
    Failed,

    /// <summary>The kept binary is back in place. No build was involved in getting there.</summary>
    RolledBack,
}

/// <param name="CandidateId">Which candidate, or <see cref="OperatorAct.TheRollback"/>.</param>
/// <param name="From">Where the files came from.</param>
/// <param name="Into">The directory that was, or would have been, replaced.</param>
/// <param name="State">How far it got.</param>
/// <param name="Says">What happened, in words, including what was put back when it failed.</param>
/// <param name="OperatorSaid">What the operator did. Every row here has one; that is the point.</param>
public sealed record PromotionRecord(
    string CandidateId,
    string From,
    string Into,
    PromotionState State,
    string Says,
    string OperatorSaid,
    DateTimeOffset When);

/// <summary>
/// Putting a proven candidate into service, and getting back off it.
/// </summary>
/// <remarks>
/// <see cref="SelfBuild"/> proves a candidate and stops there. This is the other half, and it is
/// two halves of its own:
///
/// <list type="number">
///   <item><b>Promotion.</b> The candidate becomes the binary the tool runs next time. It cannot
///     overwrite the copy that is running — Windows locks it, and the trap is that the copy
///     sometimes fails <i>quietly</i>, so yesterday's code goes on running while everybody reads
///     today's test results. So promotion <b>stages</b>: the build is copied beside the running
///     one, the running one is kept, and the swap is written out as a script this tool does not
///     run.</item>
///   <item><b>Rollback.</b> The kept binary goes back, with no build anywhere in the path — because
///     the case where it is needed is the case where the new binary does not run at all, and a
///     recovery that needs a compiler is a recovery that is missing exactly when it is wanted.</item>
/// </list>
///
/// ⚠️ <b>Nothing here fires by itself. Not on a passing gate, not on a schedule, not when it is
/// obviously safe.</b> Every method that moves a file takes an <see cref="OperatorAct"/>, and
/// nothing in this assembly can produce one. That is not a missing authorisation — the operator
/// gave it — it is that the first time this goes wrong it goes wrong by deleting the thing that
/// would have fixed it.
///
/// ⚠️ <b>The kept copy is taken at staging time, before anything else.</b> Taking it during the
/// swap would mean the one moment the previous binary has to exist is the one moment a half-run
/// script might not have reached yet.
/// </remarks>
public sealed class Promotion(SisyphosPaths paths, string? installDirectory = null, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The file that says a directory holds a build of SISYPHOS and not a pile of files.</summary>
    public const string Marker = "sisyphos.dll";

    /// <summary>
    /// The copy SISYPHOS serves itself from, and so the one a promotion replaces.
    /// </summary>
    /// <remarks>
    /// ⚠️ <c>.sisyphos\bin</c> rather than <see cref="AppContext.BaseDirectory"/>, and that is the
    /// reflexive case rather than a preference: when SISYPHOS is pointed at SISYPHOS it already
    /// runs from a copy here — <c>serve --copy</c> — precisely so the repository's <c>bin</c> is
    /// free to be rebuilt. That copy is the binary the loop runs next time, so that copy is what a
    /// promotion is about.
    /// </remarks>
    public string InstallDirectory { get; } =
        installDirectory ?? Path.Combine(paths.StateRoot, "bin");

    public string PromotionRoot => Path.Combine(paths.StateRoot, "promotion");

    /// <summary>The candidate's files, out of the worktree, beside the running copy.</summary>
    public string StagedDirectory => Path.Combine(PromotionRoot, "staged");

    /// <summary>The binary that was running when the candidate was staged. What rollback restores.</summary>
    public string PreviousDirectory => Path.Combine(PromotionRoot, "previous");

    /// <summary>The swap, written down. SISYPHOS generates it and never runs it.</summary>
    public string SwapScript => Path.Combine(PromotionRoot, "swap.cmd");

    private string Ledger => Path.Combine(PromotionRoot, "promotion.json");

    public IReadOnlyList<PromotionRecord> All()
    {
        if (!File.Exists(Ledger))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<PromotionRecord>>(File.ReadAllText(Ledger), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The candidate that is staged and not yet swapped, if there is one.</summary>
    /// <remarks>
    /// The most recent staging, unless something later settled it: a candidate that was swapped in
    /// or rolled back is history, and history is not something a swap script reaches back into. Only
    /// the newest staging counts, so staging a second candidate retires the first — which is what
    /// makes a swap script left lying around from last time inert.
    ///
    /// ⚠️ <b>A refusal must not settle it, and reading only the last row is how that goes wrong.</b>
    /// The first swap attempt is <i>expected</i> to be refused — the operator runs it with the
    /// chairs still open, the files are locked, and the refusal is recorded as a
    /// <see cref="PromotionState.Failed"/> row. If that row ended the staging, the candidate could
    /// never be swapped once everything was closed: the tool would answer "nothing is staged" for
    /// ever, about a build sitting right there. Measured by the supervisor against this class on
    /// 07/09/2026, before it had ever run.
    /// </remarks>
    public PromotionRecord? Waiting()
    {
        var all = All();

        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (all[i].State is not PromotionState.Staged)
            {
                continue;
            }

            var settled = all
                .Skip(i + 1)
                .Any(r => r.CandidateId == all[i].CandidateId &&
                          r.State is PromotionState.Swapped or PromotionState.RolledBack);

            return settled ? null : all[i];
        }

        return null;
    }

    /// <summary>Whether there is a kept binary to go back to, without building anything.</summary>
    public bool CanRollBack =>
        Directory.Exists(PreviousDirectory) &&
        File.Exists(Path.Combine(PreviousDirectory, Marker));

    /// <summary>
    /// Finds the build inside a candidate's worktree.
    /// </summary>
    /// <remarks>
    /// By looking for the marker rather than by composing a path out of a configuration and a target
    /// framework: those are written in three files that change at different times, and a promotion
    /// that stages an empty directory because a folder got renamed is the quiet failure this whole
    /// area exists to not have. Newest wins, because a worktree built twice has the second build as
    /// the one that was gated.
    /// </remarks>
    public static string? BuildOutputIn(string worktree)
    {
        var src = Path.Combine(worktree, "src");
        if (!Directory.Exists(src))
        {
            return null;
        }

        var bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;

        return Directory
            .EnumerateFiles(src, Marker, SearchOption.AllDirectories)
            .Where(f => f.Contains(bin, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(Path.GetDirectoryName)
            .FirstOrDefault();
    }

    /// <summary>
    /// Puts a proven candidate beside the running copy, keeps what is running, and writes the swap
    /// down without performing it.
    /// </summary>
    /// <remarks>
    /// ⚠️ The order is the safety. The kept copy is taken first, so there is never a moment where
    /// the staged build exists and the thing it would replace has not been preserved. Nothing in
    /// this method writes into <see cref="InstallDirectory"/> at all — a staging that fails leaves
    /// the running binary exactly where it was, which is why it is a separate step from the swap.
    /// </remarks>
    /// <exception cref="ArgumentException">The act is about a different candidate.</exception>
    public PromotionRecord Stage(string candidateId, OperatorAct act)
    {
        Owns(act, candidateId);

        if (new SelfBuild(paths, _clock).All().FirstOrDefault(c => c.Id == candidateId) is not { } candidate)
        {
            return Record(Refused(candidateId, act, $"There is no candidate '{candidateId}' to stage."));
        }

        if (candidate.State is not (CandidateState.WaitingForAClick or CandidateState.Proved))
        {
            // ⚠️ Fails closed on every other state, Promoted included. Staging something already
            // swapped would take the kept copy from a binary that IS the candidate, and rollback
            // would then go back to the very thing it was meant to undo.
            return Record(Refused(
                candidateId, act,
                $"Candidate '{candidateId}' is {candidate.State}, and only a candidate that passed its " +
                "gate and is waiting can be staged."));
        }

        if (BuildOutputIn(candidate.Worktree) is not { } built)
        {
            return Record(Refused(
                candidateId, act,
                $"No build was found in {candidate.Worktree}. Nothing was staged and nothing was touched."));
        }

        // ⚠️ Refused rather than allowed with a warning. A promotion with nothing kept behind it is
        // a one-way door, and the whole reason this exists is that the first failure is the one that
        // deletes the way back.
        if (!File.Exists(Path.Combine(InstallDirectory, Marker)))
        {
            return Record(Refused(
                candidateId, act,
                $"There is no binary in {InstallDirectory} to keep, so there would be nothing to go " +
                "back to. Promotion is refused while the way back does not exist."));
        }

        try
        {
            Directory.CreateDirectory(PromotionRoot);

            // The kept copy first, always, and freshly: a stale `previous` left from an earlier
            // staging would restore a binary nobody was running.
            Replace(InstallDirectory, PreviousDirectory);
            Replace(built, StagedDirectory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Record(Refused(
                candidateId, act,
                $"Staging failed while copying files ({e.Message}). {InstallDirectory} was not touched: " +
                "nothing is written there until the swap, which is a separate act."));
        }

        var staged = new PromotionRecord(
            candidateId,
            built,
            InstallDirectory,
            PromotionState.Staged,
            $"Staged in {StagedDirectory}, with the binary that is running kept in {PreviousDirectory}. " +
            "Nothing has been swapped: SISYPHOS cannot overwrite the copy that is holding the loop, so " +
            $"the swap is written out in {SwapScript} and run by the operator with both chairs closed.",
            act.What,
            _clock.GetUtcNow());

        File.WriteAllText(SwapScript, DescribeSwap(staged));

        new SelfBuild(paths, _clock).MoveTo(
            candidateId,
            CandidateState.Staged,
            $"Staged for promotion. {act.What} It is not in service: the swap is a separate act, run " +
            "with both chairs closed.");

        return Record(staged);
    }

    /// <summary>
    /// Puts the staged files in place. Never from inside the process being replaced.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Every destination is probed for a lock before the first byte moves</b>, because the
    /// failure this guards against does not announce itself: a copy over a running binary fails
    /// part-way, half the files are new, and what comes up next is a build that never existed
    /// anywhere. Probing first turns that into a refusal with the locked file named.
    ///
    /// ⚠️ <b>And if a copy fails anyway, everything applied so far goes back before this returns.</b>
    /// The promise this method makes is not that it succeeds; it is that a failure leaves the binary
    /// that was running exactly where it was.
    /// </remarks>
    public PromotionRecord Swap(OperatorAct act)
    {
        if (Waiting() is not { } staged)
        {
            return Record(Refused(
                act.About, act,
                "Nothing is staged, so there is nothing to swap in. A candidate is staged first, and " +
                "that is where the operator agrees to it."));
        }

        // A script written for one candidate is inert once another one is staged, which is what
        // makes leaving swap.cmd lying about harmless.
        Owns(act, staged.CandidateId);

        if (!File.Exists(Path.Combine(StagedDirectory, Marker)))
        {
            return Record(Refused(
                staged.CandidateId, act,
                $"The staged directory has no {Marker} in it, so it is not a build. Half a build is not " +
                "a build, and it is not going into service."));
        }

        var files = InOrder(StagedDirectory);

        if (files.Select(f => Locked(Path.Combine(InstallDirectory, f))).FirstOrDefault(l => l is not null) is { } locked)
        {
            return Record(Refused(
                staged.CandidateId, act,
                $"'{locked}' is locked, which means something is running out of {InstallDirectory}. Both " +
                "chairs and SISYPHOS itself are closed before a swap — this is the only moment the loop " +
                "stops on purpose. Nothing was changed."));
        }

        var applied = new List<string>();

        try
        {
            foreach (var file in files)
            {
                var into = Path.Combine(InstallDirectory, file);
                Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                File.Copy(Path.Combine(StagedDirectory, file), into, overwrite: true);
                applied.Add(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var couldNot = PutBack(applied);

            return Record(new PromotionRecord(
                staged.CandidateId,
                StagedDirectory,
                InstallDirectory,
                PromotionState.Failed,
                $"The swap failed after {applied.Count} file(s) ({e.Message}). " +
                (couldNot.Count == 0
                    ? "Everything it had already applied was put back, so the binary that was running is " +
                      "still the one in place."
                    : "It could NOT put back: " + string.Join(", ", couldNot) +
                      $" — {InstallDirectory} is now a mixture, and the kept copy in {PreviousDirectory} is " +
                      "what to restore by hand."),
                act.What,
                _clock.GetUtcNow()));
        }

        new SelfBuild(paths, _clock).MoveTo(
            staged.CandidateId,
            CandidateState.Promoted,
            $"Swapped into {InstallDirectory}. {act.What} Whether it answers is the next thing measured.");

        return Record(new PromotionRecord(
            staged.CandidateId,
            StagedDirectory,
            InstallDirectory,
            PromotionState.Swapped,
            $"{applied.Count} file(s) are in place. The previous binary is kept in {PreviousDirectory} and " +
            "goes back with no build if this one does not come up.",
            act.What,
            _clock.GetUtcNow()));
    }

    /// <summary>
    /// Puts the kept binary back, with no build anywhere in the path.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>This compiles nothing, fetches nothing and asks git nothing</b>, and that is the
    /// requirement rather than an efficiency: it is reached in the case where the binary just
    /// promoted does not run at all, which is also the case where "build the old one again" is a
    /// plan with no working tool to carry it out. <c>PromotionTests</c> reads the IL to check that
    /// this class never calls the shell, so the property survives whoever edits it next.
    /// </remarks>
    public PromotionRecord RollBack(OperatorAct act)
    {
        if (!CanRollBack)
        {
            return Record(Refused(
                OperatorAct.TheRollback, act,
                $"There is no binary kept in {PreviousDirectory}, so there is nothing to put back. The " +
                "kept copy is taken when a candidate is staged."));
        }

        var files = InOrder(PreviousDirectory);

        if (files.Select(f => Locked(Path.Combine(InstallDirectory, f))).FirstOrDefault(l => l is not null) is { } locked)
        {
            return Record(Refused(
                OperatorAct.TheRollback, act,
                $"'{locked}' is locked, so something is still running out of {InstallDirectory}. Close it " +
                "and roll back again. Nothing was changed."));
        }

        // What is being undone is the last thing that actually went in, not the last thing written
        // down: a refusal in between is a row too, and naming it here would put the wrong candidate
        // in the record of a rollback.
        var wasAbout = All().LastOrDefault(r => r.State is PromotionState.Swapped)?.CandidateId
            ?? OperatorAct.TheRollback;
        var restored = 0;
        var couldNot = new List<string>();

        foreach (var file in files)
        {
            try
            {
                var into = Path.Combine(InstallDirectory, file);
                Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                File.Copy(Path.Combine(PreviousDirectory, file), into, overwrite: true);
                restored++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Carries on rather than stopping at the first stubborn file. A rollback that stops
                // leaves fewer of the old files in place than one that keeps going, and it is how
                // many old files are in place that decides whether the tool starts at all.
                couldNot.Add($"{file} ({e.Message})");
            }
        }

        var record = new PromotionRecord(
            wasAbout,
            PreviousDirectory,
            InstallDirectory,
            couldNot.Count == 0 ? PromotionState.RolledBack : PromotionState.Failed,
            couldNot.Count == 0
                ? $"{restored} file(s) put back from {PreviousDirectory}. No build was needed, which is the " +
                  "point: the case that wants this is the case where nothing runs."
                : $"{restored} file(s) put back, and these would not go: " + string.Join(", ", couldNot),
            act.What,
            _clock.GetUtcNow());

        if (record.State is PromotionState.RolledBack && record.CandidateId != OperatorAct.TheRollback)
        {
            new SelfBuild(paths, _clock).MoveTo(
                record.CandidateId,
                CandidateState.RolledBack,
                $"The previous binary was put back, with no build involved. {act.What}");
        }

        return Record(record);
    }

    /// <summary>
    /// The swap, written out: what would happen, in the order it would happen, as a script.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>SISYPHOS writes this and does not run it, and could not run it if it wanted to</b> —
    /// the swap replaces the directory the running tool serves itself from. So the script drives the
    /// <b>kept</b> copy, which is the one binary on the machine that is known to work and is not
    /// about to be overwritten.
    ///
    /// ⚠️ It carries the operator's sentence, and that is worth saying out loud rather than hiding:
    /// this file is their decision made durable. It is written only by a <see cref="Stage"/> that
    /// already had one, it names exactly one candidate, and <see cref="Swap"/> refuses an act that
    /// is not about whatever is staged now — so a script left lying around after another staging
    /// does nothing at all.
    /// </remarks>
    public string DescribeSwap(PromotionRecord staged)
    {
        var previous = Path.Combine(PreviousDirectory, "sisyphos.exe");
        var seconds = (int)new SelfBuild(paths, _clock).MustAnswerWithin.TotalSeconds;

        return $"""
            @echo off
            rem  SISYPHOS — the swap for candidate {staged.CandidateId}, written {staged.When:u}.
            rem
            rem  SISYPHOS wrote this and did not run it. It cannot: the swap replaces the directory
            rem  the running tool serves itself from, and Windows will not let a process overwrite
            rem  the binary it is running — sometimes loudly, and sometimes by copying half of it.
            rem
            rem  Before running this, both chairs are closed with their handoff notes collected, and
            rem  SISYPHOS itself is closed. This is the only moment the loop stops on purpose.
            rem
            rem  It drives the KEPT copy in {PreviousDirectory}, because that is the one binary here
            rem  that is known to work and is not the one being replaced.

            echo Swapping candidate {staged.CandidateId} into {staged.Into}
            "{previous}" self --swap --i-am-the-operator "{OperatorAct.PhraseFor(staged.CandidateId)}" --root "{paths.RepositoryRoot}"
            if errorlevel 1 goto :nothing_moved

            rem  The new binary now has {seconds} seconds to introduce itself, and answering is not a
            rem  formality: this is the first time these files have ever been run as the tool.
            echo Asking the new binary to introduce itself.
            "{Path.Combine(staged.Into, "sisyphos.exe")}" self --hello --root "{paths.RepositoryRoot}"
            if errorlevel 1 goto :put_it_back

            echo The new binary answered. Re-seat the two chairs from their memory on disk.
            exit /b 0

            :put_it_back
            rem  It did not answer. The previous binary goes back by itself, with no build involved,
            rem  and the cycle becomes a bug with the highest priority.
            echo The new binary did not answer. Putting the previous one back.
            "{previous}" self --rollback --i-am-the-operator "{OperatorAct.PhraseFor(OperatorAct.TheRollback)}" --root "{paths.RepositoryRoot}"
            exit /b 1

            :nothing_moved
            echo The swap refused, and nothing was moved. The binary that was running is still in place.
            exit /b 2
            """;
    }

    /// <summary>What the operator is agreeing to, and what they have to type to agree to it.</summary>
    public string HowToPromote(Candidate candidate) =>
        SelfBuild.WhatPromotionMeans(candidate) +
        Environment.NewLine + Environment.NewLine +
        $"""
        None of that happens on its own. To stage it:

            sisyphos self --promote {candidate.Id} --i-am-the-operator "{OperatorAct.PhraseFor(candidate.Id)}"

        That copies the build beside the running one, keeps what is running in {PreviousDirectory},
        and writes the swap into {SwapScript}. The swap itself is run by you, with both chairs and
        SISYPHOS closed.
        """;

    /// <exception cref="ArgumentException">The act was made about something else.</exception>
    private static void Owns(OperatorAct act, string candidateId)
    {
        if (!string.Equals(act.About, candidateId, StringComparison.Ordinal))
        {
            // Throws rather than returning a refusal: an act applied to a candidate it was not made
            // about is not an operational failure, it is a caller doing something the design says
            // cannot happen — and this one moves binaries.
            throw new ArgumentException(
                $"This act is about '{act.About}', not '{candidateId}'. An operator agrees to one build.",
                nameof(act));
        }
    }

    /// <summary>
    /// The files of a build, with the ones that decide which code runs left until last.
    /// </summary>
    /// <remarks>
    /// The restore covers a half-applied swap either way; the ordering is belt as well as braces. If
    /// this process is killed between two copies, an install whose executables are still the old
    /// ones is one that starts and can be rolled back, and one whose executables are new over old
    /// libraries is one that does neither.
    /// </remarks>
    private static IReadOnlyList<string> InOrder(string root) =>
    [
        .. Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f))
            .OrderBy(f => Path.GetFileName(f).Equals(Marker, StringComparison.OrdinalIgnoreCase) ||
                          Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Undoes a half-applied swap: what was overwritten goes back, what was added goes.</summary>
    /// <returns>The files it could not put back, which is the part the operator has to know.</returns>
    private List<string> PutBack(IEnumerable<string> applied)
    {
        var couldNot = new List<string>();

        foreach (var file in applied)
        {
            var kept = Path.Combine(PreviousDirectory, file);
            var into = Path.Combine(InstallDirectory, file);

            try
            {
                if (File.Exists(kept))
                {
                    File.Copy(kept, into, overwrite: true);
                }
                else
                {
                    // It was not there before the swap, so "back" means gone. Leaving a stray file
                    // from a build that was never in service is how a later reading of this
                    // directory says something untrue about what is running.
                    File.Delete(into);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                couldNot.Add($"{file} ({e.Message})");
            }
        }

        return couldNot;
    }

    /// <summary>Whether something is holding this file, which on Windows means it is running.</summary>
    private static string? Locked(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static void Replace(string from, string to)
    {
        if (Directory.Exists(to))
        {
            Directory.Delete(to, recursive: true);
        }

        CopyTree(from, to);
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);

        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(from))
        {
            CopyTree(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }

    private PromotionRecord Refused(string about, OperatorAct act, string says) =>
        new(about, string.Empty, InstallDirectory, PromotionState.Failed, says, act.What, _clock.GetUtcNow());

    private PromotionRecord Record(PromotionRecord record)
    {
        Directory.CreateDirectory(PromotionRoot);
        File.WriteAllText(Ledger, JsonSerializer.Serialize(All().Append(record).TakeLast(50).ToList(), Json));
        return record;
    }
}
