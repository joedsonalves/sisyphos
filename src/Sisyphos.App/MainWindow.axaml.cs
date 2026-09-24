using System.ComponentModel;
using System.Diagnostics;
using System.Text;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

using Sisyphos.Core;
using Sisyphos.Core.Bridge;
using Sisyphos.Core.Buttons;
using Sisyphos.Core.Delegation;
using Sisyphos.Core.Git;
using Sisyphos.Core.Launch;
using Sisyphos.Core.Localization;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Recovery;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Sessions;
using Sisyphos.Core.Skills;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Triage;
using Sisyphos.Core.Workspace;
using Sisyphos.Windows;

namespace Sisyphos.App;

/// <summary>What one chair looks like on screen. A view model, deliberately flat.</summary>
public sealed record ChairRow(string Heading, string State, string Model, string Window);

/// <summary>What one asked-for command looks like on screen.</summary>
public sealed record ButtonRow(string Id, string Title, string Command, string Why, bool Waiting, string RunLabel);

/// <summary>One session in the list. Records compare by value, so an unchanged list is not redrawn.</summary>
public sealed record SessionRow(string Root, string Name, string State, string Last)
{
    /// <summary>What a screen reader, and UI Automation, call the item: the project, not the record.</summary>
    public override string ToString() => Name;
}

/// <summary>Everything the window watches about the one session it is showing.</summary>
/// <remarks>
/// ⚠️ Built only for a session the operator picked, and dropped the moment they delete it: the host
/// under it creates the state folders when it is made, and a watcher left running on a deleted
/// session would bring its <c>.sisyphos</c> back on the next tick.
/// </remarks>
internal sealed class SessionView(SisyphosPaths paths)
{
    public SisyphosPaths Paths { get; } = paths;

    public SisyphosHost Host { get; } = new(paths, memory: new FileChairMemory(paths));

    public ButtonBoard Board { get; } = new(paths);

    public QuotaWatch Quota { get; } = new(paths);

    public RepoJournal Journal { get; } = new(paths, github: new GitHubCli());

    public SelfBuild Self { get; } = new(paths);

    public AlarmClock Alarms { get; } = new(paths);

    public StopSign Stop { get; } = new(paths);

    public Promotion Promotion { get; } = new(paths);
}

/// <summary>
/// The operator's window: every session on this machine, and the one they are looking at.
/// </summary>
/// <remarks>
/// ⚠️ <b>Everything on this screen was measured or recorded by the tool.</b> Nothing here is
/// obtained by asking a chair what it is doing, because asking costs a turn and watching costs
/// nothing. That is the second rule of the project, and this window is where the operator sees the
/// benefit of it.
///
/// ⚠️ <b>It reads the same state the CLI does, and it starts pairs through the CLI.</b> A chair's
/// launcher puts the directory of the process that planned it on the chair's PATH, so that
/// <c>sisyphos turn</c> resolves — and in this window's folder, <c>sisyphos</c> is this window.
/// A chair opened from here would have called the window with its envelope and never closed a turn.
/// So the window writes what only the operator may write — an order, a lifted stop — and hands every
/// start to <c>sisyphos start</c>, in a console of its own.
///
/// ⚠️ <b>It asked for this on 24/09/2026:</b> "I should be able to click that session after
/// start.bat and decide whether I continue or delete it", and "a field for the first order, where I
/// tell it to start working" — instead of a flag at the next start deciding for them.
/// </remarks>
public partial class MainWindow : Window
{
    private readonly SessionRegistry _registry = new();
    private readonly WindowPreferencesStore _preferences = new();
    private WindowPreferences _chosen;
    private bool _ready;
    private readonly Dictionary<string, (BridgeLife Life, int? Pid)> _bridges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _launched = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _cli;
    private readonly string? _asked;
    private readonly DispatcherTimer _refresh;
    private IReadOnlyList<SessionSummary> _sessions = [];
    private SessionView? _view;
    private string? _pendingPick;
    private string? _pendingSays;
    private List<string?> _supervisorModels = [];
    private List<string> _workerModels = [];
    private bool _picking;
    private bool _busy;
    private int _probing;
    private int _ticks;
    private Localizer _text;

    public MainWindow()
        : this(null, null)
    {
    }

    /// <param name="cli">Where <c>sisyphos.exe</c> is, as start.bat passes it. Found beside this build when not.</param>
    /// <param name="root">A session to open on, as the elevated restart passes it.</param>
    public MainWindow(string? cli, string? root)
    {
        AvaloniaXamlLoader.Load(this);

        _cli = FindCli(cli);
        _asked = root;

        // The operator's theme and language from the last time, before anything is drawn: a window that
        // flashed dark and then turned light would be the one thing the light theme is meant to spare.
        _chosen = _preferences.Read();
        _text = Localizer.For(_chosen.Language);
        Apply(_chosen.Theme);

        var picker = this.FindControl<ComboBox>("LanguagePicker")!;
        picker.ItemsSource = Localizer.Offered().Select(l => l.Name).ToList();
        picker.SelectedIndex = Localizer.Offered().ToList().FindIndex(l => l.Tag == _text.Language);

        Retranslate();
        RefreshSessions();

        // Opens on the session asked for, or on the one that moved last — the one the operator most
        // likely came to look at — or, with nothing on this machine yet, on the form that starts one.
        var first = root is not null && _sessions.FirstOrDefault(s => Same(s.Root, root)) is { } asked
            ? asked
            : _sessions.OrderByDescending(s => s.LastActivity ?? DateTimeOffset.MinValue).FirstOrDefault();

        if (first is not null)
        {
            Pick(first.Root);
        }
        else
        {
            ShowNewSession();
        }

        Probe();

        // ⚠️ A poll rather than events, and it is the right shape here: the things on this screen
        // change on disk, in other processes, and at times nothing in this process observes. One
        // second of staleness costs the operator nothing; an event system that misses a change made
        // by the CLI would cost them their trust in the screen.
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += (_, _) =>
        {
            _ticks++;

            if (_ticks % 3 == 0)
            {
                RefreshSessions();
            }

            // The bridges are asked less often than the disk is read: a probe is an HTTP call per
            // session, off this thread, and a bridge does not come or go every second.
            if (_ticks % 5 == 0)
            {
                Probe();
            }

            Refresh();
        };
        _refresh.Start();

        // From here on a pick is the operator's, and is remembered. Before, it was the window filling
        // its own selectors, and remembering that would pin the machine's language as if chosen.
        _ready = true;
    }

