using System.Diagnostics;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

using Sisyphos.Core;
using Sisyphos.Core.Buttons;
using Sisyphos.Core.Git;
using Sisyphos.Core.Localization;
using Sisyphos.Core.Pair;
using Sisyphos.Core.Quota;
using Sisyphos.Core.Reflexive;
using Sisyphos.Core.Safety;
using Sisyphos.Core.Timing;
using Sisyphos.Core.Workspace;
using Sisyphos.Windows;

namespace Sisyphos.App;

/// <summary>What one chair looks like on screen. A view model, deliberately flat.</summary>
public sealed record ChairRow(string Heading, string State, string Model, string Window);

/// <summary>What one asked-for command looks like on screen.</summary>
public sealed record ButtonRow(string Id, string Title, string Command, string Why, bool Waiting, string RunLabel);

/// <summary>
/// The operator's window.
/// </summary>
/// <remarks>
/// ⚠️ <b>Everything on this screen was measured or recorded by the tool.</b> Nothing here is
/// obtained by asking a chair what it is doing, because asking costs a turn and watching costs
/// nothing. That is the second rule of the project, and this window is where the operator sees the
/// benefit of it.
///
/// ⚠️ <b>It reads the same state the CLI does, from the same host.</b> There is deliberately no
/// second source of truth: a window that computed its own view of the pair would be a second
/// opinion, and the whole product is built on there being exactly one measured account of what
/// happened.
/// </remarks>
public partial class MainWindow : Window
{
    private readonly SisyphosHost _host;
    private readonly SisyphosPaths _paths;
    private readonly ButtonBoard _board;
    private readonly QuotaWatch _quota;
    private readonly RepoJournal _journal;
    private readonly SelfBuild _self;
    private readonly AlarmClock _alarms;
    private readonly StopSign _stop;
    private readonly Promotion _promotion;
    private readonly DispatcherTimer _refresh;
    private Localizer _text;

    public MainWindow()
        : this(SisyphosPaths.Discover(Directory.GetCurrentDirectory()))
    {
    }

    public MainWindow(SisyphosPaths paths)
    {
        AvaloniaXamlLoader.Load(this);

        _paths = paths;
        _host = new SisyphosHost(paths, memory: new FileChairMemory(paths));
        _board = new ButtonBoard(paths);
        _quota = new QuotaWatch(paths);
        _journal = new RepoJournal(paths, github: new GitHubCli());
        _self = new SelfBuild(paths);
        _alarms = new AlarmClock(paths);
        _stop = new StopSign(paths);
        _promotion = new Promotion(paths);
        _text = Localizer.For();

        var picker = this.FindControl<ComboBox>("LanguagePicker")!;
        picker.ItemsSource = Localizer.Offered().Select(l => l.Name).ToList();
        picker.SelectedIndex = Localizer.Offered().ToList().FindIndex(l => l.Tag == _text.Language);

        Retranslate();
        Refresh();

        // ⚠️ A poll rather than events, and it is the right shape here: the things on this screen
        // change on disk, in other processes, and at times nothing in this process observes. One
        // second of staleness costs the operator nothing; an event system that misses a change made
        // by the CLI would cost them their trust in the screen.
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += (_, _) => Refresh();
        _refresh.Start();
    }

    /// <summary>Puts every label back in the current language.</summary>
    /// <remarks>
    /// Called on startup and whenever the selector changes, so switching language does not need a
    /// restart. An interface that asks to be restarted to change its own language is one the
    /// operator changes once, wrongly, and then leaves.
    /// </remarks>
    private void Retranslate()
    {
        this.FindControl<TextBlock>("Heading")!.Text = _text["app.title"];
        this.FindControl<TextBlock>("Subtitle")!.Text = _text["app.subtitle"];
        this.FindControl<TextBlock>("Root")!.Text = _paths.RepositoryRoot;
        this.FindControl<TextBlock>("ElevationTitle")!.Text = _text["elevation.warning"];
        this.FindControl<TextBlock>("ElevationExplain")!.Text = _text["elevation.explain"];
        this.FindControl<Button>("ElevateButton")!.Content = _text["elevation.elevate"];
        this.FindControl<Button>("AnywayButton")!.Content = _text["elevation.anyway"];
        this.FindControl<TextBlock>("ButtonsTitle")!.Text = _text["buttons.title"];
        this.FindControl<TextBlock>("SelfTitle")!.Text = _text["self.title"];
        this.FindControl<Button>("PromoteButton")!.Content = _text["self.promote"];
        this.FindControl<Button>("RollbackButton")!.Content = _text["self.rollback"];
        this.FindControl<Button>("PushButton")!.Content = _text["journal.push"];
        this.FindControl<TextBlock>("Free")!.Text = _text["watch.free"];
        this.FindControl<Button>("StopButton")!.Content = _text["stop.button"];
        this.FindControl<Button>("ResumeButton")!.Content = _text["stop.resume"];
        this.FindControl<TextBlock>("StopExplain")!.Text = _text["stop.explain"];
    }

