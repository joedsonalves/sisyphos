using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;

namespace Sisyphos.Core.Timing;

/// <summary>What kind of wake an alarm is.</summary>
public enum AlarmKind
{
    /// <summary>A chair put itself to sleep until a moment. One per chair; a new one replaces it.</summary>
    Nap,

    /// <summary>A chair asked to be woken on every close, or every so often, until it says stop.</summary>
    Cadence,

    /// <summary>The supervisor's verdict and next mission, held until a moment it chose.</summary>
    HeldMission,

    /// <summary>
    /// A letter kept for a chair because it could not be delivered yet — the pair was stopped. Due at
    /// once, so the only thing holding it is whatever holds the clock.
    /// </summary>
    HeldLetter,
}

/// <param name="Id">a0001, a0002…, for the log and for the operator.</param>
/// <param name="Chair">Whose window the wake is typed into.</param>
/// <param name="At">When it fires, in UTC. For a candle, the close plus the settle.</param>
/// <param name="Why">What the chair said it will do when woken. Its own words, and data.</param>
/// <param name="SetBy">The session that asked.</param>
/// <param name="Frame">The candle, by name, when the wake is for one.</param>
/// <param name="Every">The rhythm, when the wake is a fixed interval.</param>
/// <param name="Settle">How long after the close the wake lands; negative is before.</param>
/// <param name="Offset">The exchange's offset from UTC, for where its candles are cut.</param>
/// <param name="Letter">For a held mission, the verdict exactly as it will be delivered.</param>
/// <param name="About">The turn this belongs to: the one in flight for a nap, the one judged for a hold.</param>
/// <param name="Attempts">How many times delivery was tried and found no window to type into.</param>
/// <param name="Retrying">
/// True for a one-off second try of an earlier firing. Never re-armed, never counted as the chair's
/// nap or rhythm — otherwise a failed tick of a rhythm would come back as a second rhythm.
/// </param>
/// <param name="LetterFrom">For a kept letter, the chair it is about, so it is labelled as it would have been.</param>
public sealed record Alarm(
    string Id,
    ChairKind Chair,
    AlarmKind Kind,
    DateTimeOffset At,
    string Why,
    DateTimeOffset SetAt,
    string SetBy,
    string? Frame = null,
    TimeSpan? Every = null,
    TimeSpan Settle = default,
    TimeSpan Offset = default,
    string? Letter = null,
    string? About = null,
    int Attempts = 0,
    bool Retrying = false,
    ChairKind? LetterFrom = null)
{
    /// <summary>The rule this alarm was made from, rebuilt from what was stored.</summary>
    [JsonIgnore]
    public WakeRule Rule =>
        Frame is { } frame ? WakeRule.OnClose(Timeframe.Parse(frame), Settle, Offset)
        : Every is { } every ? WakeRule.Each(every)
        : WakeRule.At(At);

    /// <summary>The candle close this wake is for, when it is for one.</summary>
    [JsonIgnore]
    public DateTimeOffset? Close => Frame is null ? null : At - Settle;
}

/// <param name="Chair">Who is being woken.</param>
/// <param name="Alarms">Everything that came due for that chair at once. One call, never several.</param>
/// <param name="Now">When the tool found them due.</param>
public sealed record Wake(ChairKind Chair, IReadOnlyList<Alarm> Alarms, DateTimeOffset Now)
{
    public Alarm? Held => Alarms.FirstOrDefault(a => a.Kind is AlarmKind.HeldMission);
}

/// <summary>
/// The pair's alarm clock: a chair sleeps for nothing, and the tool wakes it when it asked.
/// </summary>
/// <remarks>
/// ⚠️ <b>Asleep costs zero, and that is the whole feature.</b> A chair that waits at its prompt for
/// an hourly candle either polls — a turn every few minutes to learn that it is not time yet — or
/// stops, and then nothing ever starts it again, because a session cannot wake itself. The first
/// burns the allowance on nothing; the second ends the night. The tool is the only thing awake, so
/// the tool keeps the time.
///
/// ⚠️ <b>On disk, for the same reason the quota park is.</b> This project's own build rule kills the
/// process, and so does a power cut. An alarm held in memory is a chair asleep for ever after a
/// restart, with every instrument saying it chose to be.
///
/// ⚠️ <b>A rhythm survives a chair forgetting.</b> A nap is one call, and a chair that finishes its
/// work and simply stops — without asking to be woken — has no nap. A cadence keeps calling it on
/// every close regardless, so forgetting costs one period and never the night.
///
/// Only the bridge writes here. Everything else — the window, the CLI, the watch — reads, and the
/// file is replaced whole on every write so a reader never sees half of one.
/// </remarks>
public sealed class AlarmClock(SisyphosPaths paths, TimeProvider? clock = null)
{
    /// <summary>Tries with no window to type into before a wake is written off as lost.</summary>
    public const int GiveUpAfter = 10;