    // ---- language -----------------------------------------------------------------------------

    /// <summary>Puts every label back in the current language.</summary>
    /// <remarks>
    /// Called on startup and whenever the selector changes, so switching language does not need a
    /// restart. An interface that asks to be restarted to change its own language is one the
    /// operator changes once, wrongly, and then leaves.
    /// </remarks>
    private void Retranslate()
    {
        Text("Heading", "app.title");
        Text("Subtitle", "app.subtitle");
        Text("ElevationTitle", "elevation.warning");
        Text("ElevationExplain", "elevation.explain");
        Label("ElevateButton", "elevation.elevate");
        Label("AnywayButton", "elevation.anyway");

        Text("SessionsTitle", "sessions.title");
        Text("SessionsEmpty", "sessions.empty");
        Label("NewSessionButton", "sessions.new");

        Text("NewTitle", "new.title");
        Text("FolderLabel", "new.folder");
        this.FindControl<TextBox>("FolderBox")!.PlaceholderText = _text["new.folder.placeholder"];
        Label("BrowseButton", "new.browse");
        Text("FolderNote", "new.existing");
        Text("PromptLabel", "new.prompt");
        this.FindControl<TextBox>("PromptBox")!.PlaceholderText = _text["new.prompt.placeholder"];
        Text("PromptSecret", "secret.warning");
        Text("PublicationLabel", "new.publication");
        Label("PublicCheck", "new.public");
        Label("AutostartCheck", "new.autostart");
        Label("StartButton", "new.start");

        var publication = this.FindControl<ComboBox>("PublicationPicker")!;
        var chosen = Math.Max(0, publication.SelectedIndex);
        publication.ItemsSource = new[] { _text["new.pub.auto"], _text["new.pub.local"], _text["new.pub.push"], _text["new.pub.pr"] };
        publication.SelectedIndex = chosen;

        Text("ObjectiveTitle", "session.objective");
        this.FindControl<TextBox>("OrderBox")!.PlaceholderText = _text["session.order.placeholder"];
        Text("OrderSecret", "secret.warning");
        Label("DeleteButton", "session.delete");
        Text("DeleteExplain", "session.delete.explain");
        Label("DeleteYes", "session.delete.yes");
        Label("DeleteNo", "session.delete.no");

        Text("ModelsTitle", "models.title");
        Text("ModelsExplain", "models.explain");
        Text("SupervisorModelLabel", "chair.supervisor");
        Text("WorkerModelLabel", "chair.worker");
        Label("SaveModelsButton", "models.save");

        if (_view is { } shown)
        {
            // The choices are words too; loading them again puts them in the new language.
            LoadModels(shown);
        }

        Text("ButtonsTitle", "buttons.title");
        Text("SelfTitle", "self.title");
        Label("PromoteButton", "self.promote");
        Label("RollbackButton", "self.rollback");
        Label("PushButton", "journal.push");
        Text("Free", "watch.free");

        var themes = this.FindControl<ComboBox>("ThemePicker")!;
        var ready = _ready;
        _ready = false;
        themes.ItemsSource = new[] { _text["theme.dark"], _text["theme.light"], _text["theme.system"] };
        themes.SelectedIndex = (int)_chosen.Theme;
        _ready = ready;
        Label("StopButton", "stop.button");
        Label("ResumeButton", "stop.resume");
        Text("StopExplain", "stop.explain");
    }

    private void Text(string control, string key) => this.FindControl<TextBlock>(control)!.Text = _text[key];

