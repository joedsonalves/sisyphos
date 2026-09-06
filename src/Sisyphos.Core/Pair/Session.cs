namespace Sisyphos.Core.Pair;

/// <summary>
/// One <c>claude --dangerously-skip-permissions</c> process in one terminal window.
/// </summary>
/// <param name="Id">Stable across the session's life. Appears in the window title.</param>
/// <param name="Chair">Which seat this session is filling.</param>
/// <param name="Ordinal">1 for the first session in the chair, 2 for its successor, and so on.</param>
/// <remarks>
/// ⚠️ There is no window handle here, and that is the point rather than an omission. Core has to
/// run in a test with no display, so everything that knows about HWNDs lives in
/// <c>Sisyphos.Windows</c> and is joined to this record by <see cref="Id"/>.
///
/// The probe measured why a handle would not have helped anyway: <c>wt.exe -w new</c> hands the
/// window to a <c>WindowsTerminal.exe</c> that was already running, so a process id identifies
/// neither the chair nor even a window SISYPHOS is allowed to kill.
/// </remarks>
public sealed record Session(
    string Id,
    ChairKind Chair,
    int Ordinal,
    DateTimeOffset StartedAt)
{
    public SessionState State { get; init; } = SessionState.Live;

    public DateTimeOffset? RetiredAt { get; init; }

    /// <summary>What the window title says, and therefore how the chair is found on screen.</summary>
    /// <remarks>
    /// ⚠️ Title text is the only part of the launch command line that can carry text from outside,
    /// and the shell that receives it has no escape worth trusting. It is composed here from a
    /// chair name and an integer — both of which SISYPHOS owns — precisely so no caller is ever
    /// tempted to pass a string through.
    ///
    /// ⚠️ Plain ASCII, deliberately. The operator's interface is allowed a middle dot; this string
    /// is not, because it is retyped by <c>cmd.exe</c>, read back out of a window title, and
    /// compared character by character to find the chair. A decorative character in an identifier
    /// that crosses a console code page is a bug waiting for a machine with a different one.
    /// </remarks>
    public string WindowTitle => $"SISYPHOS {Chair} #{Ordinal}";
}