    /// <summary>How long to wait before trying a wake again when there was no window for it.</summary>
    public static TimeSpan Retry { get; } = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string File => Path.Combine(paths.StateRoot, "alarms.json");

    /// <summary>One line per thing the clock did, for the morning and for anybody measuring it.</summary>
    public string LogFile => Path.Combine(paths.StateRoot, "clock.log");

    public IReadOnlyList<Alarm> All()
    {
        lock (_gate)
        {
            return Load().Alarms;
        }
    }

    /// <summary>The chair's pending nap, if it asked for one.</summary>
    public Alarm? NapOf(ChairKind chair) =>
        All().FirstOrDefault(a => a.Chair == chair && a.Kind is AlarmKind.Nap && !a.Retrying);

    /// <summary>The chair's standing rhythm, if it has one.</summary>
    public Alarm? CadenceOf(ChairKind chair) =>
        All().FirstOrDefault(a => a.Chair == chair && a.Kind is AlarmKind.Cadence && !a.Retrying);

    /// <summary>The verdict being held for the worker, if there is one.</summary>
    public Alarm? Held() => All().FirstOrDefault(a => a.Kind is AlarmKind.HeldMission);

    /// <summary>Letters kept for chairs while the pair was stopped, oldest first.</summary>
    public IReadOnlyList<Alarm> Kept() => [.. All().Where(a => a.Kind is AlarmKind.HeldLetter).OrderBy(a => a.SetAt)];

    /// <summary>When this chair will next be woken, by anything.</summary>
    public DateTimeOffset? NextFor(ChairKind chair) =>
        All().Where(a => a.Chair == chair).Select(a => (DateTimeOffset?)a.At).Min();

    /// <summary>
    /// Puts a chair to sleep until the rule says. Replaces any nap it already had.
    /// </summary>
    /// <remarks>
    /// Replaced, never stacked: a chair asleep twice at once is a chair that will be woken twice,
    /// and the second call arrives in the middle of whatever the first one started.
    /// </remarks>
    public Alarm Nap(ChairKind chair, WakeRule rule, string why, string setBy, string? turn = null) =>
        Set(chair, AlarmKind.Nap, rule, why, setBy, about: turn);

    /// <summary>Wakes a chair on every close, or every so often, until it says stop.</summary>
    public Alarm Cadence(ChairKind chair, WakeRule rule, string why, string setBy)
    {
        if (!rule.Recurs)
        {
            throw new ArgumentException(
                "A rhythm needs something that repeats: a candle (--candle H1) or an interval (--every 30m). " +
                "A single wake is `sisyphos sleep`.",
                nameof(rule));
        }

        return Set(chair, AlarmKind.Cadence, rule, why, setBy);
    }

    /// <summary>
    /// Holds the supervisor's verdict, and the next mission with it, until the moment it chose.
    /// </summary>
    /// <remarks>
    /// ⚠️ The whole letter is held, not only the mission. A verdict delivered now with "the next
    /// mission comes at 16:00" in it costs the worker a turn to read — and a worker that has just
    /// been told what it will do next starts doing it, whatever the letter said about waiting.
    /// </remarks>
    public Alarm Hold(string letter, WakeRule rule, string why, string judgedTurn, string setBy) =>
        Set(ChairKind.Worker, AlarmKind.HeldMission, rule, why, setBy, letter, judgedTurn);