    private void Label(string control, string key) => this.FindControl<ContentControl>(control)!.Content = _text[key];

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedIndex: >= 0 } picker)
        {
            return;
        }

        _text = Localizer.For(Localizer.Offered()[picker.SelectedIndex].Tag);

        // Only a pick is remembered. The window selecting the machine's language in its own picker at
        // startup is not the operator choosing it, and remembering it would stop the window following
        // the machine the day its language changes.
        if (_ready)
        {
            Remember(_chosen with { Language = _text.Language });
        }

        Retranslate();
        RefreshSessions(force: true);
        Refresh();
    }

    private void OnThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || sender is not ComboBox { SelectedIndex: >= 0 and <= 2 } picker)
        {
            return;
        }

        var theme = (WindowTheme)picker.SelectedIndex;
        Apply(theme);
        Remember(_chosen with { Theme = theme });
    }

    /// <summary>Puts the whole application on a theme. Every colour the window chose is a theme resource, so it repaints.</summary>
    private static void Apply(WindowTheme theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme switch
            {
                WindowTheme.Light => ThemeVariant.Light,
                WindowTheme.System => ThemeVariant.Default,
                _ => ThemeVariant.Dark,
            };
        }
    }

    private void Remember(WindowPreferences chosen)
    {
        _chosen = chosen;

        try
        {
            _preferences.Write(chosen);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not remembered means the next opening is dark, or in the machine's language. The choice
            // still holds for this one.
        }
    }

    // ---- the list -----------------------------------------------------------------------------

    private void RefreshSessions(bool force = false)
    {
        var sessions = new List<SessionSummary>();

        // A folder named on the command line is listed even if nothing registered it yet — the window
        // opened on a project is a window about that project.
        var roots = _registry.Roots().ToList();
        if (_asked is { } asked &&
            Directory.Exists(Path.Combine(asked, ".sisyphos")) &&
            !roots.Any(r => Same(r, asked)))
        {
            roots.Add(Path.GetFullPath(asked).TrimEnd(Path.DirectorySeparatorChar));
        }

        foreach (var root in roots)
        {
            try
            {
                sessions.Add(SessionSummary.Read(root));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file caught mid-write. The next refresh reads it; the list does not go blank.
                if (_sessions.FirstOrDefault(s => Same(s.Root, root)) is { } previous)
                {
                    sessions.Add(previous);
                }
            }
        }

        _sessions = sessions;

        var rows = sessions.Select(Row).ToList();
        var list = this.FindControl<ListBox>("SessionList")!;

        this.FindControl<TextBlock>("SessionsEmpty")!.IsVisible = rows.Count == 0;
        this.FindControl<Button>("StopButton")!.IsEnabled = sessions.Any(s => s.Stopped is null);

        if (_pendingPick is { } waiting && sessions.Any(s => Same(s.Root, waiting)))
        {
            // The form hands over to the session it started, and what it had to say goes with it:
            // a message left on a form that just disappeared is a message nobody reads.
            _pendingPick = null;
            Pick(waiting);
            this.FindControl<TextBlock>("SessionSays")!.Text = _pendingSays ?? string.Empty;
            _pendingSays = null;
            force = true;
        }

        if (!force && list.ItemsSource is IReadOnlyList<SessionRow> shown && shown.SequenceEqual(rows))
        {
            return;
        }

        // Refilling the list is not the operator clicking on it.
        _picking = true;
        list.ItemsSource = rows;
        list.SelectedIndex = _view is null ? -1 : rows.FindIndex(r => Same(r.Root, _view.Paths.RepositoryRoot));
        _picking = false;
    }

    private SessionRow Row(SessionSummary session)
    {
        var state = _bridges.TryGetValue(session.Root, out var bridge)
            ? bridge.Life switch
            {
                BridgeLife.Up when session.Stopped is not null => _text["session.upStopped"],
                BridgeLife.Up => _text["session.up"],
                BridgeLife.Stale => _text["session.stale"],
                _ => _text["session.off"],
            }
            : _text["session.checking"];

        var last = session.LastActivity is { } at
            ? _text.Format("session.last", Ago(DateTimeOffset.UtcNow - at))
            : _text["session.never"];

        return new SessionRow(session.Root, session.Name, state, last);
    }

    /// <summary>Asks every session's bridge whether it is there, off the UI thread.</summary>
    private void Probe()
    {
        if (Interlocked.Exchange(ref _probing, 1) == 1)
        {
            return;
        }

        var roots = _sessions.Select(s => s.Root).ToList();

        _ = Task.Run(() =>
        {
            var found = new Dictionary<string, (BridgeLife Life, int? Pid)>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                var paths = new SisyphosPaths(root);
                found[root] = (BridgeProbe.Ask(paths, TimeSpan.FromSeconds(1.5)), BridgeProbe.Read(paths)?.Pid);
            }

            Dispatcher.UIThread.Post(() =>
            {
                foreach (var (root, bridge) in found)
                {
                    _bridges[root] = bridge;
                }

                Volatile.Write(ref _probing, 0);
                RefreshSessions();
                Refresh();
            });
        });
    }

    private void OnSessionPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (!_picking && sender is ListBox { SelectedItem: SessionRow row })
        {
            Pick(row.Root);
        }
    }

    private void OnNewSession(object? sender, RoutedEventArgs e) => ShowNewSession();

    private void Pick(string root)
    {
        if (_view is null || !Same(_view.Paths.RepositoryRoot, root))
        {
            _view = new SessionView(new SisyphosPaths(root));
            LoadModels(_view);
            this.FindControl<TextBox>("OrderBox")!.Text = string.Empty;
            this.FindControl<TextBlock>("SessionSays")!.Text = string.Empty;
            this.FindControl<Border>("DeleteBand")!.IsVisible = false;
        }

        this.FindControl<ScrollViewer>("NewSessionPanel")!.IsVisible = false;
        this.FindControl<ScrollViewer>("SessionPanel")!.IsVisible = true;
        RefreshSessions(force: true);
        Refresh();
    }

    private void ShowNewSession()
    {
        _view = null;
        this.FindControl<ScrollViewer>("SessionPanel")!.IsVisible = false;
        this.FindControl<ScrollViewer>("NewSessionPanel")!.IsVisible = true;

        _picking = true;
        this.FindControl<ListBox>("SessionList")!.SelectedIndex = -1;
        _picking = false;
    }

    // ---- the session picked -------------------------------------------------------------------

    private void Refresh()
    {
        this.FindControl<Border>("ElevationBand")!.IsVisible =
            !new WindowsElevation().IsElevated && this.FindControl<Border>("ElevationBand")!.Tag is not "dismissed";

        if (_view is not { } view)
        {
            return;
        }

        var root = view.Paths.RepositoryRoot;
        SessionSummary session;
        try
        {
            session = SessionSummary.Read(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var bridge = _bridges.TryGetValue(root, out var known) ? known : ((BridgeLife Life, int? Pid)?)null;

        this.FindControl<TextBlock>("SessionName")!.Text = session.Name;

        // Where the work goes, beside the project it belongs to.
        this.FindControl<TextBlock>("Root")!.Text =
            root + "  ·  " + _text[session.Publication.Mode switch
            {
                PublishMode.Local => "publish.local",
                PublishMode.Push => "publish.push",
                _ => session.Publication.Public ? "publish.prPublic" : "publish.pr",
            }];

        this.FindControl<TextBlock>("SessionState")!.Text = bridge switch
        {
            null => _text["session.state.checking"],
            { Life: BridgeLife.Up } when session.Stopped is not null => _text["session.state.upStopped"],
            { Life: BridgeLife.Up } up => _text.Format("session.state.up", up.Pid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"),
            { Life: BridgeLife.Stale } => _text["session.state.stale"],
            _ => _text["session.state.off"],
        };

        this.FindControl<TextBlock>("SessionTurn")!.Text =
            (session.OpenTurn is { } turn ? _text.Format("session.turn", session.Cycle, turn) : _text.Format("session.noTurn", session.Cycle)) +
            (session.PendingOrders > 0 ? "  ·  " + _text.Format("session.pending", session.PendingOrders) : string.Empty);

        this.FindControl<TextBlock>("ObjectiveText")!.Text = session.Objective ?? _text["session.noObjective"];

        var words = this.FindControl<TextBox>("OrderBox")!.Text?.Trim() ?? string.Empty;
        var (label, enabled) = ContinueFor(session, bridge?.Life, words.Length > 0);
        var go = this.FindControl<Button>("ContinueButton")!;
        go.Content = label;
        go.IsEnabled = enabled;
        this.FindControl<Button>("DeleteButton")!.IsEnabled = !_busy;
        this.FindControl<TextBlock>("DeleteTitle")!.Text = _text.Format("session.delete.title", session.Name);

        RefreshChairs(view);
        RefreshBands(view);
        RefreshSelf(view);

        this.FindControl<TextBlock>("Policy")!.Text = _text.Format("buttons.policy", ButtonAllowlist.Load(view.Paths).Why);
        this.FindControl<ItemsControl>("Buttons")!.ItemsSource = view.Board.All()
            .OrderByDescending(b => b.State is ButtonState.Waiting)
            .Select(b => new ButtonRow(
                b.Id,
                b.Title,
                b.Command,
                b.State is ButtonState.Waiting ? _text["buttons.waiting"] + " — " + b.Why : b.Why,
                b.State is ButtonState.Waiting,
                _text["buttons.run"]))
            .ToList();
    }

    /// <summary>What the green button says, and whether it can be pressed.</summary>
    private (string Label, bool Enabled) ContinueFor(SessionSummary session, BridgeLife? life, bool words)
    {
        if (_busy)
        {
            return (_text["session.continue"], false);
        }

        // Just started from here: the bridge takes a few seconds to answer, and a second click in
        // that gap would start a second one.
        if (life is not BridgeLife.Up &&
            _launched.TryGetValue(session.Root, out var at) &&
            DateTimeOffset.UtcNow - at < TimeSpan.FromSeconds(25))
        {
            return (_text["session.wait"], false);
        }

        return life switch
        {
            null => ("…", false),
            BridgeLife.Up when session.Stopped is not null => (_text[words ? "session.resumeWithOrder" : "session.resume"], true),
            BridgeLife.Up => words ? (_text["session.send"], true) : (_text["session.running"], false),
            _ => (_text[words ? "session.continueWithOrder" : "session.continue"], true),
        };
    }

    private void RefreshChairs(SessionView view)
    {
        var chairs = new List<ChairRow>();

        // ⚠️ From pair.json, not from the host's belief. What a chair was last asked to run lives in the
        // bridge's process; this window's host never asked anything, so the belief here was always
        // empty and the line always read "—" while the pair was on a model the operator had chosen.
        var config = PairConfig.ReadOr(view.Paths, PairConfig.Default);

        foreach (var kind in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
        {
            view.Host.Resume(kind);
            var seat = view.Host.ChairFor(kind);
            var open = seat.OpenTurn;

            // ⚠️ Asleep is said in words, beside the turn. An idle chair with no turn and a chair asleep
            // until the H1 close look the same on a screen that only shows turns, and the operator
            // glancing at it at 3am would reasonably conclude the loop had stopped.
            // The operator's own clock and language here; WakeCall.Clock is the chairs' format.
            var asleep = view.Alarms.NapOf(kind) is { } nap ? "  ·  " + _text.Format("chair.asleep", nap.At.ToLocalTime().ToString("g")) : string.Empty;
            var rhythm = view.Alarms.CadenceOf(kind) is { } beat ? "  ·  " + _text.Format("chair.rhythm", beat.Rule.Describe()) : string.Empty;

            chairs.Add(new ChairRow(
                $"{_text[kind is ChairKind.Supervisor ? "chair.supervisor" : "chair.worker"]}  ·  " +
                $"{seat.Current?.Id ?? _text["chair.empty"]}",
                (open is null
                    ? _text["chair.idle"]
                    : _text.Format("chair.working", Elapsed(DateTimeOffset.UtcNow - open.OpenedAt))) + asleep + rhythm,
                _text.Format(
                    "chair.modelLine",
                    kind is ChairKind.Worker
                        ? config.Models.Worker
                        : config.Models.Pinned ?? _text.Format("chair.ladder", config.Models.Reading, config.Models.Audit),
                    config.Effort.For(kind) ?? _text["effort.short"]),
                seat.Window?.Title ?? string.Empty));
        }

        this.FindControl<ItemsControl>("Chairs")!.ItemsSource = chairs;
    }

    private void RefreshBands(SessionView view)
    {
        var stopped = view.Stop.Current();
        this.FindControl<Border>("StopBand")!.IsVisible = stopped is not null;
        if (stopped is not null)
        {
            this.FindControl<TextBlock>("StopTitle")!.Text = _text.Format("stop.title", stopped.By, stopped.At.ToLocalTime().ToString("g"));
            this.FindControl<TextBlock>("StopWhy")!.Text = stopped.Why;
        }

        if (view.Quota.Current() is { } parked)
        {
            this.FindControl<Border>("ParkedBand")!.IsVisible = true;
            this.FindControl<TextBlock>("ParkedTitle")!.Text = _text.Format("quota.parked", parked.Until.ToLocalTime().ToString("f"));
            this.FindControl<TextBlock>("ParkedExplain")!.Text = _text["quota.nothingFailed"];
        }
        else if (view.Alarms.Held() is { } held)
        {
            // The same band, because it is the same situation seen from the operator's chair: the
            // loop is waiting on purpose, and nothing is wrong.
            this.FindControl<Border>("ParkedBand")!.IsVisible = true;
            this.FindControl<TextBlock>("ParkedTitle")!.Text = _text.Format("clock.held", held.At.ToLocalTime().ToString("g"));
            this.FindControl<TextBlock>("ParkedExplain")!.Text = string.Empty;
        }
        else
        {
            this.FindControl<Border>("ParkedBand")!.IsVisible = false;
        }

        var unpushed = view.Journal.Unpushed();
        this.FindControl<Border>("UnpushedBand")!.IsVisible = unpushed > 0;
        this.FindControl<TextBlock>("UnpushedText")!.Text = _text.Format("journal.unpushed", unpushed);
    }

    /// <summary>
    /// SISYPHOS working on SISYPHOS: what is waiting, and the click that is the operator's act.
    /// </summary>
    /// <remarks>
    /// ⚠️ The click stages and stops. It does not swap, and it could not: the swap replaces the copy
    /// the tool serves itself from, and this window is part of what is holding it. So the operator
    /// agrees here, and the swap is a script they run with everything closed — which is also the one
    /// moment the loop stops on purpose.
    /// </remarks>
    private void RefreshSelf(SessionView view)
    {
        var band = this.FindControl<Border>("SelfBand")!;
        var promote = this.FindControl<Button>("PromoteButton")!;
        var rollback = this.FindControl<Button>("RollbackButton")!;

        var waiting = view.Self.All().LastOrDefault(c => c.State is CandidateState.WaitingForAClick);
        var staged = view.Promotion.Waiting();

        band.IsVisible = waiting is not null || staged is not null || view.Promotion.CanRollBack;
        rollback.IsVisible = view.Promotion.CanRollBack;
        promote.IsVisible = waiting is not null && staged is null;

        this.FindControl<TextBlock>("SelfState")!.Text = staged is not null
            ? _text.Format("self.staged", staged.CandidateId, view.Promotion.SwapScript)
            : waiting is not null
                ? _text.Format("self.waiting", waiting.Id)
                : _text["self.kept"];

        this.FindControl<TextBlock>("SelfMeans")!.Text =
            waiting is not null && staged is null ? SelfBuild.WhatPromotionMeans(waiting) : string.Empty;
    }

    // ---- model and effort -----------------------------------------------------------------------

    /// <summary>Fills the model and effort choices from the session's <c>pair.json</c>.</summary>
    /// <remarks>
    /// Loaded when a session is picked and after a save — never on the one-second refresh, which would
    /// put back what the operator had just chosen and not yet saved.
    /// </remarks>
    private void LoadModels(SessionView view)
    {
        var says = this.FindControl<TextBlock>("ModelsSays")!;
        var save = this.FindControl<Button>("SaveModelsButton")!;

        PairConfig config;
        try
        {
            config = PairConfig.Read(view.Paths);
            save.IsEnabled = true;
            says.Text = string.Empty;
        }
        catch (PairConfigUnreadable e)
        {
            // Shown, and not saved over: a broken file is the operator's to look at, and writing a
            // good one on top would throw away whatever they meant by it.
            config = PairConfig.Default;
            save.IsEnabled = false;
            says.Text = _text.Format("models.unreadable", e.Message);
        }

        var plan = config.Models;
        var ladder = plan.Pinned is null ? plan : ModelPlan.Default;

        _supervisorModels = [null, .. ModelPlan.Offered];
        if (plan.Pinned is { } pinned && !_supervisorModels.Contains(pinned))
        {
            _supervisorModels.Add(pinned);
        }

        var supervisor = this.FindControl<ComboBox>("SupervisorModel")!;
        supervisor.ItemsSource = _supervisorModels
            .Select(m => m is null ? _text.Format("models.ladder", ladder.Reading, ladder.Audit) : ModelLabel(m))
            .ToList();
        supervisor.SelectedIndex = plan.Pinned is null ? 0 : _supervisorModels.IndexOf(plan.Pinned);

        _workerModels = [.. ModelPlan.Offered];
        if (!_workerModels.Contains(plan.Worker))
        {
            _workerModels.Add(plan.Worker);
        }

        var worker = this.FindControl<ComboBox>("WorkerModel")!;
        worker.ItemsSource = _workerModels.Select(ModelLabel).ToList();
        worker.SelectedIndex = _workerModels.IndexOf(plan.Worker);

        foreach (var (name, level) in new[] { ("SupervisorEffort", config.Effort.Supervisor), ("WorkerEffort", config.Effort.Worker) })
        {
            var box = this.FindControl<ComboBox>(name)!;
            box.ItemsSource = new[] { _text["effort.default"] }.Concat(Effort.Levels.Select(l => _text["effort." + l])).ToList();
            box.SelectedIndex = level is null ? 0 : Effort.Levels.ToList().IndexOf(level) + 1;
        }
    }

    private string ModelLabel(string id) => id switch
    {
        "claude-opus-5-5" => "claude-opus-5-5  ·  Opus 5.5",
        "claude-opus-5" => "claude-opus-5  ·  Opus 5",
        "claude-fable-5-1" => "claude-fable-5-1  ·  Fable 5.1",
        "claude-sonnet-5" => "claude-sonnet-5  ·  Sonnet 5",
        "claude-haiku-4-5" => "claude-haiku-4-5  ·  Haiku 4.5",
        "opus" => "opus  ·  " + _text.Format("models.newest", "Opus"),
        "sonnet" => "sonnet  ·  " + _text.Format("models.newest", "Sonnet"),
        "fable" => "fable  ·  " + _text.Format("models.newest", "Fable"),
        _ => id,
    };

    /// <summary>Writes the operator's choice into <c>pair.json</c>, keeping the ceilings as they were.</summary>
    /// <remarks>
    /// ⚠️ The supervisor's "by the ladder" keeps the rungs apart, which is what makes the cheap read
    /// cheap: Sonnet on a dossier the machine already summarised, Opus on the audit. Choosing one model
    /// pins every rung to it, and the ladder goes on deciding how deep, not in which currency.
    /// </remarks>
    private void OnSaveModels(object? sender, RoutedEventArgs e)
    {
        if (_view is not { } view)
        {
            return;
        }

        var says = this.FindControl<TextBlock>("ModelsSays")!;

        PairConfig current;
        try
        {
            current = PairConfig.Read(view.Paths);
        }
        catch (PairConfigUnreadable ex)
        {
            says.Text = _text.Format("models.unreadable", ex.Message);
            return;
        }

        var supervisorAt = this.FindControl<ComboBox>("SupervisorModel")!.SelectedIndex;
        var pinned = supervisorAt > 0 && supervisorAt < _supervisorModels.Count ? _supervisorModels[supervisorAt] : null;

        var rungs = pinned is not null
            ? current.Models.PinnedTo(pinned)
            : current.Models.Pinned is not null ? current.Models.OnTheLadder() : current.Models;

        var workerAt = this.FindControl<ComboBox>("WorkerModel")!.SelectedIndex;
        var worker = workerAt >= 0 && workerAt < _workerModels.Count ? _workerModels[workerAt] : current.Models.Worker;

        string? EffortAt(string name) =>
            this.FindControl<ComboBox>(name)!.SelectedIndex is > 0 and var at && at <= Effort.Levels.Count
                ? Effort.Levels[at - 1]
                : null;

        var updated = current with
        {
            Models = rungs with { Worker = worker },
            Effort = new EffortPlan(EffortAt("SupervisorEffort"), EffortAt("WorkerEffort")),
        };

        try
        {
            updated.Write(view.Paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            says.Text = ex.Message;
            return;
        }

        LoadModels(view);
        says.Text = _bridges.TryGetValue(view.Paths.RepositoryRoot, out var bridge) && bridge.Life is BridgeLife.Up
            ? _text["models.saved"]
            : _text["models.savedOff"];
        Refresh();
    }

    // ---- continue -----------------------------------------------------------------------------

    /// <summary>
    /// The operator's decision to carry on: their order into the charter, their stop lifted, and the
    /// bridge brought up when nothing serves the project.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The order is written here, and delivered by the bridge.</b> This window has hands of its
    /// own, and two couriers on one machine share one clipboard — each pastes what the other just
    /// copied. The bridge is already the one process that types into the chairs, so it is the one
    /// that hands the supervisor the order, within a second of this click or as soon as it is up.
    /// </remarks>
    private void OnContinue(object? sender, RoutedEventArgs e)
    {
        if (_view is not { } view)
        {
            return;
        }

        var root = view.Paths.RepositoryRoot;
        var life = _bridges.TryGetValue(root, out var bridge) ? bridge.Life : BridgeLife.None;
        var box = this.FindControl<TextBox>("OrderBox")!;
        var words = box.Text?.Trim() ?? string.Empty;
        var said = new List<string>();

        try
        {
            string? seed = null;

            if (words.Length > 0)
            {
                // ⚠️ Before the words go into the charter, which every session re-reads for ever (I5).
                var aside = Secrets.SetAside(words, Path.Combine(view.Paths.StateRoot, "secrets"));
                if (aside.Files.Count > 0)
                {
                    said.Add(_text.Format("session.secretAside", aside.Files.Count));
                }

                if (new CharterStore(view.Paths).Read().Exists)
                {
                    var order = new OperatorOrders(view.Paths).Give(aside.Text, OperatorAct.Clicked(OperatorAct.TheOrder, "the SISYPHOS window"));
                    said.Add(_text.Format(life is BridgeLife.Up ? "session.orderGiven" : "session.orderKept", order.Id));
                }
                else
                {
                    // No charter yet: these words are not an addition to anything, they are the
                    // objective, and start seeds the charter with them.
                    seed = Inbox(aside.Text);
                }

                box.Text = string.Empty;
            }

            if (view.Stop.InForce)
            {
                view.Stop.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the SISYPHOS window"));
                said.Add(_text["session.resumed"]);
            }

            if (life is not BridgeLife.Up)
            {
                if (Launch(root, $"start --root {Quote(root)}" + (seed is null ? string.Empty : $" --text-file {Quote(seed)}")))
                {
                    _launched[root] = DateTimeOffset.UtcNow;
                    said.Add(_text["session.launched"]);
                }
                else
                {
                    said.Add(_text["session.noCli"]);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       ArgumentException or Win32Exception)
        {
            said.Add(ex.Message);
        }

        this.FindControl<TextBlock>("SessionSays")!.Text = string.Join(" ", said);
        Refresh();
    }

    private void OnOrderTyped(object? sender, TextChangedEventArgs e)
    {
        var words = this.FindControl<TextBox>("OrderBox")!.Text;
        this.FindControl<TextBlock>("OrderSecret")!.IsVisible = Secrets.Find(words).Count > 0;

        if (_view is not null)
        {
            Refresh();
        }
    }

    // ---- delete -------------------------------------------------------------------------------

    private void OnDelete(object? sender, RoutedEventArgs e) =>
        this.FindControl<Border>("DeleteBand")!.IsVisible = true;

    private void OnDeleteCancelled(object? sender, RoutedEventArgs e) =>
        this.FindControl<Border>("DeleteBand")!.IsVisible = false;

    private void OnDeleteConfirmed(object? sender, RoutedEventArgs e)
    {
        if (_view is not { } view || _busy)
        {
            return;
        }

        var paths = view.Paths;
        var name = SessionSummary.NameOf(paths.RepositoryRoot);
        var text = _text;

        _busy = true;
        this.FindControl<Border>("DeleteBand")!.IsVisible = false;
        this.FindControl<TextBlock>("SessionSays")!.Text = _text["session.deleting"];

        // Stop watching it now: every watcher on the view writes under .sisyphos, and the next tick
        // would put back what the delete is about to take away.
        _view = null;

        _ = Task.Run(() => Delete(paths, text)).ContinueWith(done => Dispatcher.UIThread.Post(() =>
        {
            _busy = false;
            _bridges.Remove(paths.RepositoryRoot);

            var failed = done.IsFaulted ? done.Exception?.GetBaseException().Message : done.Result;
            if (failed is not null && Directory.Exists(paths.StateRoot))
            {
                Pick(paths.RepositoryRoot);
                this.FindControl<TextBlock>("SessionSays")!.Text = _text.Format("session.deleteFailed", failed);
                return;
            }

            ShowNewSession();
            this.FindControl<TextBlock>("NewSays")!.Text = _text.Format("session.deleted", name);
            RefreshSessions(force: true);
        }));
    }

    /// <summary>Ends a session: its bridge, its chairs, its logon task, its playbooks, its state.</summary>
    /// <returns>Why it could not, or null.</returns>
    /// <remarks>
    /// ⚠️ <b>In this order, and each step for a reason.</b> The bridge first, because it types into
    /// the chairs and writes into the folder about to go. The chairs by window, never by process — a
    /// chair's pid is the terminal's, shared with the operator's own tabs. The logon task, or the pair
    /// comes back at the next reboot for a project with no state. The state last, to the Recycle Bin.
    ///
    /// What is never touched: the project's code, its git history, its remote. Deleting a session is
    /// ending the pair's work on it, not undoing the work.
    /// </remarks>
    private static string? Delete(SisyphosPaths paths, Localizer text)
    {
        if (BridgeProbe.Ask(paths, TimeSpan.FromSeconds(2)) is BridgeLife.Up)
        {
            if (BridgeProbe.Read(paths)?.Pid is not { } pid || pid == Environment.ProcessId)
            {
                return text["session.bridgeNoPid"];
            }

            try
            {
                using var bridge = Process.GetProcessById(pid);
                if (!string.Equals(bridge.ProcessName, "sisyphos", StringComparison.OrdinalIgnoreCase))
                {
                    return text["session.bridgeNoPid"];
                }

                bridge.Kill();
                bridge.WaitForExit(5000);
            }
            catch (ArgumentException)
            {
                // Gone between the question and the kill. That was the goal.
            }
        }

        var host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        var launcher = new PairLauncher(host, new WindowsChairWindows(), new ChairLaunchPlanner(paths), new FolderTrust());
        foreach (var chair in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
        {
            host.Resume(chair);
            launcher.Close(chair);
        }

        Quietly("schtasks", $"/Delete /TN \"{Autostart.TaskName(paths)}\" /F");
        Playbooks.Remove(paths);

        // A file the bridge or a chair still had open lets go a moment after the process does.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                RecycleBin.Send(paths.StateRoot);
                break;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }

        new SessionRegistry().Forget(paths.RepositoryRoot);
        return null;
    }

    private static void Quietly(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            process?.WaitForExit(15_000);
        }
        catch (Win32Exception)
        {
            // No schtasks means no task to remove.
        }
    }

    // ---- a new session ------------------------------------------------------------------------

    private void OnStartSession(object? sender, RoutedEventArgs e)
    {
        var says = this.FindControl<TextBlock>("NewSays")!;
        var folder = this.FindControl<TextBox>("FolderBox")!.Text?.Trim();
        var prompt = this.FindControl<TextBox>("PromptBox")!;
        var words = prompt.Text?.Trim();

        if (string.IsNullOrWhiteSpace(folder))
        {
            says.Text = _text["new.needFolder"];
            return;
        }

        if (string.IsNullOrWhiteSpace(words))
        {
            says.Text = _text["new.needPrompt"];
            return;
        }

        try
        {
            var root = Path.GetFullPath(folder);

            // ⚠️ The key never reaches the inbox file or the charter (I5): it goes to the project's own
            // git-ignored state, and the words carry the path.
            var aside = Secrets.SetAside(words, Path.Combine(root, ".sisyphos", "secrets"));
            var file = Inbox(aside.Text);

            var publication = this.FindControl<ComboBox>("PublicationPicker")!.SelectedIndex;
            var flags = publication switch
            {
                1 => " --local",
                2 => " --push",
                3 => " --pr",
                _ => string.Empty,
            };

            if (publication != 1 && this.FindControl<CheckBox>("PublicCheck")!.IsChecked == true)
            {
                flags += " --public";
            }

            if (this.FindControl<CheckBox>("AutostartCheck")!.IsChecked == true)
            {
                flags += " --autostart";
            }

            if (!Launch(root, $"start --root {Quote(root)} --text-file {Quote(file)}{flags}"))
            {
                File.Delete(file);
                says.Text = _text["session.noCli"];
                return;
            }

            _registry.Remember(root);
            _launched[root] = DateTimeOffset.UtcNow;
            _pendingPick = root;
            prompt.Text = string.Empty;
            says.Text = _text.Format("new.launched", SessionSummary.NameOf(root)) +
                        (aside.Files.Count > 0 ? " " + _text.Format("session.secretAside", aside.Files.Count) : string.Empty);
            _pendingSays = says.Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or Win32Exception)
        {
            says.Text = ex.Message;
        }
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _text["new.folder"],
            AllowMultiple = false,
        });

        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            this.FindControl<TextBox>("FolderBox")!.Text = path;
        }
    }

    private void OnFolderTyped(object? sender, TextChangedEventArgs e)
    {
        var folder = this.FindControl<TextBox>("FolderBox")!.Text?.Trim();
        bool existing;
        try
        {
            existing = !string.IsNullOrWhiteSpace(folder) &&
                       Directory.Exists(Path.Combine(Path.GetFullPath(folder), ".sisyphos"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            existing = false;
        }

        this.FindControl<TextBlock>("FolderNote")!.IsVisible = existing;
    }

    private void OnPromptTyped(object? sender, TextChangedEventArgs e) =>
        this.FindControl<TextBlock>("PromptSecret")!.IsVisible =
            Secrets.Find(this.FindControl<TextBox>("PromptBox")!.Text).Count > 0;

    // ---- starting the command line ------------------------------------------------------------

    /// <summary>Runs <c>sisyphos</c> in a console of its own, minimized: that console is the bridge's home.</summary>
    /// <remarks>
    /// The child inherits this window's token, which is the broker design: elevated here once, and
    /// the bridge, the chairs and their bots are elevated with no second prompt.
    /// </remarks>
    private bool Launch(string root, string arguments)
    {
        if (_cli is null)
        {
            return false;
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = _cli,
            Arguments = arguments,
            WorkingDirectory = Directory.Exists(root) ? root : Path.GetDirectoryName(_cli)!,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Minimized,
        });

        return process is not null;
    }

    /// <summary>Hands the command line the operator's words in a file, in the inbox it consumes.</summary>
    /// <remarks>
    /// A file rather than an argument: an order is paragraphs, with quotes and line breaks, and a
    /// command line is one line that cmd.exe parses again.
    /// </remarks>
    private static string Inbox(string words)
    {
        var inbox = SessionRegistry.Inbox();
        Directory.CreateDirectory(inbox);

        var file = Path.Combine(inbox, $"order-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, words, new UTF8Encoding(false));
        return file;
    }

    /// <summary>
    /// A path as one argument. Windows paths cannot hold a quote, so the only trap is a trailing
    /// backslash, which would escape the closing quote — <c>C:\</c> becomes <c>C:\.</c>.
    /// </summary>
    private static string Quote(string path) => "\"" + (path.EndsWith('\\') ? path + "." : path) + "\"";

    /// <summary>Where <c>sisyphos.exe</c> is: as given, or beside this build in the repository's layout.</summary>
    /// <remarks>
    /// ⚠️ Never this window's own folder: <c>Sisyphos.exe</c> there is the window, and Windows does not
    /// tell the two names apart.
    /// </remarks>
    internal static string? FindCli(string? given)
    {
        if (!string.IsNullOrWhiteSpace(given) && File.Exists(given))
        {
            return Path.GetFullPath(given);
        }

        // src\Sisyphos.App\bin\<configuration>\<framework>\ → src\Sisyphos.Cli\bin\<configuration>\<framework>\
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        if (here.Parent is { } configuration &&
            configuration.Parent is { } bin &&
            bin.Parent is { } app &&
            app.Parent is { } src)
        {
            var beside = Path.Combine(src.FullName, "Sisyphos.Cli", "bin", configuration.Name, here.Name, "sisyphos.exe");
            if (File.Exists(beside))
            {
                return beside;
            }
        }

        return null;
    }

    /// <summary>How long a turn has been open.</summary>
    /// <remarks>
    /// ⚠️ <c>hh:mm:ss</c> alone drops the days. EMBERWAKE's worker turn, open since 09/09/2026, read
    /// "working 17:45:40" on 24/09 — fifteen days shown as an afternoon, on the one screen meant to
    /// say how long something has been stuck.
    /// </remarks>
    private static string Elapsed(TimeSpan span) =>
        span.TotalDays >= 1 ? Durations.Describe(span) : span.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);

    private string Ago(TimeSpan span) =>
        span.TotalMinutes < 1 ? _text["ago.now"]
        : span.TotalHours < 1 ? _text.Format("ago.minutes", (int)span.TotalMinutes)
        : span.TotalDays < 1 ? _text.Format("ago.hours", (int)span.TotalHours)
        : _text.Format("ago.days", (int)span.TotalDays);

    private static bool Same(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    // ---- what was already here ----------------------------------------------------------------

    /// <remarks>
    /// ⚠️ This click is the whole of the authorisation, and it is why the band shows what promotion
    /// means before it shows the button. Nothing in the tool can reach this path: the act it makes
    /// cannot be made anywhere in Core, which is where everything that runs by itself lives.
    /// </remarks>
    private void OnPromote(object? sender, RoutedEventArgs e)
    {
        if (_view?.Self.All().LastOrDefault(c => c.State is CandidateState.WaitingForAClick) is { } candidate)
        {
            _view.Promotion.Stage(candidate.Id, OperatorAct.Clicked(candidate.Id, "the SISYPHOS window"));
        }

        Refresh();
    }

    private void OnRollback(object? sender, RoutedEventArgs e)
    {
        _view?.Promotion.RollBack(OperatorAct.Clicked(OperatorAct.TheRollback, "the SISYPHOS window"));
        Refresh();
    }

    /// <remarks>
    /// ⚠️ Restarts through the shell with the "runas" verb, which is what puts the UAC prompt in
    /// front of the operator rather than trying to get around it. SISYPHOS does not work around
    /// UAC: it becomes the broker, elevated once, on purpose, and every chair inherits the token.
    /// </remarks>
    private void OnElevate(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? "Sisyphos.exe",
                Arguments = (_cli is null ? string.Empty : $"--cli {Quote(_cli)} ") +
                            (_view is null ? string.Empty : $"--root {Quote(_view.Paths.RepositoryRoot)}"),
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas",
            });

            Close();
        }
        catch (Win32Exception)
        {
            // The operator said no to the UAC prompt. That is an answer, not a failure, and the
            // window stays exactly as it was.
        }
    }

    /// <summary>Hides the warning for this run. It comes back next launch, on purpose.</summary>
    private void OnAnyway(object? sender, RoutedEventArgs e)
    {
        var band = this.FindControl<Border>("ElevationBand")!;
        band.Tag = "dismissed";
        band.IsVisible = false;
    }

    private void OnPush(object? sender, RoutedEventArgs e) => _view?.Journal.Drain();

    /// <remarks>
    /// ⚠️ No confirmation dialog. A stop that asks "are you sure?" is a stop that is not immediate,
    /// and it is the one action on this screen that can never do harm: the worst it costs is a quiet
    /// night, and it is undone with one click on the band it puts up.
    ///
    /// ⚠️ Every session, not the one on screen. The button says everything, and the pair the operator
    /// was not looking at is exactly the one a stop that spared it would have failed to reach.
    /// </remarks>
    private void OnStop(object? sender, RoutedEventArgs e)
    {
        var stopped = 0;
        foreach (var session in _sessions.Where(s => s.Stopped is null))
        {
            new StopSign(new SisyphosPaths(session.Root)).Raise("the operator, in the SISYPHOS window", _text["stop.fromWindow"]);
            stopped++;
        }

        this.FindControl<TextBlock>("Free")!.Text = _text.Format("stop.allStopped", stopped);
        RefreshSessions(force: true);
        Refresh();
    }

    /// <remarks>
    /// ⚠️ This click is the operator's act, and nothing that runs by itself can make one: the pair can
    /// pull the brake, and only a person at this window or at a terminal can release it.
    /// </remarks>
    private void OnResume(object? sender, RoutedEventArgs e)
    {
        if (_view?.Stop is { InForce: true } stop)
        {
            stop.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the SISYPHOS window"));
        }

        RefreshSessions(force: true);
        Refresh();
    }

    private void OnRunButton(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || _view is not { } view)
        {
            return;
        }

        try
        {
            // The operator's click, which is the one path that does not consult the allowlist.
            view.Board.Invoke(id, ButtonAllowlist.Load(view.Paths), operatorClicked: true);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            // Already run, or gone. The refresh below shows whichever it is.
        }

        Refresh();
    }
}
