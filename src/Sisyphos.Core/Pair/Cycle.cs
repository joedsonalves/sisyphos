namespace Sisyphos.Core.Pair;

/// <summary>
/// A worker turn and the supervisor turn that judged it. The unit the project is made of.
/// </summary>
/// <remarks>
/// A read model, assembled from the closed turns rather than stored. The turns are the record;
/// a cycle is a way of reading them, and keeping it derived means the two can never disagree
/// about what happened.
///
/// Either half can be null while the cycle is still running, and the worker half can be null for
/// good — a supervisor may open a cycle to send a correction that the worker never answered.
/// </remarks>
public sealed record Cycle(int Number, Turn? WorkerTurn, Turn? SupervisorTurn)
{
    /// <summary>True once both chairs have closed their turn in this cycle.</summary>
    public bool IsComplete => WorkerTurn is { State: TurnState.Closed } &&
                              SupervisorTurn is { State: TurnState.Closed };
}
