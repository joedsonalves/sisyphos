using System.Text.Json;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Reflexive;

/// <summary>Where a candidate build of SISYPHOS itself has got to.</summary>
public enum CandidateState
{
    /// <summary>Built and gated in a worktree. Never yet run as the tool.</summary>
    Proved,

    /// <summary>The gate failed in the worktree. Nothing was promoted and nothing was risked.</summary>
    Failed,

    /// <summary>Waiting for the operator's click. Where every candidate stops, in this version.</summary>
    WaitingForAClick,

    /// <summary>Swapped in and it answered. This is the running tool now.</summary>
    Promoted,

    /// <summary>Swapped in, did not answer in time, and the previous binary was put back.</summary>
    RolledBack,

    /// <summary>
    /// The operator staged it: copied beside the running copy, with the running one kept. Still not
    /// in service — the swap is a separate act, run with both chairs closed.
    /// </summary>
    /// <remarks>
    /// ⚠️ Appended rather than put in its logical place next to <see cref="WaitingForAClick"/>,
    /// because these are serialised as numbers and the ledger on disk outlives the build that wrote
    /// it. Inserting a value in the middle would silently re-read every candidate ever recorded as
    /// the state after the one it actually reached.
    /// </remarks>
    Staged,
}

/// <param name="Id">Names the candidate in the log and in the button.</param>
/// <param name="Worktree">Where it was built, which is never the copy that is running.</param>
/// <param name="Commit">What was built.</param>
/// <param name="State">Where it got to.</param>
/// <param name="Says">What happened, in words.</param>
public sealed record Candidate(
    string Id,
    string Worktree,
    string Commit,
    CandidateState State,
    string Says,
    DateTimeOffset When);

