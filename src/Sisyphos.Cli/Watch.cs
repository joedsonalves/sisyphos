using System.Text;
using System.Text.Json;

using Sisyphos.Core.Bridge;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Cli;

/// <summary>
/// The operator's live view: who is working, on which model, for how long.
/// </summary>
/// <remarks>
/// ⚠️ <b>It costs nothing to run.</b> Every value on this screen was watched by the tool or told to
/// it by the tool — process, disk, gate, clock. Not one of them is obtained by asking a chair what
/// it is doing, because asking costs a turn and watching costs zero. That is the second rule of the
/// project, on screen.
///
/// ⚠️ <b>The model line says "asked" on purpose.</b> A chair's model is changed by typing
/// <c>/model</c> into its window, and the operator can type there too. What is shown is the last
/// thing SISYPHOS asked for, not a reading — and a display that dropped that word would be a
/// confident lie the first time somebody switches by hand.
/// </remarks>
internal static class Watch
{
    public static int Run(SisyphosPaths paths, TimeSpan every)
    {
        if (BridgeClient.Find(paths) is not { } bridge)
        {
            Console.Error.WriteLine("No SISYPHOS is running here. Start one with `sisyphos serve`.");
            return 2;
        }

        using var stop = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Set();
        };

        Console.WriteLine("Watching. Ctrl+C to stop.");

        while (!stop.IsSet)
        {
            var reply = bridge.Get("state");

            // ⚠️ Console.Clear() throws when output is redirected — "the handle is invalid" — and
            // this is exactly the thing somebody pipes into head or tees to a file. Crashing the
            // live view because nobody was watching it interactively would be the silliest possible
            // failure for a screen whose whole job is to keep the operator informed.
            try
            {
                Console.Clear();
            }
            catch (IOException)
            {
                Console.WriteLine();
                Console.WriteLine(new string('=', 78));
            }

            Console.WriteLine(reply.Ok ? Render(reply.Body) : $"The bridge did not answer:{Environment.NewLine}{reply.Body}");

            stop.Wait(every);
        }

        return 0;
    }

    private static string Render(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var screen = new StringBuilder();

            screen.AppendLine($"SISYPHOS · {Text(root, "root")}");
            screen.AppendLine($"cycle {Text(root, "cycle")}   ·   {DateTime.Now:HH:mm:ss}");
            screen.AppendLine(new string('─', 78));

            // The stop goes first and loudest: it is the operator's own act, and the one state in
            // which nothing on the rest of this screen is going to change by itself.
            if (root.TryGetProperty("stopped", out var stopped) && stopped.ValueKind is JsonValueKind.Object)
            {
                screen.AppendLine($"⏹  STOPPED by {Text(stopped, "by")} at {Text(stopped, "at")}");
                screen.AppendLine($"   {Text(stopped, "why")}");
                screen.AppendLine("   Only the operator starts it again: sisyphos go --i-am-the-operator \"yes, resume the pair\"");
                screen.AppendLine();
            }

            if (root.TryGetProperty("parked", out var parked) && parked.GetBoolean())
            {
                screen.AppendLine($"⏸  PARKED on the allowance ({Text(root, "parkedKind")}) until {Text(root, "parkedUntil")}");
                screen.AppendLine("   Nothing failed. The meter ran out.");
                screen.AppendLine();
            }

            // ⚠️ Unpushed commits get their own line on the screen, because clause I2 is the one
            // the operator's ability to undo anything rests on. Work that never left the machine is
            // work that cannot be restored from the pushes.
            if (root.TryGetProperty("unpushed", out var unpushed) &&
                unpushed.ValueKind is JsonValueKind.Number &&
                unpushed.GetInt32() > 0)
            {
                screen.AppendLine($"⚠  {unpushed.GetInt32()} commit(s) have NOT left this machine. `sisyphos journal --push`");
                screen.AppendLine();
            }

            // A held mission is the loop waiting on purpose, and it gets its own line: without it the
            // screen shows an idle worker with no turn, which reads exactly like a loop that stopped.
            if (Text(root, "heldMission") is { Length: > 0 } heldAt)
            {
                screen.AppendLine($"⏰  the supervisor's next mission is held until {heldAt}");
                screen.AppendLine();
            }

            if (root.TryGetProperty("rotating", out var rotating) && rotating.ValueKind is JsonValueKind.String)
            {
                screen.AppendLine($"↻  the {rotating.GetString()} chair is handing off");
                screen.AppendLine();
            }

            foreach (var chair in root.GetProperty("chairs").EnumerateArray())
            {
                var turn = Text(chair, "turn");
                var working = Text(chair, "workingFor");

                screen.AppendLine($"{Text(chair, "chair"),-11} {Text(chair, "session"),-14} model asked: {Text(chair, "modelAsked"),-20}");
                screen.AppendLine(
                    turn.Length == 0
                        ? $"{string.Empty,-11} idle — no turn open"
                        : $"{string.Empty,-11} ▶ {turn} · working {working}");

                if (Text(chair, "asleepUntil") is { Length: > 0 } asleep)
                {
                    screen.AppendLine($"{string.Empty,-11} ☾ asleep until {asleep}");
                }

                if (Text(chair, "rhythm") is { Length: > 0 } rhythm)
                {
                    screen.AppendLine($"{string.Empty,-11} ⟳ {rhythm}");
                }
                screen.AppendLine($"{string.Empty,-11} {Text(chair, "window")}");
                screen.AppendLine();
            }

            if (root.TryGetProperty("lastTurn", out var last) && last.ValueKind is JsonValueKind.Object)
            {
                screen.AppendLine(new string('─', 78));
                screen.AppendLine($"last turn  {Text(last, "turn")} ({Text(last, "chair")})");
                screen.AppendLine($"gate       {Text(last, "gate")}");
                screen.AppendLine($"triage     floor {Text(last, "floor")} · supervisor spent {Text(last, "rungUsed")}");

                var flags = last.TryGetProperty("flags", out var f)
                    ? string.Join(", ", f.EnumerateArray().Select(x => x.GetString()))
                    : string.Empty;

                if (flags.Length > 0)
                {
                    screen.AppendLine($"flags      {flags}");
                }
            }

            screen.AppendLine();
            screen.AppendLine("Everything above was measured or recorded by the tool. Nothing here cost a token.");

            return screen.ToString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // A screen that cannot be drawn shows the raw answer rather than nothing: the operator
            // is watching this to find out what is happening, and "could not render" is the one
            // message that helps least.
            return json;
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                _ => value.ToString(),
            }
            : string.Empty;
}
