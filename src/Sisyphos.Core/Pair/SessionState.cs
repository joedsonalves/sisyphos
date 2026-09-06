namespace Sisyphos.Core.Pair;

/// <summary>Where a session is in its own short life.</summary>
public enum SessionState
{
    /// <summary>The window is open and the session is taking turns.</summary>
    Live,

    /// <summary>It hit the ceiling and is writing its handoff. It takes no new turn.</summary>
    HandingOff,

    /// <summary>It is gone. Its successor holds the chair.</summary>
    Retired,
}