    /// <summary>
    /// Keeps a letter for a chair until delivery is allowed again — used while the pair is stopped.
    /// </summary>
    /// <remarks>
    /// ⚠️ Kept, never dropped, and on disk. A dossier that arrives while the operator has the pair
    /// stopped is the supervisor's next piece of work; losing it would leave a closed turn nobody
    /// ever judges, and the cycle would not turn over when the pair was started again.
    /// </remarks>
    public Alarm HoldLetter(ChairKind chair, string letter, string why, string? about = null, ChairKind? from = null)
    {
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            var book = Load();
            var alarm = new Alarm(
                Id(book.Issued + 1),
                chair,
                AlarmKind.HeldLetter,
                now,
                string.IsNullOrWhiteSpace(why) ? "a letter kept while the pair was stopped" : why.Trim(),
                now,
                "SISYPHOS",
                Letter: letter,
                About: about,
                LetterFrom: from);

            Save(new Book(book.Issued + 1, [.. book.Alarms, alarm]));
            Record($"kept {Name(alarm)} — {alarm.Why}");
            return alarm;
        }
    }

    /// <summary>Takes a chair's alarm of this kind away, and says so in the log.</summary>
    public Alarm? Cancel(ChairKind chair, AlarmKind kind, string because)
    {
        lock (_gate)
        {
            var book = Load();
            var gone = book.Alarms.FirstOrDefault(a => a.Chair == chair && a.Kind == kind && !a.Retrying);
            if (gone is null)
            {
                return null;
            }

            Save(book with { Alarms = [.. book.Alarms.Where(a => a.Id != gone.Id)] });
            Record($"cancelled {Name(gone)} — {because}");
            return gone;
        }
    }

    /// <summary>
    /// Everything due by now, grouped so each chair is called once, and the clock moved on.
    /// </summary>
    /// <remarks>
    /// Naps and held missions are taken off; a rhythm is re-armed for its next beat before anything
    /// is delivered, so a delivery that throws can never leave a rhythm unarmed.
    ///
    /// ⚠️ <b>A chair that asked to sleep longer is not called by its rhythm in the meantime.</b> A
    /// cadence on H1 with a nap until 09:30 means "not tonight": the beats before the nap are
    /// skipped — written in the log, not delivered — and the rhythm resumes after it.
    /// </remarks>
    public IReadOnlyList<Wake> TakeDue(DateTimeOffset? at = null)
    {
        var now = at ?? _clock.GetUtcNow();

        lock (_gate)
        {
            var book = Load();
            var due = book.Alarms.Where(a => a.At <= now).ToList();

            if (due.Count == 0)
            {
                return [];
            }

            var keep = book.Alarms.Where(a => a.At > now).ToList();
            var wakes = new List<Wake>();

            foreach (var chair in due.GroupBy(a => a.Chair))
            {
                var sleepingLonger = keep.FirstOrDefault(a => a.Chair == chair.Key && a.Kind is AlarmKind.Nap && !a.Retrying);
                var firing = new List<Alarm>();

                foreach (var alarm in chair.OrderBy(a => a.At))
                {
                    if (alarm.Kind is AlarmKind.Cadence && !alarm.Retrying)
                    {
                        keep.Add(alarm with { At = alarm.Rule.NextAfter(alarm.At, now), Attempts = 0 });

                        if (sleepingLonger is not null)
                        {
                            Record($"skipped {Name(alarm)} — the chair asked to sleep until {Stamp(sleepingLonger.At)}");
                            continue;
                        }
                    }

                    firing.Add(alarm);
                }

                if (firing.Count > 0)
                {
                    wakes.Add(new Wake(chair.Key, firing, now));
                }
            }

            Save(book with { Alarms = keep });

            foreach (var alarm in wakes.SelectMany(w => w.Alarms))
            {
                Record($"fired {Name(alarm)}" + (now - alarm.At > TimeSpan.FromSeconds(5)
                    ? $", {Durations.Describe(now - alarm.At)} late"
                    : string.Empty));
            }

            return wakes;
        }
    }

    /// <summary>
    /// Puts a wake back for another try, because there was no window to type it into.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Only for "nowhere to deliver", never for "typed and not confirmed".</b> A letter that was
    /// pasted and not yet seen in the transcript is usually a letter that landed, and pasting it
    /// again is two copies of a mission — a chair doing the work twice.
    ///
    /// A held mission is never written off: it is the loop's next step, and losing it ends the
    /// night as surely as a crash. It keeps being offered, more slowly, and says so.
    /// </remarks>
    public Alarm? TryAgain(Alarm alarm, string because)
    {
        var now = _clock.GetUtcNow();
        var attempts = alarm.Attempts + 1;

        lock (_gate)
        {
            if (attempts >= GiveUpAfter && alarm.Kind is not (AlarmKind.HeldMission or AlarmKind.HeldLetter))
            {
                Record($"LOST {Name(alarm)} after {attempts} tries — {because}");
                return null;
            }

            var book = Load();
            var again = alarm with
            {
                Id = Id(book.Issued + 1),
                At = now + (attempts >= GiveUpAfter ? TimeSpan.FromMinutes(5) : Retry),
                Attempts = attempts,
                Retrying = alarm.Kind is not (AlarmKind.HeldMission or AlarmKind.HeldLetter),
            };

            Save(new Book(book.Issued + 1, [.. book.Alarms, again]));
            Record($"retry {Name(again)} (try {attempts}) — {because}");
            return again;
        }
    }

    /// <summary>The last lines of the clock's log, newest last.</summary>
    public IReadOnlyList<string> Recent(int lines = 20)
    {
        try
        {
            return System.IO.File.Exists(LogFile) ? System.IO.File.ReadLines(LogFile).TakeLast(lines).ToList() : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private Alarm Set(
        ChairKind chair,
        AlarmKind kind,
        WakeRule rule,
        string why,
        string setBy,
        string? letter = null,
        string? about = null)
    {
        if (string.IsNullOrWhiteSpace(why))
        {
            throw new ArgumentException(
                "Say why: what you will do when you are woken. It is the first thing the wake call reminds you of.",
                nameof(why));
        }

        var now = _clock.GetUtcNow();
        var at = rule.First(now);

        lock (_gate)
        {
            var book = Load();

            // The chair's earlier alarm of the same kind goes, and so does any retry still pending
            // for it: a chair setting a new one is evidently awake, so the old call is moot.
            var kept = book.Alarms
                .Where(a => a.Chair != chair || (a.Kind != kind && !(a.Retrying && kind is AlarmKind.Nap)))
                .ToList();

            var alarm = new Alarm(
                Id(book.Issued + 1),
                chair,
                kind,
                at,
                why.Trim(),
                now,
                string.IsNullOrWhiteSpace(setBy) ? "unknown" : setBy.Trim(),
                rule.Candle?.Name,
                rule.Every,
                rule.Candle is null ? TimeSpan.Zero : rule.Settle,
                rule.Offset,
                letter,
                about);

            Save(new Book(book.Issued + 1, [.. kept, alarm]));
            Record($"set {Name(alarm)} {rule.Describe()} — by {alarm.SetBy}");
            return alarm;
        }
    }

    /// <param name="Issued">How many ids have ever been handed out, so a fired alarm's id is never reused.</param>
    private sealed record Book(int Issued, List<Alarm> Alarms)
    {
        public static Book Empty { get; } = new(0, []);
    }

    private Book Load()
    {
        if (!System.IO.File.Exists(File))
        {
            return Book.Empty;
        }

        try
        {
            return JsonSerializer.Deserialize<Book>(System.IO.File.ReadAllText(File), Json) is { Alarms: not null } book
                ? book
                : Book.Empty;
        }
        catch (JsonException)
        {
            // ⚠️ Kept aside rather than overwritten, and said out loud. An unreadable clock is a
            // pair that nobody will wake, and the file is the only evidence of what was asked for.
            var aside = File + $".unreadable-{_clock.GetUtcNow():yyyyMMddHHmmss}";
            System.IO.File.Move(File, aside, overwrite: true);
            Record($"UNREADABLE alarms.json moved to {Path.GetFileName(aside)}; every pending wake in it is lost");
            return Book.Empty;
        }
    }

    private void Save(Book book)
    {
        Directory.CreateDirectory(paths.StateRoot);

        // Whole-file replace, so the window and the CLI reading this never see half a write.
        var temporary = File + ".writing";
        var ordered = book with { Alarms = [.. book.Alarms.OrderBy(a => a.At)] };
        System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(ordered, Json), new UTF8Encoding(false));
        System.IO.File.Move(temporary, File, overwrite: true);
    }

    private void Record(string line)
    {
        try
        {
            Directory.CreateDirectory(paths.StateRoot);
            System.IO.File.AppendAllText(
                LogFile,
                string.Create(CultureInfo.InvariantCulture, $"{_clock.GetUtcNow().UtcDateTime:yyyy-MM-dd HH:mm:ss}Z  {line}{Environment.NewLine}"));
        }
        catch (IOException)
        {
            // The log is for the morning. Losing a line never costs a wake.
        }
    }

    private static string Id(int number) => $"a{number:D4}";

    private static string Name(Alarm alarm) =>
        $"{alarm.Id} {alarm.Kind.ToString().ToLowerInvariant()} for the {alarm.Chair.ToString().ToLowerInvariant()} at {Stamp(alarm.At)}";

    private static string Stamp(DateTimeOffset at) => string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:HH:mm:ss}Z");
}