    private void Refresh()
    {
        var chairs = new List<ChairRow>();

        foreach (var kind in (ChairKind[])[ChairKind.Supervisor, ChairKind.Worker])
        {
            _host.Resume(kind);
            var seat = _host.ChairFor(kind);
            var open = seat.OpenTurn;

            // ⚠️ Asleep is said in words, beside the turn. An idle chair with no turn and a chair asleep
            // until the H1 close look the same on a screen that only shows turns, and the operator
            // glancing at it at 3am would reasonably conclude the loop had stopped.
            // The operator's own clock and language here; WakeCall.Clock is the chairs' format.
            var asleep = _alarms.NapOf(kind) is { } nap ? "  ·  " + _text.Format("chair.asleep", nap.At.ToLocalTime().ToString("g")) : string.Empty;
            var rhythm = _alarms.CadenceOf(kind) is { } beat ? "  ·  " + _text.Format("chair.rhythm", beat.Rule.Describe()) : string.Empty;

            chairs.Add(new ChairRow(
                $"{_text[kind is ChairKind.Supervisor ? "chair.supervisor" : "chair.worker"]}  ·  " +
                $"{seat.Current?.Id ?? _text["chair.empty"]}",
                (open is null
                    ? _text["chair.idle"]
                    : _text.Format("chair.working", (DateTimeOffset.UtcNow - open.OpenedAt).ToString(@"hh\:mm\:ss"))) + asleep + rhythm,
                $"{_text["chair.model"]}: {seat.Model ?? "—"}",
                seat.Window?.Title ?? string.Empty));
        }

        this.FindControl<ItemsControl>("Chairs")!.ItemsSource = chairs;

        // Where the work goes, beside the project it belongs to: a window that shows a project without
        // saying whether it is being published is a window the operator reads the wrong way once.
        var publication = new PublicationStore(_paths).Read();
        this.FindControl<TextBlock>("Root")!.Text =
            _paths.RepositoryRoot + "  ·  " + _text[publication.Mode switch
            {
                PublishMode.Local => "publish.local",
                PublishMode.Push => "publish.push",
                _ => publication.Public ? "publish.prPublic" : "publish.pr",
            }];

        var stopped = _stop.Current();
        this.FindControl<Border>("StopBand")!.IsVisible = stopped is not null;
        this.FindControl<Button>("StopButton")!.IsEnabled = stopped is null;
        if (stopped is not null)
        {
            this.FindControl<TextBlock>("StopTitle")!.Text = _text.Format("stop.title", stopped.By, stopped.At.ToLocalTime().ToString("g"));
            this.FindControl<TextBlock>("StopWhy")!.Text = stopped.Why;
        }

        // Elevation: shown only when it is a problem, and it says what stops working rather than
        // that something is wrong.
        this.FindControl<Border>("ElevationBand")!.IsVisible = !new WindowsElevation().IsElevated;

        if (_quota.Current() is { } parked)
        {
            this.FindControl<Border>("ParkedBand")!.IsVisible = true;
            this.FindControl<TextBlock>("ParkedTitle")!.Text = _text.Format("quota.parked", parked.Until.ToLocalTime().ToString("f"));
            this.FindControl<TextBlock>("ParkedExplain")!.Text = _text["quota.nothingFailed"];
        }
        else if (_alarms.Held() is { } held)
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

        var unpushed = _journal.Unpushed();
        this.FindControl<Border>("UnpushedBand")!.IsVisible = unpushed > 0;
        this.FindControl<TextBlock>("UnpushedText")!.Text = _text.Format("journal.unpushed", unpushed);

        RefreshSelf();

        this.FindControl<TextBlock>("Policy")!.Text = _text.Format("buttons.policy", ButtonAllowlist.Load(_paths).Why);

        this.FindControl<ItemsControl>("Buttons")!.ItemsSource = _board.All()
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

    /// <summary>
    /// SISYPHOS working on SISYPHOS: what is waiting, and the click that is the operator's act.
    /// </summary>
    /// <remarks>
    /// ⚠️ The click stages and stops. It does not swap, and it could not: the swap replaces the copy
    /// the tool serves itself from, and this window is part of what is holding it. So the operator
    /// agrees here, and the swap is a script they run with everything closed — which is also the one
    /// moment the loop stops on purpose.
    /// </remarks>
    private void RefreshSelf()
    {
        var band = this.FindControl<Border>("SelfBand")!;
        var promote = this.FindControl<Button>("PromoteButton")!;
        var rollback = this.FindControl<Button>("RollbackButton")!;

        var waiting = _self.All().LastOrDefault(c => c.State is CandidateState.WaitingForAClick);
        var staged = _promotion.Waiting();

        band.IsVisible = waiting is not null || staged is not null || _promotion.CanRollBack;
        rollback.IsVisible = _promotion.CanRollBack;
        promote.IsVisible = waiting is not null && staged is null;

        this.FindControl<TextBlock>("SelfState")!.Text = staged is not null
            ? _text.Format("self.staged", staged.CandidateId, _promotion.SwapScript)
            : waiting is not null
                ? _text.Format("self.waiting", waiting.Id)
                : _text["self.kept"];

        this.FindControl<TextBlock>("SelfMeans")!.Text =
            waiting is not null && staged is null ? SelfBuild.WhatPromotionMeans(waiting) : string.Empty;
    }

    /// <remarks>
    /// ⚠️ This click is the whole of the authorisation, and it is why the band shows what promotion
    /// means before it shows the button. Nothing in the tool can reach this path: the act it makes
    /// cannot be made anywhere in Core, which is where everything that runs by itself lives.
    /// </remarks>
    private void OnPromote(object? sender, RoutedEventArgs e)
    {
        if (_self.All().LastOrDefault(c => c.State is CandidateState.WaitingForAClick) is { } candidate)
        {
            _promotion.Stage(candidate.Id, OperatorAct.Clicked(candidate.Id, "the SISYPHOS window"));
        }

        Refresh();
    }

    private void OnRollback(object? sender, RoutedEventArgs e)
    {
        _promotion.RollBack(OperatorAct.Clicked(OperatorAct.TheRollback, "the SISYPHOS window"));
        Refresh();
    }

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedIndex: >= 0 } picker)
        {
            return;
        }

        _text = Localizer.For(Localizer.Offered()[picker.SelectedIndex].Tag);
        Retranslate();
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
                WorkingDirectory = _paths.RepositoryRoot,
                UseShellExecute = true,
                Verb = "runas",
            });

            Close();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception)
        {
            // The operator said no to the UAC prompt. That is an answer, not a failure, and the
            // window stays exactly as it was.
        }
    }

    /// <summary>Hides the warning for this run. It comes back next launch, on purpose.</summary>
    private void OnAnyway(object? sender, RoutedEventArgs e) =>
        this.FindControl<Border>("ElevationBand")!.IsVisible = false;

    private void OnPush(object? sender, RoutedEventArgs e) => _journal.Drain();

    /// <remarks>
    /// ⚠️ No confirmation dialog. A stop that asks "are you sure?" is a stop that is not immediate,
    /// and it is the one action on this screen that can never do harm: the worst it costs is a quiet
    /// night, and it is undone with one click on the band it puts up.
    /// </remarks>
    private void OnStop(object? sender, RoutedEventArgs e)
    {
        _stop.Raise("the operator, in the SISYPHOS window", _text["stop.fromWindow"]);
        Refresh();
    }

    /// <remarks>
    /// ⚠️ This click is the operator's act, and nothing that runs by itself can make one: the pair can
    /// pull the brake, and only a person at this window or at a terminal can release it.
    /// </remarks>
    private void OnResume(object? sender, RoutedEventArgs e)
    {
        if (_stop.InForce)
        {
            _stop.Lift(OperatorAct.Clicked(OperatorAct.TheResume, "the SISYPHOS window"));
        }

        Refresh();
    }

    private void OnRunButton(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
        {
            return;
        }

        try
        {
            // The operator's click, which is the one path that does not consult the allowlist.
            _board.Invoke(id, ButtonAllowlist.Load(_paths), operatorClicked: true);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            // Already run, or gone. The refresh below shows whichever it is.
        }

        Refresh();
    }
}
