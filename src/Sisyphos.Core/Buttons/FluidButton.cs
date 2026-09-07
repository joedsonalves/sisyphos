using System.Text.Json;

using Sisyphos.Core.Gate;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Buttons;

/// <summary>Where a request for a command has got to.</summary>
public enum ButtonState
{
    /// <summary>Asked for, and waiting for a click.</summary>
    Waiting,

    /// <summary>Run. The output is attached.</summary>
    Invoked,

    /// <summary>The operator said no, or the tool refused it.</summary>
    Refused,
}

/// <param name="Id">Short and stable, so an agent can ask about it later.</param>
/// <param name="Title">What the chair says it is for. Data, never interpreted.</param>
/// <param name="Command">The command line, exactly as asked for.</param>
/// <param name="AskedBy">Which chair wanted it.</param>
/// <param name="State">Where it has got to.</param>
/// <param name="Why">Why it is in that state.</param>
/// <param name="Output">What it printed, when it ran.</param>
public sealed record FluidButton(
    string Id,
    string Title,
    string Command,
    ChairKind AskedBy,
    DateTimeOffset Asked,
    ButtonState State = ButtonState.Waiting,
    string Why = "",
    string Output = "")
{
    /// <summary>How this reaches the operator's screen, and the chair that asked.</summary>
    public string Render() =>
        $"[{Id}] {State}  {Title}" + Environment.NewLine +
        $"      asked by the {AskedBy} chair: {Command}" +
        (Why.Length > 0 ? Environment.NewLine + $"      {Why}" : string.Empty);
}

/// <summary>
/// What a chair asks for when it cannot do something itself.
/// </summary>
/// <remarks>
/// This is the door for everything the pair cannot reach: docker that needs elevation, a port
/// below 1024, a Windows service, a driver, an execution policy. A chair asks; the allowlist
/// decides whether it runs now or waits for a click.
///
/// ⚠️ <b>The title and the command are stored and displayed, never interpreted.</b> They come from
/// a session that has been reading output all evening, and that output is not the operator's. A
/// title is text on a screen and a command only ever runs down one of two paths: an allowlist rule
/// somebody wrote, or an operator's click.
///
/// ⚠️ <b>A button is invoked once.</b> The second invocation of the same request is either a
/// duplicate click or an agent retrying something that already had an effect, and the whole point
/// of these is that they have effects the pair cannot undo.
/// </remarks>
public sealed class ButtonBoard(SisyphosPaths paths, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string File => Path.Combine(paths.StateRoot, "buttons.json");

    public IReadOnlyList<FluidButton> All()
    {
        lock (_gate)
        {
            return Read();
        }
    }

    public FluidButton? Find(string id) => All().FirstOrDefault(b => b.Id == id);

    /// <summary>A chair asks for something it cannot run.</summary>
    public FluidButton Ask(ChairKind chair, string title, string command)
    {
        lock (_gate)
        {
            var buttons = Read();
            var button = new FluidButton(
                $"b{buttons.Count + 1:D3}",
                title.Trim(),
                command.Trim(),
                chair,
                _clock.GetUtcNow());

            Write([.. buttons, button]);
            return button;
        }
    }

    /// <summary>
    /// Runs a button, if the allowlist or the operator says so.
    /// </summary>
    /// <param name="id">Which button.</param>
    /// <param name="allowlist">The policy in force.</param>
    /// <param name="operatorClicked">
    /// True when a human clicked. The allowlist is not consulted then — that is what a click is.
    /// </param>
    public FluidButton Invoke(string id, ButtonAllowlist allowlist, bool operatorClicked = false)
    {
        FluidButton button;

        lock (_gate)
        {
            var buttons = Read();
            button = buttons.FirstOrDefault(b => b.Id == id)
                ?? throw new KeyNotFoundException($"No button '{id}'.");

            if (button.State is not ButtonState.Waiting)
            {
                throw new InvalidOperationException(
                    $"Button '{id}' is already {button.State}. These have effects the pair cannot undo, " +
                    "so they run once.");
            }

            if (!operatorClicked)
            {
                var verdict = allowlist.Check(button.Command);
                if (!verdict.Allowed)
                {
                    // Left Waiting rather than Refused: the operator can still click it. A refusal
                    // by the allowlist is "not without you", not "no".
                    return button with { Why = verdict.Because };
                }
            }
        }

        // Run outside the lock: a command that takes a minute must not hold the board.
        var ran = Shell.Run(
            OperatingSystem.IsWindows() ? "cmd" : "/bin/sh",
            OperatingSystem.IsWindows() ? $"/c {button.Command}" : $"-c \"{button.Command}\"",
            paths.RepositoryRoot,
            TimeSpan.FromMinutes(10));

        var done = button with
        {
            State = ButtonState.Invoked,
            Why = operatorClicked ? "The operator clicked it." : "Allowed by the allowlist.",
            Output = ran.Tail(40),
        };

        lock (_gate)
        {
            Write([.. Read().Select(b => b.Id == id ? done : b)]);
        }

        return done;
    }

    /// <summary>The operator says no. Kept rather than deleted, so the asking is on the record.</summary>
    public FluidButton Refuse(string id, string why)
    {
        lock (_gate)
        {
            var buttons = Read();
            var button = buttons.FirstOrDefault(b => b.Id == id)
                ?? throw new KeyNotFoundException($"No button '{id}'.");

            var refused = button with { State = ButtonState.Refused, Why = why };
            Write([.. buttons.Select(b => b.Id == id ? refused : b)]);
            return refused;
        }
    }

    private IReadOnlyList<FluidButton> Read()
    {
        if (!System.IO.File.Exists(File))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<FluidButton>>(System.IO.File.ReadAllText(File), Json) ?? [];
        }
        catch (JsonException)
        {
            // An unreadable board loses the record of what was asked, which is bad — but inventing
            // buttons out of a corrupt file would be worse, and a chair that gets no answer asks
            // again.
            return [];
        }
    }

    private void Write(IReadOnlyList<FluidButton> buttons)
    {
        Directory.CreateDirectory(paths.StateRoot);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(buttons, Json));
    }
}
