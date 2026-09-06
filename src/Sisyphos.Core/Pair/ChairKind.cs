namespace Sisyphos.Core.Pair;

/// <summary>
/// The two seats. Always two, always one of each.
/// </summary>
/// <remarks>
/// A chair is not a session. The chair is permanent and is what the other side talks to; the
/// session filling it is disposable and is replaced when it hits its context ceiling. Every
/// message, verdict and mission is addressed to a <see cref="ChairKind"/>, never to a session id,
/// so that a handoff on one side is invisible to the other.
/// </remarks>
public enum ChairKind
{
    Supervisor,
    Worker,
}
