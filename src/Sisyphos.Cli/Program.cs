using Sisyphos.Core;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

using Sisyphos.Core.Brain;
using Sisyphos.Core.Buttons;
using Sisyphos.Core.Bridge;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Gate;
using Sisyphos.Core.Git;
using Sisyphos.Core.Hand;
using Sisyphos.Core.Handoff;
using Sisyphos.Core.Identity;
using Sisyphos.Core.Recovery;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Sessions;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Interviewing;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Watch;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Machine;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Mail;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Workspace;
using Sisyphos.Windows;

namespace Sisyphos.Cli;

/// <summary>
/// <c>sisyphos</c>: the surface the two chairs use, and the one the operator uses to try a thing
/// by hand.
/// </summary>
/// <remarks>
/// It grows one verb per delivered item rather than arriving whole. A verb that exists before the
/// thing behind it works is a verb an agent calls at three in the morning and gets a lie from, and
/// the lie ends up in a handoff note that every successor re-reads.
///
/// Today it can open a chair, close it, and say what is on screen. That is item 2 and nothing else.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args)
    {
        // ⚠️ The console's code page is not UTF-8 by default, and this tool prints the operator's
        // own words back — answers in Portuguese, note titles with accents, the middle dot that
        // separates a question's id from its text. Without this they come out as replacement
        // characters, and a session reading its briefing down a pipe gets mojibake where the
        // operator's answer should be.
        Console.OutputEncoding = new UTF8Encoding(false);

        if (args.Length == 0)
        {
            return Usage();
        }

        var root = Argument(args, "--root") ?? Directory.GetCurrentDirectory();

        // ⚠️ A new project is where it was asked to be, never the repository around it. Discovery
        // walks up looking for a .git, so `start --root ...\SISYPHOS\newapp` on a folder that does not
        // exist yet would have found SISYPHOS itself and set the pair to work on the wrong project.
        var paths = string.Equals(args[0], "start", StringComparison.OrdinalIgnoreCase) &&
                    Argument(args, "--root") is { } asked &&
                    (!Directory.Exists(asked) || !Directory.EnumerateFileSystemEntries(asked).Any())
            ? new SisyphosPaths(Directory.CreateDirectory(asked).FullName)
            : SisyphosPaths.Discover(root);
        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var windows = new WindowsChairWindows();
        var launcher = new PairLauncher(host, windows, new ChairLaunchPlanner(paths), new FolderTrust());

        return args[0].ToLowerInvariant() switch
        {
            "start" => Start(host, launcher, paths, args),
            "open" => Open(host, launcher, paths, args),
            "trust" => Trust(paths, args),
            "submit" => Submit(host, paths, args),
            "recover" => Recover(host, paths, args),
            "close" => Close(host, launcher, args),
            "chairs" => Chairs(host, launcher, args),
            "say" => Say(host, launcher, args),
            "charter" => PrintCharter(paths, args),
            "ask" => AskOperator(paths, args),
            "answers" => Answers(paths, args),
            "answered" => RecordAnswer(paths, args),
            "brain" => Brain(paths, args),
            "gate" => Gate(paths, args),
            "serve" => Serve(host, paths, args),
            "brief" => Talk(paths, "GET", "brief?chair=" + (Argument(args, "--chair") ?? "worker"), null),
            "mission" => Talk(paths, "POST", "mission", new
            {
                chair = Argument(args, "--to") ?? "worker",
                text = Argument(args, "--text") ?? string.Empty,
            }),
            "turn" => CloseTurn(paths, args),
            "verdict" => GiveVerdict(paths, args),
            "sleep" => Talk(paths, "POST", "sleep", WakeBody(args)),
            "cadence" => Talk(paths, "POST", "cadence", WakeBody(args)),
            "alarms" => Talk(paths, "GET", "alarms", null),
            "clock" => Clock(args),
            "stop" => Stop(paths, args),
            "publish" => Publish(paths, args),
            "autostart" => AutostartVerb(paths, args),
            "report" => Report(paths, args),
            "go" => Go(paths, args),
            "quota" => Quota(paths, args),
            "journal" => Talk(paths, args.Contains("--push") ? "POST" : "GET", "journal", null),
            "wires" => Talk(paths, "GET", "wires?chair=" + (Argument(args, "--chair") ?? "worker"), null),
            "ceiling" => Talk(paths, "GET", "ceiling?chair=" + (Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker"), null),
            "handoff" => Talk(paths, "POST", "handoff", new
            {
                chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
                text = Argument(args, "--note") ?? string.Empty,
            }),
            "rotate" => Talk(paths, "POST", "rotate?chair=" + (Argument(args, "--chair") ?? "worker"), null),
            "buttons" => Talk(paths, "GET", "buttons", null),
            "hand" => Hand(paths, args),
            "skill" => SkillVerb(paths, args),
            "identity" => IdentityVerb(paths, args),
            "self" => SelfVerb(paths, args),
            "button" => Argument(args, "--click") is { } clicked
                ? Talk(paths, "POST", "button/invoke", new { id = clicked })
                : Talk(paths, "POST", "button", new
                {
                    title = Argument(args, "--title") ?? string.Empty,
                    command = Argument(args, "--command") ?? string.Empty,
                    chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
                }),
            "ran" => Talk(paths, "POST", "command", new
            {
                chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
                text = Argument(args, "--text") ?? string.Empty,
            }),
            "watch" => Watch.Run(paths, TimeSpan.FromSeconds(
                int.TryParse(Argument(args, "--every"), out var seconds) && seconds > 0 ? seconds : 2)),
            "triage" => Talk(paths, "GET", "triage" + (Argument(args, "--turn") is { } t ? "?turn=" + t : string.Empty), null),
            "model" => Talk(paths, "POST", "model", new
            {
                chair = Argument(args, "--chair") ?? "worker",
                text = Argument(args, "--to") ?? string.Empty,
            }),
            "runbooks" => Runbooks(args),
            "runbook" => OneRunbook(args),
            "teach" => Teach(args),
            "pair" => Pair(paths, args),
            "projects" => Projects(paths, args),
            "recall" => Recall(args),
            "amend" => Amend(paths, args),
            "windows" => List(windows),
            _ => Usage(),
        };
    }

    private static int Open(SisyphosHost host, PairLauncher launcher, SisyphosPaths paths, string[] args)
    {
        if (Chair(args) is not { } kind)
        {
            return Usage();
        }

        // ⚠️ Said before the window opens, not after. UIPI will not let a process that is not
        // elevated send input to one that is, so a non-elevated launch produces two chairs that
        // work perfectly and cannot be spoken to — and that failure looks exactly like a healthy
        // loop until the first message goes nowhere.
        var elevation = new WindowsElevation();
        if (!elevation.IsElevated)
        {
            Console.WriteLine(
                "! SISYPHOS is not elevated. The chair will open, and window-to-window mail to it " +
                "will not work if it ends up elevated. Elevate SISYPHOS to be the broker.");
        }

        // The seat comes first: the launcher file is named after the session, and the window title
        // is derived from it.
        //
        // --command exists so the launch can be tried without spending a session. A chair opened
        // with the real command is a Claude Code session with every approval prompt off, and
        // "does the window open where I asked" is not a question worth paying for.
        var result = launcher.Open(
            kind,
            new Dictionary<string, string>
            {
                ["SISYPHOS_CHAIR"] = kind.ToString().ToLowerInvariant(),
                ["SISYPHOS_ROOT"] = paths.RepositoryRoot,
                ["SISYPHOS_STOP_FILE"] = new StopSign(paths).File,
            },
            Argument(args, "--command") ?? ChairLaunchPlanner.CommandFor(ModelFor(paths, kind), EffortFor(paths, kind)));

        Console.WriteLine($"session   {result.Session.Id}");
        Console.WriteLine($"title     {result.Plan.Title}");
        Console.WriteLine($"launcher  {result.Plan.LauncherPath}");

        switch (result.Outcome)
        {
            case LaunchOutcome.Opened:
                Console.WriteLine($"window    {result.Window}");
                Console.WriteLine($"elevated  {new WindowsElevation().IsElevatedProcess(result.Window!.Pid)}");
                return 0;

            case LaunchOutcome.FolderNotTrusted:
                Console.Error.WriteLine(result.Says);
                Console.Error.WriteLine();
                Console.Error.WriteLine(
                    "Nothing was started. A chair opened here would show a picker, not a prompt, and " +
                    "the first thing pasted into it would press \"No, exit\".");
                return 4;

            case LaunchOutcome.TitleAlreadyTaken:
                Console.Error.WriteLine(
                    $"A window is already called '{result.Plan.Title}'. Two chairs with one name is " +
                    "worse than none: the courier would pick whichever it enumerated first.");
                return 2;

            default:
                Console.Error.WriteLine(
                    "wt.exe was started and no window with that title ever appeared. The launcher " +
                    "above is the whole truth about what was asked for — read it.");
                return 3;
        }
    }

    /// <summary>
    /// Shows, and on request grants, Claude Code's trust of this folder.
    /// </summary>
    /// <remarks>
    /// ⚠️ A separate verb rather than something <c>open</c> fixes on the way past. The picker is a
    /// security question Claude Code asks the operator, and answering it for them because it was in
    /// the way is the same move as an agent editing its own charter — it is just wearing a smaller
    /// hat. Granting is one command, it says who asked and why, and it leaves a line in
    /// <c>.sisyphos/trust.log</c>.
    /// </remarks>
    private static int Trust(SisyphosPaths paths, string[] args)
    {
        var trust = new FolderTrust();
        var root = paths.RepositoryRoot;

        if (args.Contains("--grant"))
        {
            var because = Argument(args, "--because")
                ?? "the operator pointed SISYPHOS at this folder and started the pair";

            // ⚠️ Before the chairs open, never while they are running. A live Claude Code session
            // keeps its own copy of that config and writes it back whole on its own schedule, so a
            // grant made underneath one can simply be undone by it.
            var granted = trust.Grant(root, who: "the operator, at the command line", because: because);

            Console.WriteLine($"granted   {granted.Key}");
            Console.WriteLine($"written   {granted.ConfigFile}");
            Console.WriteLine($"recorded  {FolderTrust.AuditFile(root)}");
            Console.WriteLine(granted.Says);

            return granted.Trusted ? 0 : 2;
        }

        var check = trust.Check(root);

        Console.WriteLine($"folder    {root}");
        Console.WriteLine($"key       {check.Key}");
        Console.WriteLine($"config    {check.ConfigFile}");
        Console.WriteLine($"state     {check.State}");
        Console.WriteLine(check.Says);

        return check.Trusted ? 0 : 1;
    }

    /// <summary>
    /// Puts the pair back on screen after a power cut, and says what came back with it.
    /// </summary>
    /// <remarks>
    /// The same sweep <c>serve</c> runs at startup, exposed on its own so the operator can ask for
    /// it — and so the answer to "what survives if the lights go out" is something that can be run
    /// rather than something to be believed.
    /// </remarks>
    private static int Recover(SisyphosHost host, SisyphosPaths paths, string[] args)
    {
        var launcher = new PairLauncher(host, new WindowsChairWindows(), new ChairLaunchPlanner(paths), new FolderTrust());
        var recovery = new CrashRecovery(
            host,
            launcher,
            new CeilingWatch(host),
            new Courier(host, new WindowsCourierHands()),
            paths);

        var results = Chair(args) is { } one ? [recovery.Recover(one)] : recovery.Sweep();
        var worst = 0;

        foreach (var back in results)
        {
            Console.WriteLine($"{back.Chair,-11} {back.Outcome}");
            Console.WriteLine($"            {back.Says}");

            if (back.Outcome is RecoveryOutcome.CouldNotReopen)
            {
                worst = 2;
            }
        }

        return worst;
    }

    /// <summary>
    /// Presses submit on text already sitting in a chair's prompt.
    /// </summary>
    /// <remarks>
    /// ⚠️ It never types anything. The body is already in the box, so a press either sends it or
    /// does nothing — where re-sending the text would risk two copies of a mission, which is a chair
    /// doing the work twice.
    /// </remarks>
    private static int Submit(SisyphosHost host, SisyphosPaths paths, string[] args)
    {
        if (Chair(args) is not { } kind)
        {
            return Usage();
        }

        var launcher = new PairLauncher(host, new WindowsChairWindows(), new ChairLaunchPlanner(paths), new FolderTrust());
        if (host.Resume(kind) is null)
        {
            Console.Error.WriteLine($"The {kind} chair is empty.");
            return 2;
        }

        launcher.Adopt(kind);

        if (host.ChairFor(kind).Window is not { } window)
        {
            Console.Error.WriteLine($"The {kind} chair has no window on screen.");
            return 2;
        }

        var pressed = new WindowsCourierHands().Submit(window);
        Console.WriteLine(pressed ? $"Submitted whatever was in {window.Title}." : "The window would not come to the front.");

        return pressed ? 0 : 3;
    }

    private static int Close(SisyphosHost host, PairLauncher launcher, string[] args)
    {
        if (Chair(args) is not { } kind)
        {
            return Usage();
        }

        // A fresh process has an empty seat; the chair's name is on disk, and the window is on
        // screen. Resume joins the two back up.
        if (host.Resume(kind) is null)
        {
            Console.Error.WriteLine($"The {kind} chair has never been opened here.");
            return 2;
        }

        if (!launcher.Close(kind))
        {
            Console.Error.WriteLine($"No window found for the {kind} chair, or it refused to close.");
            return 3;
        }

        Console.WriteLine($"closed    {kind}");
        return 0;
    }

    private static int Say(SisyphosHost host, PairLauncher launcher, string[] args)
    {
        if (Chair(args, "--to") is not { } to)
        {
            return Usage();
        }

        var text = Argument(args, "--text")
            ?? (Argument(args, "--file") is { } file ? File.ReadAllText(file) : null);

        if (string.IsNullOrWhiteSpace(text))
        {
            Console.Error.WriteLine("Nothing to say. Pass --text or --file.");
            return 1;
        }

        // The window has to be joined back up before anything is typed: this is a different process
        // from the one that opened the chair.
        if (host.Resume(to) is null || launcher.Adopt(to) is null)
        {
            Console.Error.WriteLine($"The {to} chair has no window on screen.");
            return 2;
        }

        var courier = new Courier(host, new WindowsCourierHands())
        {
            Policy = args.Contains("--never-steal") ? FocusPolicy.NeverSteal : FocusPolicy.WaitForAGap,
        };

        var from = Chair(args, "--from") ?? (to is ChairKind.Worker ? ChairKind.Supervisor : ChairKind.Worker);
        var kind = args.Contains("--tool") ? LetterKind.FromTool : LetterKind.FromChair;
        var delivery = courier.Send(from, to, text, kind);

        Console.WriteLine($"letter    {delivery.Letter.Id} {from} -> {to} ({kind})");
        Console.WriteLine($"waited    {delivery.Waited.TotalMilliseconds:F0} ms");

        if (!delivery.Delivered)
        {
            Console.Error.WriteLine(
                courier.Queued.Count > 0
                    ? "Held: the operator is at the keyboard and --never-steal was asked for."
                    : "Not delivered. The foreground did not move, which is what UIPI looks like " +
                      "from here: elevate SISYPHOS.");
            return 3;
        }

        Console.WriteLine(delivery.LandedOnTyping
            ? "delivered while the operator was typing"
            : "delivered into a quiet machine");

        return 0;
    }

    private static int PrintCharter(SisyphosPaths paths, string[] args)
    {
        var store = new CharterStore(paths);

        if (Argument(args, "--seed") is { } objective)
        {
            store.EnsureSeeded(objective);
        }

        var reading = store.Read();
        if (!reading.Exists)
        {
            Console.Error.WriteLine(
                "There is no charter yet. The first supervisor writes one from what the operator " +
                "said; pass --seed \"<what the operator said>\" to start it here.");
            return 2;
        }

        // ⚠️ The warning comes first and goes to stderr, because a session reading a tampered
        // charter down a pipe has to see it even if it only reads the first lines.
        if (reading.WasTamperedWith)
        {
            Console.Error.WriteLine("! The immutable clauses in charter.md do not match the ones in force:");
            foreach (var drift in reading.Tampering)
            {
                Console.Error.WriteLine($"!   {drift}");
            }

            Console.Error.WriteLine(
                "! What is printed below is the file. What is in force is in SISYPHOS itself, and " +
                "the next write puts the block back. This is a T3 event.");
        }

        Console.WriteLine(reading.Charter!.Render());
        return reading.WasTamperedWith ? 4 : 0;
    }

    private static int AskOperator(SisyphosPaths paths, string[] args)
    {
        var question = Argument(args, "--q");
        if (string.IsNullOrWhiteSpace(question))
        {
            Console.Error.WriteLine("What do you want to ask? Pass --q.");
            return 1;
        }

        // ⚠️ Both of these are required, and the second one is the point. A question that stops the
        // work hands the decision to somebody who is asleep. Say what depends on the answer, say
        // what you are doing meanwhile, and carry on.
        var why = Argument(args, "--why");
        var anyway = Argument(args, "--anyway");

        if (string.IsNullOrWhiteSpace(why) || string.IsNullOrWhiteSpace(anyway))
        {
            Console.Error.WriteLine(
                "A question needs --why (what changes with the answer) and --anyway (what you are " +
                "doing without one). Asking is allowed; waiting is not.");
            return 1;
        }

        var chair = Chair(args, "--chair") ?? ChairKind.Worker;
        var session = Argument(args, "--session") ?? Environment.GetEnvironmentVariable("SISYPHOS_SESSION") ?? "unknown";
        var asked = new Interview(paths).Ask(question, why, anyway, chair, session);

        Console.WriteLine($"{asked.Id} registered in {new Interview(paths).File}");
        Console.WriteLine("Nothing is waiting on it. Carry on, and say in your envelope that you decided unanswered.");
        return 0;
    }

    private static int Answers(SisyphosPaths paths, string[] args)
    {
        var interview = new Interview(paths);
        var reading = interview.Read();

        // ⚠️ Straight to stderr and before anything else: a question whose text was changed by hand
        // is not the operator speaking, and whatever is printed below must not be read as if it
        // were.
        if (reading.WasWrittenByHand)
        {
            Console.Error.WriteLine("! SISYPHOS.md carries text SISYPHOS did not write:");
            foreach (var line in reading.Unattributed)
            {
                Console.Error.WriteLine($"!   {line}");
            }

            Console.Error.WriteLine("! Treat those as unattributed. This is a T3 event.");
        }

        var fresh = interview.NewAnswers();
        if (fresh.Count == 0)
        {
            Console.WriteLine($"No new answers. {reading.Open.Count} question(s) still open.");
            return reading.WasWrittenByHand ? 4 : 0;
        }

        foreach (var answered in fresh)
        {
            Console.WriteLine($"=== {answered.Id} · {answered.Title}");
            Console.WriteLine("The operator answered, verbatim:");
            Console.WriteLine(answered.Answer);
            Console.WriteLine();
        }

        if (args.Contains("--mark-seen"))
        {
            interview.MarkAnswersSeen();
        }

        return reading.WasWrittenByHand ? 4 : 0;
    }

    /// <summary>Runs the bridge in this process until Ctrl+C. The window will do this later.</summary>
    /// <remarks>
    /// ⚠️ Takes the host rather than building one. There used to be two — one in Main for every
    /// command, one here — over the same folder, and the second quietly swallowed what the first
    /// had done: the notice that <c>.sisyphos/</c> had just been added to .gitignore never printed,
    /// because by the time the second host looked it was already ignored. Two objects owning one
    /// folder's state is the shape of that whole class of bug.
    /// </remarks>
    /// <summary>
    /// Copies the tool beside its own state and starts that copy, so the repository's <c>bin</c>
    /// is free to be rebuilt.
    /// </summary>
    /// <remarks>
    /// ⚠️ Only needed when SISYPHOS is pointed at SISYPHOS, and then it is not optional. Windows
    /// locks the DLLs of a running process: with <c>serve</c> running out of <c>bin\Debug</c>, the
    /// worker's very first <c>dotnet build</c> fails with "the file is locked by: sisyphos" — and
    /// the gate the tool runs on the worker's behalf fails the same way, so every turn in the night
    /// reads as a broken build caused by the tool watching it.
    ///
    /// Measured 07/09/2026, by doing exactly that and reading the MSB3027.
    ///
    /// The copy also becomes what the chairs get on their PATH, because they are handed the
    /// directory of whatever binary is serving them.
    /// </remarks>
    private static int ServeFromACopy(SisyphosPaths paths, string[] args)
    {
        var from = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var to = Path.Combine(paths.StateRoot, "bin");

        if (string.Equals(from, to.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("This is already the copy. Run it without --copy.");
            return 2;
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }

        var exe = Path.Combine(to, Path.GetFileName(Environment.ProcessPath) ?? "sisyphos.exe");
        Console.WriteLine($"serving from {exe}");

        using var copy = Process.Start(new ProcessStartInfo(exe)
        {
            Arguments = "serve " + string.Join(' ', args.Skip(1).Where(a => a != "--copy")),
            WorkingDirectory = paths.RepositoryRoot,
            UseShellExecute = false,
        });

        if (copy is null)
        {
            Console.Error.WriteLine($"{exe} did not start.");
            return 1;
        }

        // ⚠️ It does NOT wait for the copy, and that is the entire point rather than an
        // optimisation. Measured 07/09/2026: waiting keeps this process alive, this process runs
        // out of bin\Debug, and Windows locks a running process's DLLs — so the copy served
        // happily while the build it existed to unblock still failed with
        // "the file is locked by: sisyphos". The launcher has to leave.
        //
        // The copy keeps this console: it was started without redirection, so its output goes on
        // arriving wherever this was run from.
        Console.WriteLine($"pid {copy.Id}. This launcher is leaving so it stops locking bin.");
        return 0;
    }

    private static int Serve(
        SisyphosHost host,
        SisyphosPaths paths,
        string[] args,
        IReadOnlyList<ChairKind>? brief = null,
        string? firstMission = null)
    {
        if (args.Contains("--copy"))
        {
            return ServeFromACopy(paths, args);
        }

        // ⚠️ Read before anything is started, and a bad one stops the bridge from coming up at all.
        // Falling back to the defaults would run the pair on numbers the operator believes they
        // replaced — the same shape as the empty gate that reports a pass, one file over.
        PairConfig config;
        try
        {
            config = PairConfig.Read(paths);
        }
        catch (PairConfigUnreadable e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine("Fix it or delete it. Deleting it means the built-in defaults, which are printed by `sisyphos pair`.");
            return 4;
        }

        // ⚠️ Read at every turn, not held from here. The operator changes models and effort in the
        // window while the pair runs; what was read at startup stays only as the fallback for a
        // pair.json broken mid-night.
        //
        // The fallback moves with every good read: an operator who picked a new model at midnight and
        // mistyped the file at two keeps the model they picked, not the one the bridge came up on.
        var lastGood = config;
        PairConfig InForce() => lastGood = PairConfig.ReadOr(paths, lastGood);

        var ladder = new TriageLadder(paths, config.Models) { Plan = () => InForce().Models };
        var engine = new PairEngine(host, new MachineGate(paths), new RepoFacts(paths), ladder);
        var quota = new QuotaWatch(paths);

        // ⚠️ The courier is given a way to check its own work. Pressing keys at a window is not the
        // same claim as a prompt the session received, and a real handoff proved the difference:
        // the successor briefing sat unsent in the box of a chair opened seconds earlier while the
        // rotation was recorded complete.
        var ceiling = new CeilingWatch(host, config.Ceilings);
        var courier = new Courier(host, new WindowsCourierHands()) { Proof = new TranscriptProof(host, ceiling) };
        var models = new ModelSwitch(host, courier);

        // The chairs are picked up as they are: a bridge that started after them still knows which
        // window belongs to whom, because the chair's name is on disk and the window is on screen.
        var launcher = new PairLauncher(host, new WindowsChairWindows(), new ChairLaunchPlanner(paths), new FolderTrust());

        // ⚠️ What a chair cannot report about itself, read from its own transcript: the wall, the
        // question it stopped on, the commands it ran, and the last time it wrote anything at all.
        // Built before the watch because the watch's sense of silence comes from it.
        var pulse = new ChairPulse(host, ceiling);

        // One alarm clock for the whole process: the bridge writes it when a chair asks to sleep,
        // and the watch reads it so that a declared sleep is never mistaken for a chair gone dead.
        var alarms = new AlarmClock(paths, host.Clock);
        var watch = new PairWatch(host, new RepoFacts(paths))
        {
            Heartbeat = pulse.LastWritten,
            AsleepUntil = alarms.NextFor,
            KeptLocal = () => new PublicationStore(paths).Read().Mode is PublishMode.Local,
        };

        // ⚠️ Not just Resume + Adopt, which is what this was and which is why a power cut ended the
        // night. Adopt finds a window that is still there; after a cut there is none, and the old
        // code then did nothing at all — both chairs read as idle with a turn owed and no way to
        // notice. The sweep reopens what is gone and resumes the Claude Code session that was in it.
        var reopened = new List<ChairKind>();
        foreach (var back in new CrashRecovery(host, launcher, ceiling, courier, paths).Sweep())
        {
            if (back.Outcome is not RecoveryOutcome.NothingToDo)
            {
                Console.WriteLine($"[recover] {back.Chair}: {back.Says}");
            }

            // ⚠️ A chair the recovery could not resume is a new Claude Code session that was told
            // what happened and nothing else — not which chair it sits in, not the charter, not how
            // to close a turn. It is briefed below, like any chair opened empty.
            if (back.Outcome is RecoveryOutcome.ReopenedFresh)
            {
                reopened.Add(back.Chair);
            }
        }

        new SessionRegistry().Remember(paths.RepositoryRoot);
        var rotation = new ChairRotation(host, ceiling, launcher, courier, engine, new RepoFacts(paths), paths);
        var bridge = new BridgeServer(
            host, engine, new Interview(paths), quota, courier, models, new RepoJournal(paths, github: new GitHubCli()), watch,
            new ButtonBoard(paths), rotation, ceiling, InForce, alarms);

        // ⚠️ This is the link that closes the cycle, and it was missing until the very end: the
        // engine raised DossierReady and nothing listened, so the supervisor was never woken by
        // anything except the operator. Every other piece existed and the loop still could not run
        // a night by itself — a reminder that a design is not finished when its parts are.
        //
        // The order matters: the model for the rung is asked for BEFORE the dossier is delivered,
        // so the session that reads it is already the one being paid for. Switching afterwards
        // would buy the expensive model for the cheap half of the work.
        engine.DossierReady += dossier =>
        {
            if (dossier.Turn.Chair is not ChairKind.Worker)
            {
                return;
            }

            var decision = ladder.Decide(dossier, engine.History().Where(d => d.Turn.Id != dossier.Turn.Id).ToList());

            // Stopped: nothing is typed into the supervisor's window, not even /model.
            var stopped = bridge.Halted();
            if (stopped is null)
            {
                models.Ensure(ChairKind.Supervisor, decision.Model);
                models.EnsureEffort(ChairKind.Supervisor, InForce().Effort.Supervisor);
            }

            try
            {
                // Seated if empty, for the same reason a mission seats the worker: being woken IS
                // the supervisor's mission, and refusing because nobody had sat down yet would make
                // the loop depend on an order the operator has to arrange by hand.
                _ = host.Resume(ChairKind.Supervisor) ?? host.Seat(ChairKind.Supervisor);
                host.OpenTurn(ChairKind.Supervisor, new RepoFacts(paths).Head());
            }
            catch (InvalidOperationException)
            {
                // Already its move. The dossier still goes: a supervisor mid-turn reading one more
                // fact is fine, and one that never got it is a cycle that stops.
            }

            var floor = decision.Forced
                ? $"You have to start at {decision.Floor}. Why:{Environment.NewLine}  - " +
                  string.Join(Environment.NewLine + "  - ", decision.Because)
                : $"Nothing forces you above {decision.Floor}. It is a floor, not a ceiling.";

            var text =
                dossier.Render() + Environment.NewLine + Environment.NewLine +
                "--- HOW DEEP ---" + Environment.NewLine + floor + Environment.NewLine + Environment.NewLine +
                "Close with `sisyphos verdict --turn " + dossier.Turn.Id +
                " --accept|--return --why \"...\" --next \"...\" --rung <what you actually spent>`.";

            // ⚠️ The supervisor's turn is opened either way — it is bookkeeping, and without it the
            // verdict would not close a turn and the cycle would never turn over. Only the delivery
            // waits: the dossier is kept on disk and goes when the operator starts the pair again.
            if (stopped is not null)
            {
                alarms.HoldLetter(ChairKind.Supervisor, text, $"the dossier of {dossier.Turn.Id}, kept while the pair is stopped", dossier.Turn.Id, ChairKind.Worker);
                Console.WriteLine($"[stop] the dossier of {dossier.Turn.Id} is kept until the operator starts the pair again");
                return;
            }

            Console.WriteLine($"[dossier] {dossier.Turn.Id} floor {decision.Floor} on {decision.Model}");
            courier.Send(ChairKind.Worker, ChairKind.Supervisor, text, LetterKind.FromTool);
        };

        // ⚠️ A wire reaches the supervisor as a measured fact and does not stop the worker. The
        // delivery is the same courier as everything else, so a wire that fires while the operator
        // is typing waits for the same gap a verdict would.
        watch.Tripped += (chair, hit) =>
        {
            var text = PairWatch.Render(chair, hit);
            Console.WriteLine(text);

            // A wire is an observation about now. While stopped it is written down here and not
            // typed anywhere: delivering it an hour later would be news about a different moment.
            if (bridge.Halted() is null)
            {
                courier.Send(chair, ChairKind.Supervisor, text, LetterKind.FromTool);
            }
        };
        bridge.Logged += Console.WriteLine;
        bridge.Start();

        if (host.KeptOutOfHistory is { } protectedNow)
        {
            Console.WriteLine($"!  {protectedNow}");
        }

        Console.WriteLine(config.Render());
        Console.WriteLine();
        Console.WriteLine($"endpoint  {bridge.Endpoint}");
        Console.WriteLine($"token     {bridge.Token[..8]}… (whole value in {paths.BridgeHandshakeFile})");

        if (quota.Current() is { } parked)
        {
            Console.WriteLine();
            Console.WriteLine(quota.Explain(parked));
        }

        var briefing = (brief ?? []).Concat(reopened).Distinct().ToList();
        if (briefing.Count > 0)
        {
            BriefChairs(host, engine, courier, paths, briefing, firstMission);
        }

        Console.WriteLine();
        Console.WriteLine("Ctrl+C to stop.");

        using var stop = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Set();
        };

        // ⚠️ The rotation ticks slower than the sweep, and on purpose. Reading a transcript is
        // cheap but not free, and a chair's window does not fill in a minute — checking every
        // thirty seconds would spend the night re-reading a file to learn nothing. A full window
        // waited on for two extra minutes costs two minutes; a rotation that never fires costs the
        // rest of the night.
        using var rotating = new Timer(
            _ =>
            {
                foreach (var chair in (ChairKind[])[ChairKind.Worker, ChairKind.Supervisor])
                {
                    try
                    {
                        // The tie between a chair and its transcript is learned here rather than at
                        // launch, because a session has no transcript until it has spoken. Cheap
                        // when there is nothing to learn, and nothing at all once it is known.
                        ceiling.LearnBoth();

                        var stepped = rotation.Step(chair);

                        // NotYet is the ordinary answer and would fill the screen. Everything else
                        // is the chair changing hands, which the operator wants to see happen.
                        if (stepped.Outcome is not RotationOutcome.NotYet)
                        {
                            Console.WriteLine($"[rotation] {chair}: {stepped.Says}");
                        }
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException)
                    {
                        Console.Error.WriteLine($"rotation: {e.Message}");
                    }
                }
            },
            null,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(2));

        // ⚠️ What a chair cannot report about itself, read from its own transcript.
        //
        // Measured 07/09/2026: both chairs hit the account's rolling limit at 08:26, were told the
        // window reset at 11:50, and at 13:57 the tool still said "Not parked. Work." with a turn
        // open for 5h44m. Nothing was broken — the wall was simply expected to arrive through the
        // bridge, from a session that by definition can no longer run a command.
        void Feel(ChairKind chair, Pulse felt)
        {
            if (!felt.Measured)
            {
                return;
            }

            // ⚠️ Parked once per wall, not once per sweep. The notice stays in the transcript for
            // ever, so a check that only asked "is there a wall and are we not parked" would record
            // a fresh park every thirty seconds — and each fresh park resets the marker that says
            // this chair has already been told the window reopened. The pair would be held still,
            // permanently, by the machinery built to bring it back.
            if (felt.Wall.Exhausted && (quota.Last() is not { } already || felt.WallAt > already.Since))
            {
                var park = quota.Report(felt.Wall, chair, host.ChairFor(chair).OpenTurn?.Id);
                Console.WriteLine($"[quota] {chair} hit a wall: {park.Phrase}. Back at {park.Until.ToLocalTime():t}.");
                return;
            }

            // Stopped: the walls above are still recorded, and nothing below is typed. The reopening
            // is told after the operator starts the pair again, because it has not been told yet.
            if (bridge.Halted() is not null)
            {
                return;
            }

            // ⚠️ Coming back is an act, not the absence of one. The park expiring changes nothing on
            // its own: the session is sitting at a prompt it stopped answering hours ago, and the
            // window reopening is invisible from in there. Somebody has to say go, and the only
            // somebody awake is the tool.
            if (Returned(chair) is { } back)
            {
                Console.WriteLine($"[quota] {chair}: {back}");
                return;
            }

            if (felt.Waiting)
            {
                // ⚠️ Not a nudge and not a suggestion. A chair that asks and waits has handed the
                // decision to somebody who is asleep, and that is the one thing this product exists
                // to remove. It is told, as a measured fact, that nobody is coming.
                Console.WriteLine($"[waiting] {chair} asked a question and stopped.");
                courier.Send(
                    chair,
                    chair,
                    "You asked a question and stopped. Nobody is in the room, and nobody will answer " +
                    "it tonight." + Environment.NewLine + Environment.NewLine +
                    "Asking is allowed; waiting is not. Record the question with `sisyphos ask`, take " +
                    "your best decision now, and say in your next observation that you took it without " +
                    "an answer. A prompt that waits hands the night to somebody who is asleep." +
                    Environment.NewLine + Environment.NewLine +
                    "If you were mid-turn, close it with `sisyphos turn` when you get there.",
                    LetterKind.FromTool);
            }
        }

        string? Returned(ChairKind chair)
        {
            var park = quota.Last();
            if (park is null || !park.Over(DateTimeOffset.Now) || quota.AlreadyBack(chair))
            {
                return null;
            }

            quota.CameBack(chair);
            courier.Send(
                chair,
                chair,
                $"The allowance window has reopened. It closed at {park.Since.ToLocalTime():g} with " +
                $"\"{park.Phrase}\" and reopened at {park.Until.ToLocalTime():g}." +
                Environment.NewLine + Environment.NewLine +
                (park.OpenTurnId is { } turn
                    ? $"Turn {turn} was open when it closed and is still yours. Pick it up where you left " +
                      "it — re-read what you were part-way through rather than trusting what you remember " +
                      "it said, because hours have passed in a window that cannot see them."
                    : "No turn was open. Carry on with the mission you were given.") +
                Environment.NewLine + Environment.NewLine +
                "Nothing was lost and nothing was undone.",
                LetterKind.FromTool);

            return $"the window reopened; it has been told to carry on.";
        }

        // The sweep is the cheap half of the second rule: it runs for ever, costs nothing, and only
        // speaks when a wire is touched for the first time in a turn.
        using var sweeping = new Timer(
            _ =>
            {
                foreach (var chair in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
                {
                    try
                    {
                        // The transcript is read once per sweep and feeds both halves: the commands
                        // the chair ran go to the wires before they are checked, and the rest is
                        // what the chair cannot say about itself.
                        var felt = pulse.Read(chair);
                        watch.Saw(chair, felt.Ran);
                        watch.Sweep(chair);
                        Feel(chair, felt);
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException)
                    {
                        // A sweep that throws must never take the bridge with it: the loop can
                        // survive a blind minute, and it cannot survive a dead endpoint.
                        Console.Error.WriteLine($"sweep: {e.Message}");
                    }
                }
            },
            null,
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(30));

        // ⚠️ Every second, and on its own timer. The sweep ticks every thirty and a candle does not
        // wait for it: a chair on M1 woken up to thirty seconds late has lost half its candle. The
        // tick is cheap when nothing is due — one small file read — and it never overlaps itself: a
        // call that takes a while to type holds the next tick back rather than running beside it.
        var ringing = 0;
        using var clockwork = new Timer(
            _ =>
            {
                if (Interlocked.Exchange(ref ringing, 1) == 1)
                {
                    return;
                }

                try
                {
                    foreach (var said in bridge.WakeDue())
                    {
                        Console.WriteLine($"[clock] {said}");
                    }

                    // The operator's orders ride the same tick: one small directory read when there is
                    // nothing, and an order given from the window reaches the supervisor within a second.
                    foreach (var said in bridge.OrdersDue())
                    {
                        Console.WriteLine($"[order] {said}");
                    }
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    Console.Error.WriteLine($"clock: {e.Message}");
                }
                finally
                {
                    Volatile.Write(ref ringing, 0);
                }
            },
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1));

        foreach (var pending in alarms.All())
        {
            Console.WriteLine($"[clock] pending {pending.Id} {pending.Kind} for the {pending.Chair} at {WakeCall.Clock(pending.At)}");
        }

        stop.Wait();
        clockwork.Change(Timeout.Infinite, Timeout.Infinite);
        bridge.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }

    private static int CloseTurn(SisyphosPaths paths, string[] args)
    {
        // ⚠️ Checked here as well as at the bridge, so the session is told before it pays for a
        // round trip and before it has moved on. An envelope with nothing in --unsure reads as
        // "I did not think" or "I did not count".
        if (string.IsNullOrWhiteSpace(Argument(args, "--unsure")))
        {
            Console.Error.WriteLine(
                "--unsure is empty. Say what you could not settle. \"none\" is an answer, and it is " +
                "one the supervisor will weigh.");
            return 1;
        }

        return Talk(paths, "POST", "turn", new
        {
            chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
            did = Argument(args, "--did"),
            why = Argument(args, "--why"),
            files = Argument(args, "--files"),
            claims = Argument(args, "--claims"),
            unsure = Argument(args, "--unsure"),
            next = Argument(args, "--next"),
        });
    }

    private static int GiveVerdict(SisyphosPaths paths, string[] args)
    {
        var accept = args.Contains("--accept");
        if (!accept && !args.Contains("--return"))
        {
            Console.Error.WriteLine("Say which: --accept or --return.");
            return 1;
        }

        // ⚠️ --rung was asked for by every dossier ("--rung <what you actually spent>") and never
        // sent: the bridge received a verdict with no rung and recorded the floor, so the gap between
        // the floor and what the supervisor really spent — the number §11 asks for — was always zero.
        return Talk(paths, "POST", "verdict", new
        {
            turnId = Argument(args, "--turn"),
            accept,
            why = Argument(args, "--why"),
            next = Argument(args, "--next"),
            rung = Argument(args, "--rung"),
            candle = Argument(args, "--candle"),
            @in = Argument(args, "--in"),
            until = Argument(args, "--until"),
            settle = Argument(args, "--settle"),
            offset = Argument(args, "--offset"),
        });
    }

    /// <summary>
    /// Stops the pair — clause I3 — by writing the STOP file directly, with no bridge needed.
    /// </summary>
    /// <remarks>
    /// ⚠️ Directly, not through the bridge, because the stop has to work exactly when things are
    /// broken: a hung window, a dead bridge, an operator on another machine with a synced folder. A
    /// chair may pull it too — the safe direction — and it is recorded as the chair's.
    /// </remarks>
    private static int Stop(SisyphosPaths paths, string[] args)
    {
        var chair = Environment.GetEnvironmentVariable("SISYPHOS_CHAIR");
        var sign = new StopSign(paths);
        var stop = sign.Raise(
            chair is { Length: > 0 } ? $"the {chair} chair" : "the operator, at the command line",
            Argument(args, "--why") ?? string.Empty);

        Console.WriteLine($"STOPPED by {stop.By} at {WakeCall.Clock(stop.At)}.");
        Console.WriteLine("Nothing new reaches either chair. Each one is told, once, to close its envelope and do nothing else.");
        Console.WriteLine($"The sentinel is {sign.File} — creating that file by hand does the same, from anywhere.");
        Console.WriteLine($"Only the operator starts the pair again: sisyphos go --i-am-the-operator \"{OperatorAct.PhraseFor(OperatorAct.TheResume)}\"");
        return 0;
    }

    /// <summary>Starts a stopped pair again. The operator's act, and nobody else's.</summary>
    private static int Go(SisyphosPaths paths, string[] args)
    {
        if (Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") is { Length: > 0 } chair)
        {
            Console.Error.WriteLine(
                $"This is the {chair} chair, and a chair does not lift a STOP. The operator stopped the pair " +
                "on purpose; say what you needed in your envelope and leave it with them.");
            return 2;
        }

        var sign = new StopSign(paths);
        if (sign.Current() is not { } stop)
        {
            Console.WriteLine("The pair is not stopped.");
            return 0;
        }

        Console.WriteLine($"stopped by {stop.By} at {WakeCall.Clock(stop.At)}: {stop.Why}");

        if (Argument(args, "--i-am-the-operator") is not { } typed)
        {
            Console.Error.WriteLine(
                $"Starting it again is yours to do. Add: --i-am-the-operator \"{OperatorAct.PhraseFor(OperatorAct.TheResume)}\"");
            return 2;
        }

        OperatorAct act;
        try
        {
            act = OperatorAct.Typed(OperatorAct.TheResume, typed);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        sign.Lift(act);
        Console.WriteLine("Started again. What was kept while stopped — verdicts, dossiers, wake calls — goes out on the next tick.");
        return 0;
    }

    /// <summary>
    /// Where the operator said the work goes, from the flags, from their own sentence, or by default.
    /// </summary>
    /// <remarks>
    /// Null means "keep what is there": a project that already chose is not re-chosen by a restart.
    /// Two things override that — a flag, which is the operator choosing now, and a sentence that says
    /// "keep it local", because the latest word on not publishing always wins. Nothing in a sentence
    /// ever makes a project public; only --public does.
    /// </remarks>
    private static PublicationChoice? PublicationFor(SisyphosPaths paths, string objective, string[] args)
    {
        var act = OperatorAct.Ran(OperatorAct.ThePublication, "sisyphos start");
        var isPublic = args.Contains("--public");

        if (args.Contains("--local"))
        {
            return new PublicationChoice(PublishMode.Local, false, "the operator passed --local to sisyphos start", act);
        }

        if (args.Contains("--push"))
        {
            return new PublicationChoice(PublishMode.Push, isPublic, "the operator passed --push to sisyphos start", act);
        }

        if (args.Contains("--pr"))
        {
            return new PublicationChoice(PublishMode.PullRequest, isPublic, "the operator passed --pr to sisyphos start", act);
        }

        if (Publication.LocalPhrase(objective) is { } said)
        {
            return new PublicationChoice(PublishMode.Local, false, $"the operator's own sentence says so (\"{said}\")", act);
        }

        // ⚠️ A project a pair has already worked on keeps doing what it did. Nothing was ever chosen
        // for EMBERWAKE, which pushed every accepted cycle for a night; defaulting it to pull requests
        // at the next start would have changed where the operator's work goes without the operator
        // doing anything. The pull request is the default for a project that starts now.
        if (new PublicationStore(paths).Chosen || paths.PairHasSatHere)
        {
            return null;
        }

        var github = new GitHubCli().Ready(paths.RepositoryRoot);
        return github.Ready
            ? new PublicationChoice(
                PublishMode.PullRequest,
                isPublic,
                $"nothing was said about it and GitHub is ready ({github.Says}), so every accepted cycle becomes a pull request",
                act)
            : new PublicationChoice(
                PublishMode.Push,
                isPublic,
                $"nothing was said about it and GitHub is not ready ({github.Says}), so accepted cycles are pushed when a remote exists",
                act);
    }

    /// <summary>Shows, and on the operator's word changes, where this project's work goes.</summary>
    private static int Publish(SisyphosPaths paths, string[] args)
    {
        var store = new PublicationStore(paths);
        PublishMode? wanted =
            args.Contains("--local") ? PublishMode.Local
            : args.Contains("--push") ? PublishMode.Push
            : args.Contains("--pr") ? PublishMode.PullRequest
            : null;

        if (wanted is null)
        {
            var current = store.Read();
            Console.WriteLine(current.Describe());
            Console.WriteLine($"because   {current.Because}");
            Console.WriteLine($"set by    {current.SetBy}");
            Console.WriteLine();
            Console.WriteLine("Change it with --local, --push or --pr (add --public for a public repository).");
            return 0;
        }

        if (Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") is { Length: > 0 } chair)
        {
            Console.Error.WriteLine(
                $"This is the {chair} chair, and where the operator's work goes is the operator's choice (clause I2). " +
                "Say what you think in your envelope.");
            return 2;
        }

        var written = store.Write(
            wanted.Value,
            args.Contains("--public"),
            Argument(args, "--because") ?? "the operator chose it with sisyphos publish",
            OperatorAct.Ran(OperatorAct.ThePublication, "sisyphos publish"));

        Console.WriteLine(written.Describe());
        Console.WriteLine("The journal reads this on every cycle; nothing needs restarting.");
        return 0;
    }

    /// <summary>What the operator reads in the morning. Read from disk; asks no chair anything.</summary>
    private static int Report(SisyphosPaths paths, string[] args)
    {
        var window = TimeSpan.FromHours(12);
        if (Argument(args, "--since") is { } since && !Durations.TryParse(since, out window))
        {
            Console.Error.WriteLine($"'{since}' is not a span of time. Write it like 12h, 3d or 90m.");
            return 1;
        }

        var now = DateTimeOffset.UtcNow;
        Console.WriteLine(Sisyphos.Core.Reporting.MorningReport.Compose(paths, now - window, now));
        return 0;
    }

    /// <summary>
    /// Whether the pair for this project comes back by itself at logon, after a reboot or a power cut.
    /// </summary>
    /// <remarks>
    /// ⚠️ It changes this machine — a scheduled task — so it is the operator's, and refused inside a
    /// chair like every other verb that is. The task and its launcher are both written under
    /// <c>.sisyphos/launch/</c> first, so what Windows will run is readable before it runs.
    /// </remarks>
    private static int AutostartVerb(SisyphosPaths paths, string[] args)
    {
        var name = Autostart.TaskName(paths);

        if ((args.Contains("--on") || args.Contains("--off")) &&
            Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") is { Length: > 0 } chair)
        {
            Console.Error.WriteLine($"This is the {chair} chair. What runs on this machine at logon is the operator's to decide.");
            return 2;
        }

        if (args.Contains("--off"))
        {
            var deleted = Shell.Run("schtasks", ["/Delete", "/TN", name, "/F"], paths.RepositoryRoot, TimeSpan.FromSeconds(30));
            Console.WriteLine(deleted.Ok
                ? $"Removed '{name}'. After a reboot nothing brings this pair back until you start it."
                : $"'{name}' could not be removed: {deleted.Tail(2)}");
            return deleted.Ok ? 0 : 1;
        }

        if (args.Contains("--on"))
        {
            return Register(paths, enabled: !args.Contains("--disabled")) ? 0 : 1;
        }

        var query = Shell.Run("schtasks", ["/Query", "/TN", name, "/FO", "LIST"], paths.RepositoryRoot, TimeSpan.FromSeconds(30));
        Console.WriteLine(query.Ok
            ? query.Output.Trim()
            : $"'{name}' is not registered: after a reboot, nothing brings this pair back. `sisyphos autostart --on` does.");
        return 0;
    }

    /// <summary>Writes the launcher and the task, then asks Task Scheduler to take it.</summary>
    /// <param name="enabled">False registers it without it ever running — to try the registration itself.</param>
    private static bool Register(SisyphosPaths paths, bool enabled)
    {
        var name = Autostart.TaskName(paths);
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "sisyphos.exe");

        Directory.CreateDirectory(paths.LaunchDirectory);
        File.WriteAllText(
            Autostart.LauncherFile(paths),
            Autostart.Launcher(paths, exe, new SelfBuild(paths).ThisIsTheToolItself()).ReplaceLineEndings("\r\n"),
            new UTF8Encoding(false));

        // UTF-16 with a BOM, because the XML says so and Task Scheduler believes it.
        var xml = Path.Combine(paths.LaunchDirectory, "autostart.xml");
        File.WriteAllText(xml, Autostart.TaskXml(paths, $"{Environment.UserDomainName}\\{Environment.UserName}", enabled), Encoding.Unicode);

        var created = Shell.Run("schtasks", ["/Create", "/TN", name, "/XML", xml, "/F"], paths.RepositoryRoot, TimeSpan.FromSeconds(30));
        if (!created.Ok)
        {
            Console.Error.WriteLine($"Task Scheduler refused '{name}': {created.Tail(2)}");
            Console.Error.WriteLine("It runs at the highest level, so registering it needs an elevated terminal.");
            return false;
        }

        Console.WriteLine($"registered  {name}{(enabled ? string.Empty : "  (disabled: it will never run)")}");
        Console.WriteLine($"runs        {Autostart.LauncherFile(paths)}");
        Console.WriteLine("            a minute after you log on, elevated, with no time limit — the bridge brings the chairs back itself");
        return true;
    }

    /// <summary>What `sleep` and `cadence` send: when, why, and who is asking.</summary>
    private static object WakeBody(string[] args) => new
    {
        chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
        why = Argument(args, "--why"),
        candle = Argument(args, "--candle"),
        @in = Argument(args, "--in"),
        until = Argument(args, "--until"),
        every = Argument(args, "--every"),
        settle = Argument(args, "--settle"),
        offset = Argument(args, "--offset"),
        session = Environment.GetEnvironmentVariable("SISYPHOS_SESSION"),
        stop = args.Contains("--stop"),
    };

    /// <summary>
    /// What time it is, and when the candles close — computed here, with no bridge and no cost.
    /// </summary>
    /// <remarks>
    /// ⚠️ A session has no clock of its own. It knows the time only if something tells it, and the
    /// question "how long until the next hourly close" answered from inside a model is arithmetic on
    /// a time it made up. This is the tool measuring, and it works with nothing running.
    /// </remarks>
    private static int Clock(string[] args)
    {
        var now = DateTimeOffset.UtcNow;
        Console.WriteLine($"now       {WakeCall.Clock(now)}");

        TimeSpan offset;
        try
        {
            offset = WakeRules.Offset(Argument(args, "--offset"));
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        IEnumerable<Timeframe> frames;
        if (Argument(args, "--candle") is { } asked)
        {
            try
            {
                frames = [Timeframe.Parse(asked)];
            }
            catch (FormatException e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }
        else
        {
            frames = ((string[])["M1", "M5", "M15", "M30", "H1", "H4", "D1", "W1", "MN1"]).Select(Timeframe.Parse);
        }

        var settle = TimeSpan.Zero;
        if (Argument(args, "--settle") is { } settleText && !Durations.TryParse(settleText, out settle))
        {
            Console.Error.WriteLine($"'{settleText}' is not a span of time. Write it like 5s or -30s.");
            return 1;
        }

        Console.WriteLine(offset == TimeSpan.Zero
            ? "candles   cut in UTC, the way crypto exchanges cut them"
            : $"candles   cut at UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}");
        Console.WriteLine();

        foreach (var frame in frames)
        {
            var next = frame.NextClose(now, offset);
            var last = frame.LastClose(now, offset);

            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var lands = settle != TimeSpan.Zero
                ? string.Create(invariant, $"   (a wake lands at {(next + settle).UtcDateTime:HH:mm:ss}Z)")
                : string.Empty;

            Console.WriteLine(string.Create(
                invariant,
                $"{frame.Name,-5} last close {last.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z   next {next.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z   in {Durations.Describe(next - now)}{lands}"));
        }

        Console.WriteLine();
        Console.WriteLine("To sleep until one of these: sisyphos sleep --candle H1 --why \"what I will do then\"");
        return 0;
    }

    private static int Quota(SisyphosPaths paths, string[] args)
    {
        var phrase = Argument(args, "--phrase");
        return phrase is null
            ? Talk(paths, "GET", "quota", null)
            : Talk(paths, "POST", "quota", new
            {
                phrase,
                chair = Argument(args, "--chair") ?? Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") ?? "worker",
            });
    }

    /// <summary>Sends one call to the running SISYPHOS and prints exactly what came back.</summary>
    private static int Talk(SisyphosPaths paths, string method, string path, object? body)
    {
        if (BridgeClient.Find(paths) is not { } bridge)
        {
            Console.Error.WriteLine(
                "No SISYPHOS is running here. Its absence is the answer: nothing is listening, so " +
                "there is no turn to close and no verdict to give. Start one with `sisyphos serve`.");
            return 2;
        }

        var reply = method == "GET" ? bridge.Get(path) : bridge.Post(path, body);
        Console.WriteLine(Readable(reply.Body));
        return reply.Ok ? 0 : 1;
    }

    /// <summary>
    /// Prints the long text fields as text instead of as escaped JSON.
    /// </summary>
    /// <remarks>
    /// ⚠️ The dossier is the thing a supervisor actually reads, and inside JSON it arrives with
    /// every newline escaped and every accent turned into a code point. A supervisor asked to judge a turn
    /// from that is being charged tokens to decode a transport format. The JSON is still printed
    /// for everything else, because a machine reading this wants the structure.
    /// </remarks>
    private static string Readable(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            foreach (var field in (string[])["dossier", "text", "explanation", "message"])
            {
                if (document.RootElement.ValueKind is JsonValueKind.Object &&
                    document.RootElement.TryGetProperty(field, out var value) &&
                    value.ValueKind is JsonValueKind.String &&
                    value.GetString() is { Length: > 0 } text &&
                    text.Contains('\n'))
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON at all: print whatever came back rather than swallowing it.
        }

        return json;
    }

    /// <summary>
    /// The hand: clicks inside a named window, by the control's own name where it can.
    /// </summary>
    /// <remarks>
    /// ⚠️ It runs in this process rather than through the bridge, and that is deliberate. Input to
    /// an elevated window requires an elevated sender, and the CLI is what the operator elevates
    /// when they need it — routing it through a bridge that might be running unelevated would move
    /// the failure somewhere it cannot be seen.
    /// </remarks>
    private static int Hand(SisyphosPaths paths, string[] args)
    {
        var window = Argument(args, "--window");
        if (string.IsNullOrWhiteSpace(window))
        {
            Console.Error.WriteLine("Which window? The hand only ever acts inside a named one.");
            return 1;
        }

        var hand = new WindowsDesktopHand();

        if (args.Contains("--inspect"))
        {
            var inside = hand.WhatIsInThere(window);
            Console.WriteLine(inside.Count == 0
                ? $"Nothing with a name inside '{window}' — or no window is called that."
                : string.Join(Environment.NewLine, inside));

            return inside.Count == 0 ? 2 : 0;
        }

        if (args.Contains("--never-click"))
        {
            Console.WriteLine(string.Join(Environment.NewLine, NeverClick.Read()));
            return 0;
        }

        var target = new HandTarget(
            window,
            Argument(args, "--element"),
            int.TryParse(Argument(args, "--x"), out var x) ? x : null,
            int.TryParse(Argument(args, "--y"), out var y) ? y : null);

        var result = new HandLog(paths).Act(hand, target);

        Console.WriteLine(result.Says);
        if (result.Before.Length > 0)
        {
            Console.WriteLine($"before  {result.Before}");
            Console.WriteLine($"after   {result.After}");
        }

        return result.Clicked ? 0 : 3;
    }

    private static int SkillVerb(SisyphosPaths paths, string[] args)
    {
        var skills = new ChairSkills(paths);

        if (args.Contains("--list") || args.Length == 1)
        {
            foreach (var skill in skills.All())
            {
                Console.WriteLine($"{skill.Name,-40} {skill.State,-9} {skill.What}");
                if (skill.Why.Length > 0)
                {
                    Console.WriteLine($"{string.Empty,-40} {skill.Why}");
                }
            }

            return 0;
        }

        if (Argument(args, "--approve") is { } approve)
        {
            var verdict = skills.Approve(approve, new CharterStore(paths).Read().Charter);
            Console.WriteLine(verdict.Because);
            return verdict.Accepted ? 0 : 2;
        }

        if (Argument(args, "--remove") is { } remove)
        {
            skills.Remove(remove);
            Console.WriteLine($"{remove} removed. Deleting the folder is the whole of the undo.");
            return 0;
        }

        var name = Argument(args, "--propose");
        var body = Argument(args, "--body") ?? (Argument(args, "--from") is { } file ? File.ReadAllText(file) : null);

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(body))
        {
            Console.Error.WriteLine("Propose with --propose <name> --body <s> (or --from <file>), --what <s> and --because <s>.");
            return 1;
        }

        try
        {
            var proposed = skills.Propose(
                Chair(args, "--chair") ?? ChairKind.Worker,
                name,
                Argument(args, "--what") ?? name,
                body,
                Argument(args, "--because") ?? string.Empty);

            Console.WriteLine($"{proposed.Name} proposed. It is not installed: the supervisor approves it.");
            return 0;
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int IdentityVerb(SisyphosPaths paths, string[] args)
    {
        var vault = new IdentityVault(paths);

        if (args.Contains("--audit"))
        {
            Console.WriteLine(string.Join(Environment.NewLine, vault.Audit()));
            return 0;
        }

        if (args.Contains("--list") || args.Length == 1)
        {
            var attached = vault.Attached();
            Console.WriteLine(attached.Count == 0
                ? "Nothing is attached. Absence is a no: do not invent one."
                : string.Join(Environment.NewLine, attached));

            return 0;
        }

        // ⚠️ Attaching is the operator's, and it is the only way anything gets in here. There is no
        // verb that creates an identity, on purpose.
        if (Argument(args, "--attach") is { } site && Argument(args, "--field") is not null)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--field", StringComparison.OrdinalIgnoreCase) &&
                    args[i + 1].Split('=', 2) is [var key, var value])
                {
                    fields[key] = value;
                }
            }

            vault.Attach(new AttachedIdentity(site, fields, Argument(args, "--note") ?? string.Empty));
            Console.WriteLine($"Attached for '{site}': {string.Join(", ", fields.Keys)}. Values are never printed.");
            return 0;
        }

        if (Argument(args, "--detach") is { } gone)
        {
            vault.Detach(gone);
            Console.WriteLine($"'{gone}' withdrawn.");
            return 0;
        }

        var wanted = Argument(args, "--for");
        if (string.IsNullOrWhiteSpace(wanted))
        {
            Console.Error.WriteLine("Ask with --for <site> --why <what you are about to do>.");
            return 1;
        }

        var answer = vault.Ask(
            wanted,
            Chair(args, "--chair") ?? ChairKind.Worker,
            Argument(args, "--why") ?? string.Empty);

        Console.WriteLine(answer.Because);

        if (answer is { Granted: true, Identity: { } identity })
        {
            foreach (var (key, value) in identity.Fields)
            {
                Console.WriteLine($"{key}={value}");
            }
        }

        return answer.Granted ? 0 : 2;
    }

    private static int SelfVerb(SisyphosPaths paths, string[] args)
    {
        var self = new SelfBuild(paths);
        var promotion = new Promotion(paths);

        // ⚠️ The new binary introducing itself, and the reason it is the smallest verb here: it runs
        // as the FIRST thing a freshly swapped build ever does, so anything it needs is one more
        // thing that can be broken in the build being questioned. Starting, loading Core and reading
        // the state root is exactly the question the swap script is asking.
        if (args.Contains("--hello"))
        {
            Console.WriteLine(
                $"SISYPHOS is up, from {AppContext.BaseDirectory}, over {paths.RepositoryRoot}. " +
                $"{self.All().Count} candidate(s) on file.");

            return 0;
        }

        if (Argument(args, "--promote") is { } promote)
        {
            return TheOperatorMoves(args, act => promotion.Stage(promote, act), about: promote);
        }

        if (args.Contains("--swap"))
        {
            if (promotion.Waiting() is not { } waiting)
            {
                Console.Error.WriteLine(
                    "Nothing is staged. `sisyphos self --promote <id>` is where a candidate is agreed to.");

                return 2;
            }

            return TheOperatorMoves(args, promotion.Swap, about: waiting.CandidateId);
        }

        if (args.Contains("--rollback"))
        {
            return TheOperatorMoves(args, promotion.RollBack, about: OperatorAct.TheRollback);
        }

        if (Argument(args, "--discard") is { } discard)
        {
            self.Discard(discard);
            Console.WriteLine($"{discard} discarded, worktree removed.");
            return 0;
        }

        if (args.Contains("--prove"))
        {
            Console.WriteLine("Building and gating a candidate in a worktree. The running copy is not touched.");
            var candidate = self.Prove();

            Console.WriteLine($"{candidate.Id}  {candidate.State}");
            Console.WriteLine(candidate.Says);

            if (candidate.State is CandidateState.WaitingForAClick)
            {
                Console.WriteLine();
                Console.WriteLine(promotion.HowToPromote(candidate));
            }

            return candidate.State is CandidateState.Failed ? 2 : 0;
        }

        Console.WriteLine(self.ThisIsTheToolItself()
            ? "This project is SISYPHOS itself. `sisyphos self --prove` builds a candidate in a worktree."
            : "This project is not SISYPHOS, so there is no self-build here.");

        foreach (var candidate in self.All())
        {
            Console.WriteLine($"{candidate.Id}  {candidate.State,-18} {candidate.Says}");
        }

        if (promotion.Waiting() is { } staged)
        {
            Console.WriteLine();
            Console.WriteLine($"staged: {staged.CandidateId} — {staged.Says}");
            Console.WriteLine($"the swap is written out in {promotion.SwapScript}, and you run it.");
        }

        if (promotion.CanRollBack)
        {
            Console.WriteLine(
                $"a binary is kept in {promotion.PreviousDirectory}. `self --rollback` puts it back, " +
                "and it needs no build.");
        }

        return 0;
    }

    /// <summary>
    /// The three verbs that move a binary, and the one thing they all have in common.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Nothing promotes a candidate by itself, and this is that rule on the way in.</b> The
    /// sentence has to be typed, it names the build being agreed to, and it is refused outright
    /// inside a chair — a session running this is the pair promoting itself, which is the one thing
    /// the design says never happens.
    ///
    /// ⚠️ And the honest part, because pretending otherwise is how this gets worse rather than
    /// better: <b>a typed sentence is not proof that a human typed it.</b> Anything with a shell can
    /// type. What actually holds is structural and lives in Core — no code there can make an
    /// <see cref="OperatorAct"/>, so no automatic path reaches any of this, whatever it types. The
    /// checks here are the ones that stop the ordinary accident; the one that stops the determined
    /// case is that the key can only come from outside.
    /// </remarks>
    private static int TheOperatorMoves(string[] args, Func<OperatorAct, PromotionRecord> move, string about)
    {
        if (Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") is { Length: > 0 } chair)
        {
            Console.Error.WriteLine(
                $"This is the {chair} chair, and a chair does not promote a build. Ask for it in your " +
                "envelope and leave it with the operator: the first time this goes wrong, it goes wrong " +
                "by deleting the thing that would have fixed it.");

            return 2;
        }

        if (Argument(args, "--i-am-the-operator") is not { } typed)
        {
            Console.Error.WriteLine(
                "This moves a binary. To agree to it, add: " +
                $"--i-am-the-operator \"{OperatorAct.PhraseFor(about)}\"");

            return 2;
        }

        OperatorAct act;
        try
        {
            act = OperatorAct.Typed(about, typed);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        var record = move(act);
        Console.WriteLine($"{record.CandidateId}  {record.State}");
        Console.WriteLine(record.Says);

        return record.State is PromotionState.Failed ? 1 : 0;
    }

    private static int Gate(SisyphosPaths paths, string[] args)
    {
        var gate = new MachineGate(paths);

        if (args.Contains("--steps"))
        {
            foreach (var step in gate.Steps())
            {
                Console.WriteLine($"{step.Name,-12} {step.File} {step.Arguments}");
            }

            return 0;
        }

        // ⚠️ The reading is printed whole, pass or fail, and the exit code carries it too. An agent
        // that calls this gets the same fact the supervisor will get — which is the point: there is
        // no version of the measurement that only one of them can see.
        var reading = gate.Run();
        Console.WriteLine(reading.Render());
        Console.WriteLine();
        Console.WriteLine(new RepoFacts(paths).Read().Render());

        return reading.MeasuredAnything && reading.Passed ? 0 : 1;
    }

    private static int RecordAnswer(SisyphosPaths paths, string[] args)
    {
        // ⚠️ Only ever writes a marked, relayed answer. There is no way here to write an answer as
        // if the operator had typed it — that would be the tool forging the one voice it is not
        // allowed to speak in.
        if (!int.TryParse(Argument(args, "--q")?.TrimStart('Q', 'q'), out var number) ||
            Argument(args, "--text") is not { } text)
        {
            Console.Error.WriteLine("Needs --q <number> and --text \"<what the operator said>\".");
            return 1;
        }

        var heard = Argument(args, "--heard") ?? "in conversation";

        if (!new Interview(paths).RecordRelayedAnswer(number, text, heard))
        {
            Console.Error.WriteLine($"No open question Q{number}.");
            return 2;
        }

        Console.WriteLine($"Q{number} answered, marked as relayed ({heard}).");
        return 0;
    }

    private static int Brain(SisyphosPaths paths, string[] args)
    {
        var brain = new ProjectBrain(paths);

        if (args.Contains("--create"))
        {
            var made = brain.Ensure();
            Console.WriteLine($"brain     {made.Directory} ({made.Origin})");
        }

        Console.WriteLine(brain.Digest());
        Console.WriteLine(brain.BackupNotice());
        return 0;
    }

    // Knowledge, not Machine: a method called Machine would shadow the namespace it comes from.
    private static MachineKnowledge Knowledge(string[] args) => new(Argument(args, "--machine-root"));

    private static int Runbooks(string[] args)
    {
        Console.WriteLine(Knowledge(args).Digest(DateOnly.FromDateTime(DateTime.Now)));
        return 0;
    }

    private static int OneRunbook(string[] args)
    {
        var name = args.Length > 1 ? args[1] : Argument(args, "--name");
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Which one? `sisyphos runbook <name>`.");
            return 1;
        }

        var machine = Knowledge(args);
        if (machine.Open(name) is not { } runbook)
        {
            Console.Error.WriteLine($"Nothing written down here called '{name}'.");
            return 2;
        }

        // Confirming has to stay cheap or it does not happen, so it is a flag on reading rather
        // than a command of its own.
        if (args.Contains("--worked"))
        {
            runbook = machine.Confirm(runbook.Slug, DateOnly.FromDateTime(DateTime.Now))!;
        }

        Console.WriteLine(runbook.Render());
        return 0;
    }

    private static int Teach(string[] args)
    {
        var title = Argument(args, "--title");
        var command = Argument(args, "--command");

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(command))
        {
            Console.Error.WriteLine("A runbook needs --title and --command. Optional: --name, --precondition, --looks-right, --goes-wrong.");
            return 1;
        }

        var taught = Knowledge(args).Teach(new Runbook(
            Argument(args, "--name") ?? title,
            title,
            command,
            Many(args, "--precondition"),
            Argument(args, "--looks-right") ?? "not recorded yet",
            Many(args, "--goes-wrong"),

            // ⚠️ Never dated by the act of writing it down. A runbook is confirmed by someone
            // running it, and dating it here would make every guess look checked.
            args.Contains("--worked") ? DateOnly.FromDateTime(DateTime.Now) : null));

        Console.WriteLine($"{taught.Slug}: {taught.Title}");
        Console.WriteLine(taught.NeverConfirmed ? "never confirmed — run it and pass --worked" : "confirmed today");
        return 0;
    }

    private static int Projects(SisyphosPaths paths, string[] args)
    {
        var machine = Knowledge(args);

        if (args.Contains("--add"))
        {
            var root = Argument(args, "--add") ?? paths.RepositoryRoot;
            var brain = new ProjectBrain(new SisyphosPaths(root));
            var vault = brain.Locate();

            var added = machine.Register(new KnownProject(
                Argument(args, "--name") ?? brain.ProjectName,
                Path.GetFullPath(root),
                vault.Origin == VaultOrigin.Missing ? null : vault.Directory,
                Argument(args, "--is") ?? "no description recorded"));

            Console.WriteLine($"remembered {added.Name} at {added.Root}");
        }

        foreach (var project in machine.Projects())
        {
            Console.WriteLine($"{project.Name,-16} {project.OneLine}");
            Console.WriteLine($"{string.Empty,-16} {project.Root}");
            Console.WriteLine($"{string.Empty,-16} brain: {project.Vault ?? "none recorded"}");
        }

        return 0;
    }

    private static int Recall(string[] args)
    {
        var project = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal)
            ? args[1]
            : Argument(args, "--project");

        if (string.IsNullOrWhiteSpace(project))
        {
            Console.Error.WriteLine("Whose brain? `sisyphos recall <project> [--note <part of a title>]`.");
            return 1;
        }

        var machine = Knowledge(args);

        if (Argument(args, "--note") is { } note)
        {
            var found = machine.ReadNote(project, note);
            if (found is null)
            {
                Console.Error.WriteLine($"No note matching '{note}' in {project}'s brain.");
                return 2;
            }

            Console.WriteLine(found);
            return 0;
        }

        Console.WriteLine(machine.Recall(project));
        return 0;
    }

    private static IReadOnlyList<string> Many(string[] args, string name)
    {
        var found = new List<string>();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(args[i + 1]);
            }
        }

        return found;
    }

    private static int Amend(SisyphosPaths paths, string[] args)
    {
        var clause = Argument(args, "--clause");
        if (string.IsNullOrWhiteSpace(clause))
        {
            Console.Error.WriteLine("Which clause? Pass --clause.");
            return 1;
        }

        var text = Argument(args, "--text")
            ?? (Argument(args, "--to") is { } file ? File.ReadAllText(file) : null);

        if (string.IsNullOrWhiteSpace(text))
        {
            Console.Error.WriteLine("What should it say? Pass --text or --to <file>.");
            return 1;
        }

        var result = new CharterStore(paths).Amend(clause, Argument(args, "--raises"), text);

        Console.WriteLine(result.Reason);
        if (!result.Accepted)
        {
            return 2;
        }

        Console.WriteLine($"previous  {result.HistoryFile}");
        return 0;
    }

    private static int Chairs(SisyphosHost host, PairLauncher launcher, string[] args)
    {
        foreach (var kind in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
        {
            var session = host.Resume(kind);
            var window = session is null ? null : launcher.Adopt(kind);

            Console.WriteLine(
                $"{kind,-11} {session?.Id ?? "-",-14} {(window is null ? "no window" : window.ToString())}");
        }

        return 0;
    }

    private static int List(IChairWindows windows)
    {
        var found = windows.Find("SISYPHOS");
        if (found.Count == 0)
        {
            Console.WriteLine("No SISYPHOS windows on screen.");
            return 0;
        }

        foreach (var window in found)
        {
            Console.WriteLine(window.ToString());
        }

        return 0;
    }

    private static ChairKind? Chair(string[] args, string name = "--chair") =>
        Argument(args, name)?.ToLowerInvariant() switch
        {
            "supervisor" => ChairKind.Supervisor,
            "worker" => ChairKind.Worker,
            _ => null,
        };

    private static string? Argument(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static int Usage()
    {
        Console.WriteLine(
            """
            sisyphos — the pair's hands and mouth.

              start  --text "<what you want done>"             the whole night, in one command
                     | --text-file <file>                      the same words, from a file (UTF-8)
                     [--root <dir>] [--ask-me]                 --ask-me keeps buttons waiting for you
                                                               on a project that already has a pair, the
                                                               words are an order added to its charter
                     [--local | --push | --pr] [--public]      where accepted work goes (default: a PR on
                                                               a private GitHub repository, when gh is ready;
                                                               a project that already had a pair keeps its own)
              publish [--local | --push | --pr] [--public]      shows or changes where accepted work goes
              report [--since 12h]                              the morning: commits, verdicts and their depth,
                                                                what was asked without you, the clock, the stop
              autostart [--on | --off]                          brings the pair back by itself at logon
                                                                (start --autostart does it too; needs elevation)
              open   --chair supervisor|worker [--root <dir>]   opens the chair's window
              close  --chair supervisor|worker [--root <dir>]   closes it, by window, never by process
              trust  [--grant] [--because "<why>"]               whether Claude Code opens here without asking
              submit --chair supervisor|worker                   presses enter on text left in its prompt
              recover [--chair supervisor|worker]                puts the pair back after a power cut
              serve  [--copy]                                    the bridge; --copy when working on SISYPHOS itself
              chairs [--root <dir>]                             what each seat holds, and where it is
              say    --to supervisor|worker --text <s> | --file <f>
                     [--from <chair>] [--tool] [--never-steal]  types it into that chair's window
              charter [--seed "<what the operator said>"]        prints the delegation in force
              amend  --clause <name> --raises "<capability>"
                     --text <s> | --to <file>                   changes it, if it may be changed
              ask    --q "<question>" --why "<what changes>"
                     --anyway "<what you are doing meanwhile>"   asks the operator, and returns now
              answers [--mark-seen]                             what the operator answered, verbatim
              answered --q <n> --text <s> [--heard <where>]     records an answer given elsewhere
              brain  [--create]                                 the map of this project's brain
              runbooks                                          what this machine knows how to do
              runbook <name> [--worked]                         opens one; --worked dates it today
              teach  --title <s> --command <s> [--name <s>]
                     [--precondition <s>] [--looks-right <s>]
                     [--goes-wrong <s>] [--worked]              writes one down
              projects [--add <dir>] [--name <s>] [--is <s>]    the projects this machine knows
              recall <project> [--note <part of a title>]       reads another project's brain
              gate   [--steps]                                  runs the machine gate, here, now
              serve                                             runs the bridge until Ctrl+C
              brief  [--chair <c>]                              who am I, which cycle, am I parked
              mission --to <chair> --text <s>                   opens that chair's turn and delivers it
              turn   --did <s> --why <s> --files <s>
                     --claims <s> --unsure <s> --next <s>       closes my turn. --unsure is required
              verdict --turn <id> --accept|--return
                     --why <s> [--next <s>] [--rung <r>]        judges a turn, and delivers it
                     [--candle H1 | --in 15m | --until 09:30]   ...or holds the next mission until then
              clock  [--candle H1] [--offset +3] [--settle 5s]  what time it is, and when candles close
              sleep  --candle H1 | --in 15m | --until 09:30
                     --why "<what I will do when woken>"        the tool wakes me then; asleep costs nothing
                     [--settle 5s] [--offset +3]
              cadence --candle H1 | --every 30m --why <s>       wakes me on every close until --stop
              cadence --stop
              alarms                                            who is asleep, until when, and the clock's log
              stop   [--why "<why>"]                            stops everything now (I3). Works with no bridge
              go     --i-am-the-operator "yes, resume the pair" starts it again. The operator only
              quota  [--phrase "<what you were told>"]          parks the pair, or says if it is parked
              journal [--push]                                  what has not left this machine yet
              wires  [--chair <c>]                              what the tool is seeing right now
              ceiling [--chair <c>]                             how full my context window is
              handoff --note "<what I know and never wrote>"    what my successor reads
              rotate [--chair <c>]                              moves a rotation along by hand
              button --title <s> --command <s>                  asks for a command I cannot run
              button --click <id>                               the operator runs one
              buttons                                           what has been asked for, and the policy
              hand   --window <title> --element <name>          clicks it by name, inside that window
              hand   --window <title> --x <n> --y <n>           last resort: a point from its corner
              hand   --window <title> --inspect                 what is in there, so nobody guesses
              hand   --never-click                              the six things it will not touch
              skill  --propose <name> --what <s> --body <s>
                     --because <the real case>                  proposes something worth keeping
              skill  --approve <name> | --remove <name> | --list
              identity --for <site> --why <s>                   asks for what the operator attached
              identity --attach <site> --field k=v [--note <s>] the operator lends something
              identity --list | --detach <site> | --audit
              self   [--prove | --discard <id>]                 SISYPHOS working on SISYPHOS
              self   --promote <id> --i-am-the-operator "<s>"   stages it. Nothing is swapped
              self   --swap --i-am-the-operator "<s>"           puts the staged binary in place
              self   --rollback --i-am-the-operator "<s>"       puts the previous one back, no build
              self   --hello                                    the new binary introducing itself
              ran    --text "<command line>"                    tells the watch what I just ran
              watch  [--every <seconds>]                        live: who is working, on which model
              triage [--turn <id>]                              the floor for a turn, and why
              model  --chair <c> --to <model>                   asks that chair to switch model
              pair   [--ceiling <n>] [--model <m>] [--write]  the ceiling, the model plan and the effort
                     [--supervisor-ceiling <n>] [--worker-ceiling <n>]
                     [--supervisor-model <m>] [--worker-model <m>]  --supervisor-model pins every rung
                     [--reading/--sample/--inspection/--audit <m>]
                     [--effort|--supervisor-effort|--worker-effort low|medium|high|xhigh|max|default]
              windows                                           every SISYPHOS window on screen

            turn, verdict, brief and quota go through the running SISYPHOS. Without one, they say
            so and do nothing: no bridge means nothing is holding a turn to close.

            More verbs arrive with the items behind them.
            """);

        return 1;
    }

    /// <summary>Shows the ceiling and the model plan in force, and writes them down.</summary>
    /// <remarks>
    /// ⚠️ <c>--write</c> writes the WHOLE file, defaults included, rather than only the keys asked
    /// for. A partial file would be read back with the missing keys on the built-in defaults, and
    /// the operator would be reading a file that does not say what is actually in force — which is
    /// the one thing a settings file has to do.
    /// </remarks>
    private static int Pair(SisyphosPaths paths, string[] args)
    {
        PairConfig current;
        try
        {
            current = PairConfig.Read(paths);
        }
        catch (PairConfigUnreadable e)
        {
            Console.Error.WriteLine(e.Message);
            return 4;
        }

        // Effort is checked before anything is written: Claude Code ignores a level it does not know,
        // with a warning nobody reads in a chair's window.
        foreach (var flag in (string[])["--effort", "--supervisor-effort", "--worker-effort"])
        {
            if (Argument(args, flag) is { } given && !Effort.TryRead(given, out _))
            {
                Console.Error.WriteLine($"{flag} {given}: effort is one of {string.Join(", ", Effort.Levels)}, or default.");
                return 2;
            }
        }

        var supervisorModel = Argument(args, "--supervisor-model") ?? Argument(args, "--model");

        var wanted = current with
        {
            Ceilings = new Ceilings(
                Supervisor: Number(args, "--supervisor-ceiling") ?? Number(args, "--ceiling") ?? current.Ceilings.Supervisor,
                Worker: Number(args, "--worker-ceiling") ?? Number(args, "--ceiling") ?? current.Ceilings.Worker),
            Models = new ModelPlan(
                Reading: Argument(args, "--reading") ?? supervisorModel ?? current.Models.Reading,
                Sample: Argument(args, "--sample") ?? supervisorModel ?? current.Models.Sample,
                Inspection: Argument(args, "--inspection") ?? supervisorModel ?? current.Models.Inspection,
                Audit: Argument(args, "--audit") ?? supervisorModel ?? current.Models.Audit,
                Worker: Argument(args, "--worker-model") ?? Argument(args, "--model") ?? current.Models.Worker),
            Effort = new EffortPlan(
                Supervisor: Chosen(Argument(args, "--supervisor-effort") ?? Argument(args, "--effort"), current.Effort.Supervisor),
                Worker: Chosen(Argument(args, "--worker-effort") ?? Argument(args, "--effort"), current.Effort.Worker)),
        };

        // A flag left out keeps what was there; "default" says Claude Code's own, out loud.
        static string? Chosen(string? given, string? current) =>
            given is null ? current : Effort.TryRead(given, out var level) ? level : current;

        if (args.Contains("--write"))
        {
            wanted.Write(paths);
            Console.WriteLine($"written   {paths.PairFile}");
        }
        else if (wanted != current)
        {
            Console.Error.WriteLine("Nothing was written. Add --write to save these.");
        }

        Console.WriteLine(wanted.Render());

        if (!File.Exists(paths.PairFile))
        {
            Console.WriteLine();
            Console.WriteLine("No pair.json here, so these are the built-in defaults.");
        }

        // ⚠️ Said out loud because a running bridge holds the ceilings it read at startup. An operator
        // who edits the ceiling and watches the chair rotate at the old number would reasonably
        // conclude the setting does not work. Models and effort are read at every turn.
        if (File.Exists(paths.BridgeHandshakeFile))
        {
            Console.WriteLine();
            Console.WriteLine(
                "If a bridge is running: models and effort are read at each chair's next turn; the ceilings " +
                "were read at startup and need it restarted.");
        }

        return 0;
    }

    /// <summary>The model this chair opens on, out of the plan in force.</summary>
    /// <remarks>
    /// The worker gets its own. The supervisor gets the SHALLOW rung's model, because a supervisor
    /// starts by reading a dossier, and the ladder moves it up before the deep work if the turn
    /// earns it -- opening on the expensive one would buy audit prices for every cheap read.
    ///
    /// An unreadable pair.json opens on the built-in default rather than refusing. `serve` already
    /// refuses on that file, loudly, and refusing here as well would mean a broken settings file
    /// costs the operator the ability to open a window and look.
    /// </remarks>
    private static string ModelFor(SisyphosPaths paths, ChairKind chair) =>
        PairConfig.ReadOr(paths, PairConfig.Default).LaunchModelFor(chair);

    /// <summary>The effort a chair's window opens at, or null for Claude Code's own.</summary>
    private static string? EffortFor(SisyphosPaths paths, ChairKind chair) =>
        PairConfig.ReadOr(paths, PairConfig.Default).Effort.For(chair);

    private static int? Number(string[] args, string name) =>
        int.TryParse(Argument(args, name)?.Replace("_", string.Empty).Replace(",", string.Empty), out var n) ? n : null;


    /// <summary>
    /// One command: prepare the folder, open both chairs, hand out the first mission, and stay up.
    /// </summary>
    /// <remarks>
    /// ⚠️ The whole point is that there is nothing after it. Everything this does was already
    /// possible in seven commands across two terminals, and six of those seven asked the operator
    /// about something they had no opinion on. A loop built to remove the human from the night
    /// cannot need the human to assemble it.
    ///
    /// It is safe to run again on a folder that already has a pair: every preparation step is
    /// idempotent, chairs already seated are adopted rather than replaced, and a charter already in
    /// force is left exactly alone.
    /// </remarks>
    private static int Start(SisyphosHost host, PairLauncher launcher, SisyphosPaths paths, string[] args)
    {
        // Another folder is another delegation: a chair starting a pair somewhere else is the pair
        // choosing its own next project, which the Charter keeps for the operator.
        if (Environment.GetEnvironmentVariable("SISYPHOS_CHAIR") is { Length: > 0 } inside)
        {
            Console.Error.WriteLine($"This is the {inside} chair. Starting a pair is the operator's to do.");
            return 2;
        }

        string objective;
        try
        {
            objective = Argument(args, "--text") ?? Argument(args, "--do") ?? TextFile(args) ?? string.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The text file could not be read: {e.Message}");
            return 1;
        }

        Console.WriteLine($"project   {paths.RepositoryRoot}");

        // ⚠️ Before the words go anywhere a chair re-reads. What the operator types becomes the
        // charter's objective, and the charter is in every briefing of every session for the life of
        // the project — so a key pasted into it would be repeated for ever, against clause I5. The key
        // goes to a file of its own, and the words carry the path.
        var aside = Secrets.SetAside(objective, Path.Combine(paths.StateRoot, "secrets"));
        objective = aside.Text;
        foreach (var file in aside.Files)
        {
            Console.WriteLine($"{"secret",-10}set  put in {file} — the pair reads it from there; it never enters the charter or a briefing");
        }

        // Continuing a session and starting one are the same command, and this is where they part: a
        // charter already in force means these words are an order for a pair that has a history.
        var continuing = new CharterStore(paths).Read().Exists;

        foreach (var step in new StandingStart(paths).Prepare(
                     objective,
                     handsOff: !args.Contains("--ask-me"),
                     publication: PublicationFor(paths, objective, args),
                     github: new GitHubCli()))
        {
            Console.WriteLine($"{step.Name,-10}{(step.Done ? "set" : "kept")}  {step.Says}");
        }

        // So the operator's window lists it, whichever way it was started.
        new SessionRegistry().Remember(paths.RepositoryRoot);

        if (args.Contains("--autostart"))
        {
            Console.WriteLine($"{"autostart",-10}{(Register(paths, enabled: true) ? "set" : "FAILED")}  at every logon, the pair for this project comes back by itself");
        }

        if (!new CharterStore(paths).Read().Exists)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "There is no charter and nothing to seed one from. Say what you want done: " +
                "`sisyphos start --text \"finish the project\"`.");
            return 2;
        }

        // ⚠️ An order for a pair that already has a history is added to its charter, never used to
        // replace it — the objective may have been read and refined over many cycles — and it reaches
        // the supervisor, whose job is turning orders into missions, through the bridge.
        if (continuing && !string.IsNullOrWhiteSpace(objective))
        {
            var order = new OperatorOrders(paths).Give(objective, OperatorAct.Ran(OperatorAct.TheOrder, "sisyphos start"));
            Console.WriteLine($"{"order",-10}set   {order.Id} is in the charter's objective now; the supervisor is handed it as soon as its window is up");
        }

        // ⚠️ Before the chairs, never after. A chair that opens while its own model is still being
        // worked out is a chair on the operator's default, and the only fix from there is typing
        // /model into a window that has already started charging for the wrong one.
        Console.WriteLine();
        var seatings = PairSeating.Seat(
            host,
            launcher,
            chair => new Dictionary<string, string>
            {
                ["SISYPHOS_CHAIR"] = chair.ToString().ToLowerInvariant(),
                ["SISYPHOS_ROOT"] = paths.RepositoryRoot,

                // Where the brake is, for anything a chair starts: a bot checks this file on every
                // loop and exits when it exists. That is how I3 reaches a process SISYPHOS did not
                // start itself.
                ["SISYPHOS_STOP_FILE"] = new StopSign(paths).File,
            },
            chair => ChairLaunchPlanner.CommandFor(ModelFor(paths, chair), EffortFor(paths, chair)));

        // What a window was opened on is what the host believes it runs, so the first mission does not
        // type a /model or an /effort into a chair that is already there.
        foreach (var opened in seatings.Where(s => s.Outcome is SeatingOutcome.Opened))
        {
            host.SetModel(opened.Chair, ModelFor(paths, opened.Chair));
            host.SetEffort(opened.Chair, EffortFor(paths, opened.Chair) ?? Effort.Automatic);
        }

        foreach (var seating in seatings)
        {
            var word = seating.Outcome switch
            {
                SeatingOutcome.Kept => "kept",
                SeatingOutcome.LeftToRecovery => "back",
                SeatingOutcome.Opened => "open",
                _ => "FAILED",
            };

            (seating.Outcome is SeatingOutcome.Failed ? Console.Error : Console.Out)
                .WriteLine($"{seating.Chair,-11}{word}  {seating.Says}");
        }

        if (seatings.Any(s => s.Outcome is SeatingOutcome.Failed))
        {
            return 4;
        }

        // Only a chair opened here, empty, needs to be told who it is. One that was kept is mid-work,
        // and one left to the recovery is told what happened by the recovery itself.
        return Serve(
            host,
            paths,
            args,
            brief: [.. seatings.Where(s => s.Outcome is SeatingOutcome.Opened).Select(s => s.Chair)],
            firstMission: continuing ? null : objective);
    }

    /// <summary>
    /// The text of <c>--text-file</c>, read as UTF-8 — and consumed, when the operator's window wrote it.
    /// </summary>
    /// <remarks>
    /// The window hands its prompt over in a file rather than on the command line, because an order
    /// is paragraphs with quotes and line breaks, and a command line is one line that cmd.exe
    /// re-parses. A file the window wrote lives in its own inbox and is deleted once read: it may
    /// carry a pointer to a key, and nothing needs a second copy of it. Any other file is the
    /// operator's, and is left exactly where it is.
    /// </remarks>
    private static string? TextFile(string[] args)
    {
        if (Argument(args, "--text-file") is not { } file)
        {
            return null;
        }

        var text = File.ReadAllText(file, Encoding.UTF8);

        if (string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(file))?.TrimEnd(Path.DirectorySeparatorChar),
                SessionRegistry.Inbox().TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(file);
        }

        return text;
    }

    /// <summary>
    /// Gets the opening assignment into the worker, waiting for the session to exist first.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>A freshly opened chair cannot be proved to have received anything.</b> The courier
    /// confirms a letter by finding a new prompt in the session's transcript, and a session that has
    /// never spoken has no transcript at all -- so on the very first delivery the proof can only
    /// ever say "not yet", the courier exhausts its patience, and it reports delivered:false for a
    /// paste that may well have landed. Measured on EMBERWAKE, 09/09/2026, twice.
    ///
    /// Re-sending is not the answer: the courier re-presses Enter on doubt, which is harmless, but
    /// re-pasting a whole briefing is not. So this waits for the session to be there before saying
    /// anything, and then says it once.
    ///
    /// The wait ends on whichever comes first -- a transcript appearing, or the patience running
    /// out. The timeout is not a guess about Claude Code's start-up so much as the point past which
    /// waiting longer stops being cheaper than trying.
    /// </remarks>
    private static void BriefChairs(
        SisyphosHost host,
        PairEngine engine,
        Courier courier,
        SisyphosPaths paths,
        IReadOnlyList<ChairKind> chairs,
        string? mission)
    {
        var seated = chairs
            .Where(chair => host.Resume(chair) is not null)
            .ToList();

        if (seated.Count == 0)
        {
            Console.Error.WriteLine("[brief] Nobody is seated, so there is nobody to brief.");
            return;
        }

        WaitForTheSessions(host, seated);

        var repo = new RepoFacts(paths);

        foreach (var chair in seated)
        {
            var text = ChairBriefing.For(host, engine, repo, paths, chair);

            // ⚠️ The worker's mission rides in the SAME letter as its briefing, rather than
            // following it. Two letters is two pastes and two Enters into a prompt that may still be
            // digesting the first, which is the shape of the swallowed-Enter failure this courier
            // already had once. One letter arrives or does not.
            if (chair is ChairKind.Worker)
            {
                if (host.ChairFor(chair).OpenTurn is { } already)
                {
                    // A session new to this chair, with a turn that was already in flight when the last
                    // one went: it is told who it is, and that the turn is its to finish.
                    text += Environment.NewLine + "=== YOUR TURN ===" + Environment.NewLine +
                            $"Turn {already.Id} was open when the session before you went, and it is yours now. " +
                            "Re-read the disk before trusting anything about it, then carry it on and close it with `sisyphos turn`.";
                }
                else
                {
                    // ⚠️ Never briefed without something to do. A worker told who it is and nothing
                    // else waits for a mission, and so does the supervisor, for a dossier: a pair that
                    // came back, looked healthy, and stood still until morning.
                    host.OpenTurn(chair, repo.Head());
                    text += Environment.NewLine + "=== YOUR FIRST MISSION ===" + Environment.NewLine +
                            (string.IsNullOrWhiteSpace(mission) ? CarryOn : mission);
                }
            }

            var sent = courier.Send(chair, chair, text, LetterKind.FromTool);

            Console.WriteLine(sent.Delivered
                ? $"[brief] {chair} briefed and confirmed."
                : $"[brief] {chair}: typed into the window, and the transcript did not confirm it in time. " +
                  "Look at that window: if the text is sitting in the prompt box unsent, press Enter once.");
        }
    }

    /// <summary>The worker's mission when it has to start and the operator said nothing new.</summary>
    private const string CarryOn =
        "No new words from the operator this time. Carry on with the objective in the charter: take the next " +
        "item in the order of work, and close the turn with `sisyphos turn` when there is something to judge.";

    /// <summary>
    /// Waits for the sessions to exist before anything is said to them.
    /// </summary>
    /// <remarks>
    /// ⚠️ A freshly opened chair cannot be proved to have received anything: the courier
    /// confirms a letter by finding a new prompt in the session's transcript, and a session that has
    /// never spoken has no transcript at all. So on a first delivery the proof can only ever say
    /// "not yet" until the patience runs out, and it reports a failure for a paste that may well
    /// have landed. Measured on EMBERWAKE, 09/09/2026, twice.
    ///
    /// Re-sending is not the answer. Re-pressing Enter is harmless and the courier already does it;
    /// re-pasting a whole briefing is not.
    /// </remarks>
    private static void WaitForTheSessions(SisyphosHost host, IReadOnlyList<ChairKind> chairs)
    {
        var ceiling = new CeilingWatch(host);
        var patience = TimeSpan.FromSeconds(120);
        var every = TimeSpan.FromSeconds(5);
        var waited = TimeSpan.Zero;

        Console.WriteLine("[brief] waiting for the sessions to come up...");

        while (waited < patience)
        {
            ceiling.LearnBoth();

            if (chairs.All(chair =>
                    host.ChairFor(chair).Current is { } session &&
                    ceiling.Trail.TranscriptFor(chair, session.Id) is not null))
            {
                break;
            }

            Thread.Sleep(every);
            waited += every;
        }
    }

}