/// <summary>
/// SISYPHOS working on SISYPHOS, and the physical problem that makes it different.
/// </summary>
/// <remarks>
/// The operator asked for it: <i>"o intuito é a ferramenta conseguir criar e/ou melhorar e/ou
/// aperfeiçoar o que já existe por conta própria. Inclusive até si próprio."</i>
///
/// ⚠️ <b>The obstacle is physical, not philosophical: you cannot compile over the executable that
/// is holding the two windows and the loop.</b> Windows locks the DLL, the copy fails, and
/// sometimes it fails quietly and you run yesterday's code believing it is today's. In RolloutLoud
/// that is a note telling a human to kill the process first. Here the human is asleep, so it has to
/// be a shape rather than a warning — and this class is that shape.
///
/// <b>Work happens in a worktree.</b> Never in the copy that is running. The gate runs in there,
/// against that checkout, with its own build output, so nothing the candidate does can touch the
/// binary currently holding the pair.
///
/// ⚠️ <b>Promotion is the only moment the loop stops.</b> A few seconds, scheduled, with state on
/// disk. A loop that never stops and also changes its own engine in flight is one that loses itself
/// once and does not come back.
///
/// ⚠️ <b>And the pair does not promote itself.</b> Every candidate this class produces stops at
/// <see cref="CandidateState.WaitingForAClick"/>, and nothing here can move it past that: putting
/// one into service and taking it back out are <see cref="Promotion"/>, and every method there
/// needs an <see cref="OperatorAct"/> that nothing in this assembly can make. That is not missing
/// authorisation — the operator gave it — it is that the first time this goes wrong, it goes wrong
/// by deleting the thing that would have fixed it.
/// </remarks>
public sealed class SelfBuild(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>How long a promoted build has to introduce itself before it is rolled back.</summary>
    /// <remarks>
    /// Generous, because a cold start after a swap is genuinely slower than a warm one, and rolling
    /// back a healthy build teaches the operator that promotion does not work.
    /// </remarks>
    public TimeSpan MustAnswerWithin { get; init; } = TimeSpan.FromSeconds(90);

    private string Ledger => Path.Combine(paths.StateRoot, "candidates.json");

    public string WorktreeRoot => Path.Combine(paths.StateRoot, "worktrees");

    public IReadOnlyList<Candidate> All()
    {
        if (!File.Exists(Ledger))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<Candidate>>(File.ReadAllText(Ledger), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Whether this project is the tool itself, and so whether any of this applies.</summary>
    /// <remarks>
    /// Asked by looking for this codebase rather than by comparing paths, because the operator can
    /// clone SISYPHOS anywhere and point the tool at the clone — which is exactly the reflexive case
    /// and would be missed by a path comparison.
    /// </remarks>
    public bool ThisIsTheToolItself() =>
        File.Exists(Path.Combine(paths.RepositoryRoot, "Sisyphos.slnx")) &&
        Directory.Exists(Path.Combine(paths.RepositoryRoot, "src", "Sisyphos.Core"));

    /// <summary>
    /// Builds and gates a candidate in a worktree, and never touches the running copy.
    /// </summary>
    /// <remarks>
    /// The worktree is made from the current HEAD of the running checkout, so the candidate is
    /// exactly what is committed — not what happens to be on disk. A candidate built from a dirty
    /// tree is a candidate nobody can reproduce, and reproducing it is the only thing that makes a
    /// rollback meaningful.
    /// </remarks>
    public Candidate Prove()
    {
        var id = $"c{_clock.GetUtcNow():yyyyMMdd-HHmmss}";
        var worktree = Path.Combine(WorktreeRoot, id);

        if (!ThisIsTheToolItself())
        {
            return Record(new Candidate(
                id,
                worktree,
                string.Empty,
                CandidateState.Failed,
                "This project is not SISYPHOS, so there is no self-build to do here.",
                _clock.GetUtcNow()));
        }

        Directory.CreateDirectory(WorktreeRoot);

        var head = Git("rev-parse HEAD").Trim();
        var added = Shell.Run("git", $"worktree add --detach \"{worktree}\" {head}", paths.RepositoryRoot, TimeSpan.FromMinutes(5));

        if (!added.Ok)
        {
            return Record(new Candidate(
                id, worktree, head, CandidateState.Failed,
                "The worktree could not be created, so nothing was built: " + added.Tail(4),
                _clock.GetUtcNow()));
        }

        // ⚠️ The gate runs THERE. Same steps, different checkout, its own build output — so nothing
        // the candidate compiles can land on the binary currently holding the pair.
        var reading = new MachineGate(new SisyphosPaths(worktree), _clock).Run();

        if (!reading.MeasuredAnything || !reading.Passed)
        {
            Shell.Run("git", $"worktree remove --force \"{worktree}\"", paths.RepositoryRoot, TimeSpan.FromMinutes(2));

            return Record(new Candidate(
                id, worktree, head, CandidateState.Failed,
                "The gate did not pass in the worktree, so there is no candidate. Nothing was risked: " +
                string.Join(", ", reading.Failures.Select(f => f.Step.Name)),
                _clock.GetUtcNow()));
        }

        return Record(new Candidate(
            id,
            worktree,
            head,
            CandidateState.WaitingForAClick,
            $"Built and gated at {head[..Math.Min(7, head.Length)]} in a worktree. It is not promoted, and it will not " +
            "promote itself: the first time this goes wrong it goes wrong by deleting the thing that " +
            "would have fixed it. The operator clicks.",
            _clock.GetUtcNow()));
    }

    /// <summary>
    /// Moves a candidate's row after something happened to it on disk.
    /// </summary>
    /// <remarks>
    /// ⚠️ <c>internal</c>, and it is the whole reason this is not public: the only caller is
    /// <see cref="Promotion"/>, and it calls this <b>after</b> a file copy it has just done. A
    /// public way to write <see cref="CandidateState.Promoted"/> into the ledger would be a way for
    /// a CLI verb — and so for a chair — to put a stamp on a promotion that never happened, which is
    /// the exact failure the first rule of this project exists to prevent, only with the tool's own
    /// name on the lie instead of an agent's.
    /// </remarks>
    internal Candidate MoveTo(string id, CandidateState state, string says)
    {
        if (All().FirstOrDefault(c => c.Id == id) is not { } candidate)
        {
            throw new KeyNotFoundException($"No candidate '{id}' to move to {state}.");
        }

        return Record(candidate with { State = state, Says = says, When = _clock.GetUtcNow() });
    }

    /// <summary>Throws away a candidate and its worktree.</summary>
    public void Discard(string id)
    {
        if (All().FirstOrDefault(c => c.Id == id) is not { } candidate)
        {
            return;
        }

        Shell.Run("git", $"worktree remove --force \"{candidate.Worktree}\"", paths.RepositoryRoot, TimeSpan.FromMinutes(2));
        Save([.. All().Where(c => c.Id != id)]);
    }

    /// <summary>
    /// What the operator is told when a candidate is waiting, and what promoting it would involve.
    /// </summary>
    /// <remarks>
    /// Written out rather than hidden behind a button, because the operator is agreeing to the only
    /// moment in the design where the loop deliberately stops.
    /// </remarks>
    public static string WhatPromotionMeans(Candidate candidate) =>
        $"""
        Candidate {candidate.Id} is built and gated at {candidate.Commit}.

        Promoting it means, in this order:
          1. both chairs are closed, with their handoff notes collected first
          2. the binary is swapped for the one built in {candidate.Worktree}
          3. SISYPHOS starts again and has to introduce itself and pass its own self-test
          4. the two chairs are re-seated from their memory on disk
          5. if it does not answer in time, the previous binary goes back by itself and the
             cycle becomes a bug with the highest priority

        This is the only moment the loop stops on purpose. A few seconds, with the state on disk.
        """;

    private Candidate Record(Candidate candidate)
    {
        Save([.. All().Where(c => c.Id != candidate.Id), candidate]);
        return candidate;
    }

    private void Save(IReadOnlyList<Candidate> candidates)
    {
        Directory.CreateDirectory(paths.StateRoot);
        File.WriteAllText(Ledger, JsonSerializer.Serialize(candidates.TakeLast(50).ToList(), Json));
    }

    private string Git(string arguments) =>
        Shell.Run("git", arguments, paths.RepositoryRoot, TimeSpan.FromMinutes(2)) is { Ok: true } ran
            ? ran.Output
            : string.Empty;
}
