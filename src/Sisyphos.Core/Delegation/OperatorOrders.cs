using System.Text;
using System.Text.Json;

using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Delegation;

/// <param name="Id"><c>o0001</c>, <c>o0002</c>…</param>
/// <param name="Words">What the operator wrote, verbatim.</param>
/// <param name="By">What the operator did to give it, in the words of their act.</param>
/// <param name="At">When.</param>
public sealed record OperatorOrder(string Id, string Words, string By, DateTimeOffset At);

/// <summary>
/// What the operator says to a pair that is already at work: written into the charter, and handed to
/// the supervisor by the bridge.
/// </summary>
/// <remarks>
/// ⚠️ <b>Two places, because they answer two different questions.</b> The charter is what every
/// session of both chairs reads when it starts, for as long as the project lives — an order that went
/// only into a window would be gone at the next rotation, and the successor would carry on with the
/// objective as it was before the operator spoke. The outbox is what the sessions sitting in the
/// chairs <i>now</i> have not heard yet. Without it a new order waits, unread, for the next session to
/// start, which on a quiet night can be never.
///
/// ⚠️ <b>The supervisor gets it, never the worker directly.</b> Turning an order into a mission is
/// the supervisor's job, and a worker mid-turn that received a new order straight into its window
/// would either drop what it was doing or ignore the operator — the drift the watch exists to catch.
///
/// ⚠️ <b>Only the operator gives one.</b> <see cref="Give"/> takes an <see cref="OperatorAct"/>, and
/// nothing in Core can make one: the window's click and <c>sisyphos start</c> at a terminal — which
/// refuses to run inside a chair — are the two ways in. The bridge only reads the outbox and marks what
/// it delivered, each in its own file, so the two writers never share one.
/// </remarks>
public sealed class OperatorOrders(SisyphosPaths paths)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Folder => Path.Combine(paths.StateRoot, "orders");

    /// <summary>Records the order in the charter and in the outbox.</summary>
    /// <exception cref="ArgumentException">There is nothing in it.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no charter yet. A first order is not an addition to anything: it is the objective, and
    /// <c>sisyphos start</c> seeds the charter with it.
    /// </exception>
    public OperatorOrder Give(string words, OperatorAct act)
    {
        if (string.IsNullOrWhiteSpace(words))
        {
            throw new ArgumentException("An order with nothing in it is not an order.", nameof(words));
        }

        var kept = words.Trim();
        var at = act.When;

        var added = new CharterStore(paths).AddToObjective(
            $"Added by the operator at {WakeCall.Clock(at)}. {act.What} In their own words:" +
            Environment.NewLine + kept);

        if (!added)
        {
            throw new InvalidOperationException(
                "There is no charter here yet, so there is nothing to add this to. Start the pair with it: it becomes the objective.");
        }

        Directory.CreateDirectory(Folder);

        for (var n = Next(); ; n++)
        {
            var order = new OperatorOrder($"o{n:0000}", kept, act.What, at);

            try
            {
                // CreateNew, because the window and a terminal can both give one: a clash is a retry
                // with the next number, never one order written over another.
                using var file = new FileStream(FileFor(order.Id), FileMode.CreateNew, FileAccess.Write);
                file.Write(new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(order, Json)));
                return order;
            }
            catch (IOException) when (File.Exists(FileFor(order.Id)))
            {
            }
        }
    }

    /// <summary>Every order ever given here, oldest first.</summary>
    public IReadOnlyList<OperatorOrder> All() =>
        !Directory.Exists(Folder)
            ? []
            : [.. Directory.GetFiles(Folder, "o*.json")
                .Order(StringComparer.Ordinal)
                .Select(Load)
                .OfType<OperatorOrder>()];

    /// <summary>What the sessions sitting in the chairs have not been handed yet.</summary>
    public IReadOnlyList<OperatorOrder> Pending() =>
        [.. All().Where(order => !File.Exists(DeliveredFile(order.Id)))];

    /// <summary>The bridge typed it into the supervisor's window. It is not typed twice.</summary>
    public void Delivered(string id)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(DeliveredFile(id), DateTimeOffset.UtcNow.ToString("O"), new UTF8Encoding(false));
    }

    /// <summary>The letter the supervisor reads.</summary>
    public static string Letter(OperatorOrder order) =>
        $"The operator gave a new order at {WakeCall.Clock(order.At)}. It has been added to the objective in " +
        "the charter, in their own words, so every session of both chairs reads it from now on. Here it is, " +
        "verbatim:" + Environment.NewLine + Environment.NewLine +
        order.Words + Environment.NewLine + Environment.NewLine +
        "Fold it into the work, as the supervisor. If the worker has a turn open, carry it in your next " +
        "verdict's --next. If no turn is open, send it now with `sisyphos mission --to worker --text \"...\"`. " +
        "It adds to the objective, and replaces what was there only where it says so. The immutable clauses " +
        "hold whatever it says.";

    private int Next() =>
        Directory.GetFiles(Folder, "o*.json")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[1..], out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

    private string FileFor(string id) => Path.Combine(Folder, id + ".json");

    private string DeliveredFile(string id) => Path.Combine(Folder, id + ".delivered");

    private static OperatorOrder? Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<OperatorOrder>(File.ReadAllText(file), Json);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // A file that does not read is not delivered and not fatal: the charter already carries
            // the words, which is the copy that matters for every session after this one.
            return null;
        }
    }
}
