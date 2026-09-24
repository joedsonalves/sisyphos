# SISYPHOS

Two Claude Code sessions working as a pair — a supervisor and a worker, each in its own elevated
terminal window — kept in a productive loop with nobody in the room.

The worker executes. The tool measures. The supervisor triages what the tool measured, says what
was done and why, and hands out the next assignment. Then it goes round again. When a session
fills its context window it hands the turn to a successor in the same chair and dies. The chair
does not.

> *Il faut imaginer Sisyphe heureux.* The boulder never reaches the top. The point of this tool is
> not to get it there — it is that nobody has to be awake to push it again.

## Why two

I already built [RolloutLoud](https://github.com/joedsonalves/rolloutloud), which fixed the agent
that **stops early**: a mission with a verifiable success gate, a ledger that refuses repeats, an
escalation ladder against tunnel vision, and a watchdog that re-injects when the agent hands the
next decision back to a human who is asleep.

It fixed that with **one** agent, and fixing it exposed the next problem. One agent has nobody
reviewing its work. The watchdog re-injects but does not **judge**. The gate says whether a
command exited 0, not whether what got built is any good. So I would go to bed and come back to
nine hours of work nobody had looked at.

SISYPHOS makes the review **be** the loop rather than decorate it.

## The two rules

**Neither of them decides that it works.** Two models agreeing is the most convincing way to be
wrong that this design can produce — the worker says it implemented and tested, the supervisor
finds it plausible and writes "verified", both in good faith, and neither of them ran anything.
That record looks exactly like a real review, with two stamps and nothing underneath. So the
build, the tests and the gate are run by the tool, from a clean process, and the result reaches
the supervisor as an attached **fact**. It is never invited to take the worker's word.

**The tool watches; the supervisor judges.** Watching is continuous and costs no tokens: files
touched, commands run, the diff, the clock, the context window. Judging happens once per turn and
costs a whole turn. The supervisor never sits and stares — it wakes when a turn closes, and mid-turn
only when the tool's watch trips a wire. Spending judgement where watching would do is the mistake
that makes the bill explode, and avoiding it is most of why this thing has the shape it has.

## How a cycle runs

```
[Worker works] ── sisyphos turn ──▶ [tool runs the gate, builds a dossier] ──▶ [Supervisor triages]
      ▲                                                                              │
      └───────────────── verdict + the next assignment ◀────────────────────────────┘
```

The supervisor picks how deep to look, and the choice is recorded. Most turns should be read-only.
The tool computes the triggers that force it deeper — a claim that contradicts the measurement, an
abandoned turn, a touched sensitive file, confidence with no test attached — so escalation never
depends on the supervisor happening to feel suspicious.

## Requirements

- Windows 11
- .NET 10 SDK
- Windows Terminal (`wt.exe`) — falls back to the legacy console, and says so
- Claude Code on `PATH`

---

# Running it

## Open it: `start.bat`

Double-click **`start.bat`** at the root of the repository. It builds both programs — unless
SISYPHOS is already running, a window or a bridge, whose DLLs a build would trip over — and opens the
window **elevated**: the one UAC prompt SISYPHOS asks for, because it is the broker (below). Refuse it
and the window opens anyway, and says what will not work. Nothing is ever killed to make room: a
running bridge is a pair at work.

## Build it, and know which of the two binaries you want

```powershell
dotnet build
```

That produces **two executables with almost the same name**, and Windows does not tell them apart
by case. Pointing at the wrong one is the first thing that goes wrong for everybody:

| Path | What it is |
|---|---|
| `src\Sisyphos.Cli\bin\Debug\net10.0-windows\`**`sisyphos.exe`** | the **CLI**. A console program. |
| `src\Sisyphos.App\bin\Debug\net10.0-windows\`**`Sisyphos.exe`** | the **window**. |

> ⚠️ Double-clicking the CLI prints its verbs and exits, so the console flashes and disappears.
> That is not a crash — it is a console program that was given no arguments. If you wanted the
> window, you wanted the other file.

Put the CLI on your `PATH`, or keep it in a variable:

```powershell
$S = "C:\...\SISYPHOS\src\Sisyphos.Cli\bin\Debug\net10.0-windows\sisyphos.exe"
```

> ⚠️ **Kill `Sisyphos.exe` before rebuilding.** A running process locks its own DLLs and the copy
> step fails — sometimes quietly, and then you are running the old binary.
>
> ```powershell
> taskkill /F /IM Sisyphos.exe
> ```
>
> If the window is elevated and your terminal is not, `taskkill` cannot reach it; close the window.
> And note that this also kills the bridge if `serve` is running in the same binary.

## The window: your sessions

The window lists **every project a pair has been started on, on this machine** — whether its bridge is
really up (asked of the bridge, not read from the file a dead one leaves behind), when it last moved,
and where its work goes. Click one to see its chairs and its charter, and to decide:

- **Continue** — brings the bridge up if nothing is serving the project, brings both chairs back with
  the context they had, lifts your STOP if there is one, and carries on from where it stopped. Text in
  the box above it goes in as a **new order**: into the charter, and to the supervisor.
- **Delete session** — asks once more, then closes both chairs, stops the bridge, removes the logon
  task, and sends `.sisyphos` (charter, turns, verdicts, clock, secrets) and the playbooks to the
  **Recycle Bin**. The code, git and GitHub are never touched.

**+ New session** takes a folder — one that does not exist yet is fine — and **the first order, in your
own words**, with where the work goes and whether the pair comes back by itself after a reboot. It
hands all of it to `sisyphos start`, in a console of its own, minimized: that console is the bridge.

**Model and effort**, on the session's page, set per chair: the supervisor **on the ladder** (Sonnet
reads a dossier, Opus audits) or pinned to one model; the worker's model; and how hard each one thinks
— `low`, `medium`, `high`, `xhigh`, `max`, or Claude Code's own default. It is saved in `pair.json`,
and each chair switches at **its next turn**: the bridge types `/model` and `/effort` into its window
before the next mission or dossier, never in the middle of one.

**STOP EVERYTHING** at the bottom stops every session on the list, not just the one on screen. Beside
it: the theme — dark, light, or as Windows is — and the language, both remembered between openings.

### From the command line

The CLI aims by working directory — it walks up from where it was started to the first `.git` or
`.sisyphos` — and takes `--root <dir>` on every verb:

```powershell
& $S chairs --root "C:\path\to\the\project"
& $S start --root "C:\projects\habit tracker" --text-file order.txt   # the order from a UTF-8 file
```

## Elevate first

SISYPHOS does not try to get around UAC. It becomes the **broker**: you elevate it once, and every
child process inherits the token with no further prompt — both chairs, the fluid buttons, and the
hand on the screen.

> ⚠️ This is not optional, because of UIPI: **a process that is not elevated cannot send keyboard
> input to a window that is.** Both chairs open elevated. A SISYPHOS that is not elevated will
> spawn the pair and only then discover it cannot speak to it.

## Starting a project from nothing

The short way is one command, and it works on a folder that does not exist yet:

```powershell
& $S start --root "C:\projects\habit tracker" --text "build a habit tracker for my phone"
```

It creates the folder, makes it a repository on `main`, ignores what must never be committed before
anything is (SISYPHOS's own state, secrets, what the stack regenerates), makes an empty first commit,
and — unless you said otherwise — creates a **private** GitHub repository for it. Then it trusts the
folder, seeds the Charter, opens both chairs and starts the night. The steps below are what it does,
one by one, for when you want to do them by hand.

### Starting it again

`start` on a project that already has a pair **continues it**:

- a chair whose window is still on screen is kept exactly as it is;
- a chair whose window is gone is brought back by the recovery with **the same Claude Code session**,
  resumed with the context it had — never replaced by a new one sitting on top of it;
- words given to `start` there are **an order, not a new objective**: they are added to the charter's
  objective, in your words, for every session to come, and the bridge hands them to the supervisor as
  soon as its window is up;
- where the work goes stays what it was. A project that already had a pair is never switched to pull
  requests, or given a GitHub repository, by a restart — only by `--push`, `--pr` or `publish`.

A key pasted into those words is taken out before they reach the charter: it goes to
`.sisyphos\secrets\secret-N.txt`, and the words carry the path (clause I5). Pointing at where the key
already is — a file, a line of `.env` — is better still.

### Where the work goes: local, push, or pull request

Every accepted cycle is committed. Where it goes after that is **yours to choose, never the pair's**
(clause I2):

| Mode | What happens to an accepted cycle |
|---|---|
| `--pr` | pushed to its own branch, opened as a pull request with the commit's title and body, and **merged by the tool**. The default for a **new** project when `gh` is signed in |
| `--push` | pushed straight to the branch in use |
| `--local` | committed here, and nothing leaves the machine — no remote, no push, no repository |

```powershell
& $S start --text "..." --local          # or --push, or --pr; add --public for a public repository
& $S publish                             # what is in force, and why
& $S publish --pr                        # change it; the journal reads it on every cycle
```

Your own sentence counts too: *"não suba no GitHub"*, *"keep it local"*, *"só na máquina"* make the
project local. It only ever reads in that direction — nothing you write makes a project public; only
`--public` does.

> ⚠️ Pull requests are merged with a **merge commit**, never squash or rebase. The cycle is committed
> locally first; squash and rebase would put a different commit on GitHub, and bringing the local
> branch back in line would mean rewriting it — which clause I4 forbids. With a merge commit the local
> branch only ever fast-forwards.
>
> ⚠️ The commit and the pull request are written from the worker's envelope, verbatim, and both chairs
> are briefed to write it **in the first person, as you, with no trailer**. The measured line at the
> foot says what the gate checked, in your voice. The rung the supervisor spent is kept in
> `.sisyphos/verdicts.jsonl` rather than in your history.
>
> ⚠️ A chair running `git push`, `git remote add` or `gh repo create` in a project you keep local trips
> an urgent wire to the supervisor. Publishing is the one thing a revert does not undo.

### 1. Trust the folder

Claude Code asks a safety question the first time it opens an unfamiliar folder, and a chair that
opens into that selector receives its briefing **inside a two-item menu** — where the newlines press
Enter on the highlighted item, and the highlighted item is `No, exit`. The chair then closes itself,
having never read the mission, with every instrument reporting success.

So `open` checks first and refuses rather than papering over it:

```powershell
& $S trust                                        # Trusted / NotTrusted, and the key it looked at
& $S trust --grant --because "I am running the pair here"
```

> ⚠️ Granting is a **separate act**, never done in passing by `open`. It leaves a line in
> `.sisyphos/trust.log` saying who asked and why.
>
> ⚠️ Grant it **before** any chair opens. A Claude Code session that is already running keeps its
> own idea of `~/.claude.json` and writes the whole file back on its own schedule, which silently
> undoes the grant.

### 2. Give the tool something to measure

The gate is the whole of rule one, and **a gate with no steps never reads as a pass** — it reports
`measured NOTHING`, which is honest and useless. Check what it worked out for your project:

```powershell
& $S gate --steps        # what it will run
& $S gate                # run it now, and see the reading the supervisor will get
```

It recognises .NET, npm, Python and Unity. If it recognises nothing, or recognises the wrong thing,
write the real gate to `.sisyphos/gate.json`:

```json
[
  { "Name": "build", "File": "dotnet", "Arguments": "build --nologo", "TimeoutMinutes": 15 },
  { "Name": "tests", "File": "dotnet", "Arguments": "test --nologo",  "TimeoutMinutes": 15 }
]
```

> ⚠️ A `gate.json` that does not parse reads as **no steps**, never as the defaults. Falling back to
> a guessed build would report a pass for a project whose real gate nobody could read.

### 3. Set the ceiling, the models and the effort

```powershell
& $S pair                                                    # what is in force
& $S pair --ceiling 350000 --model claude-sonnet-5 `
          --audit claude-opus-5 --write                      # write it down
& $S pair --supervisor-model claude-opus-5-5 --worker-effort max --write
```

This writes `.sisyphos/pair.json`. The ceiling is where a chair's context window counts as full and
the session hands over to a successor; the models say which one pays for which rung of the triage
ladder, plus the one the worker runs on; the effort is Claude Code's `--effort`, per chair.

| Flag | What it sets |
|---|---|
| `--ceiling <n>` | both chairs at once |
| `--supervisor-ceiling` / `--worker-ceiling` | one of them |
| `--model <m>` | every rung and the worker at once |
| `--worker-model <m>` | the worker only |
| `--supervisor-model <m>` | every rung of the supervisor's ladder at once — pinned to one model |
| `--reading` / `--sample` / `--inspection` / `--audit` | one rung of the ladder (T0…T3) |
| `--effort <level>` | both chairs: `low`, `medium`, `high`, `xhigh`, `max`, or `default` |
| `--supervisor-effort` / `--worker-effort` | one of them |

Without `--write` it only prints. Defaults are supervisor 150,000 / worker 250,000, with `sonnet` on
the shallow rungs and `opus` on the deep ones.

> ⚠️ A `pair.json` that does not parse **stops the bridge from starting**, rather than falling back
> to the defaults. A typo that reverted your ceiling silently would run the pair on numbers you
> believe you replaced, and nothing on screen would disagree with you.
>
> ⚠️ A level Claude Code does not know is **refused here**, because Claude Code itself does not refuse
> it: it prints a warning nobody reads in a chair's window and runs on its default.
>
> ⚠️ A running bridge reads the **models and the effort at each chair's next turn**. The **ceilings**
> are read at startup: restart `serve` to pick those up.

### 4. Write the Charter of Delegation

The Charter is the power of attorney: what the pair may decide while you are asleep. Both chairs
read it at the start of every session.

```powershell
& $S charter --seed "<what you want, in your own words>"
& $S charter                                                  # what is in force
```

The seed gives you a starting charter the first supervisor is expected to rewrite. Your objective is
kept **verbatim** and never summarised — every other section is the supervisor's reading of it, and
a reading is only checkable against the original.

> ⚠️ Write it in **English**. It is re-read by every successor session of both chairs, and a
> document half in another language is one no successor summarises back.

The six **immutable clauses** (I1–I6) are not amendable by any agent, for any reason, including to
raise capability. Changing them means editing SISYPHOS itself, by hand, as the operator.

`amend --clause <name> --raises "<capability>"` changes everything else.

### 5. What the pair knows how to do: the playbooks

`start` installs six playbooks into the project's `.claude/skills/`, where every Claude Code session
sees them by name and opens the one that fits:

| Playbook | When a chair opens it |
|---|---|
| `sisyphos-new-app` | building from nothing: PRD first, a real gate before any feature, one commit per update in your voice |
| `sisyphos-clock` | anything that happens at a time: candle closes, CI runs, market opens — sleep, don't poll |
| `sisyphos-markets` | trading: paper until your order points at a real account (an open tab, a key file, a `.env`), the limits from your words, keys that never leave where you put them, results read from the exchange, a bot that obeys STOP |
| `sisyphos-hunt` | hunting bugs with a shape — the inputs and conditions that break real software — instead of reading and declaring it fine |
| `sisyphos-research` | deciding what to build next from what people actually ask for, with the source cited |
| `sisyphos-looks` | making the app and its README look like a product, from real screenshots |

They are your standing order, so they are reinstalled whole on every start — a chair that edits one
gets it put back — and they are excluded in `.git/info/exclude`, so the app you publish does not
carry SISYPHOS's playbooks in its history. The seeded Charter's order of work names them: **plan,
build, hunt, fix, extend, polish, repeat.**

## Opening the chairs

```powershell
& $S serve                    # the bridge. Leave this terminal running.
```

In another terminal, in the same project:

```powershell
& $S open --chair worker
& $S open --chair supervisor
& $S chairs                   # what each seat holds, and where its window is
& $S windows                  # every SISYPHOS window on screen
```

`close --chair <c>` closes a chair **by window, never by process** — killing the process would take
the bridge with it.

Then start the loop by giving the worker something to do:

```powershell
& $S mission --to worker --text "..."
```

From there it runs itself: the worker closes its turn with `sisyphos turn`, the tool runs the gate
from a clean process, builds the dossier, wakes the supervisor on the model the ladder chose, and
the supervisor's `sisyphos verdict` delivers the next mission.

> `turn`, `verdict`, `brief`, `mission` and `quota` all go **through the running bridge**. Without
> one they say so and do nothing: no bridge means nothing is holding a turn to close.

## Watching it, and stepping in

```powershell
& $S watch                    # live: who is working, on which model
& $S wires --chair worker     # what the tool is seeing right now
& $S ceiling --chair worker   # how full that window is
& $S triage                   # the floor for the last turn, and why
& $S journal                  # what has not left this machine yet; --push sends it
& $S buttons                  # commands the pair asked for and cannot run itself
& $S button --click <id>      # you run one
& $S answers                  # what the pair asked you, and what you answered
```

The window shows the same state, read from the same host — there is deliberately no second source
of truth.

In the morning:

```powershell
& $S report                   # the last 12 hours; --since 3d for longer
```

What left the machine (commits, and pull requests merged), how many cycles were accepted or
returned, how deep the supervisor went on each (T0 reading … T3 audit — the cost, until there is a
real meter), what was asked in `SISYPHOS.md` without you and what the pair did meanwhile, how many
wake calls went out and whether any was late or lost — and, first, whether the pair is stopped or
parked. All of it read from disk; nothing is asked of a chair. It warns when the ladder looks like a
stamp (ten cycles, no audit) or the supervisor like a second worker (audit on more than a tenth).

`say --to <chair> --text "..."` types into a chair's window yourself.
`model --chair <c> --to <m>` asks a chair to switch model mid-flight (it is typed as `/model` into
that window, because a Claude Code session has no other way to change).

## Time: a chair sleeps, and the tool wakes it

A session has no clock, and it cannot wake itself. A chair waiting for an hourly candle either polls
— a turn every few minutes to learn that it is not time yet — or stops, and then nothing ever starts
it again. So the tool keeps the time.

```powershell
& $S clock                          # now, and when M1 … MN1 close next. No bridge needed.
& $S clock --candle H4 --offset +3  # a broker that cuts its candles at UTC+3
```

A chair puts itself to sleep, and stops:

```powershell
sisyphos sleep --candle H1 --why "read the closed candle and act on it"
sisyphos sleep --in 15m    --why "look at the CI run"
sisyphos sleep --until 09:30 --why "the market opens"      # your time; 09:30Z is UTC
```

At that moment the tool types a call into its window, starting with the time it measured — UTC and
yours — and the chair's own note from before it slept. Asleep costs nothing.

| Flag | What it means |
|---|---|
| `--candle` | `M1 M5 M15 M30 H1 H4 D1 W1 MN1`, or the exchange way, `1m 15m 1h 4h 1d 1w 1M` — capital `M` after the number is a **month** |
| `--settle 5s` | how long after the close the call lands (default 5 s, so the closed candle can be read). Negative wakes before it |
| `--offset +3` | where the exchange cuts its candles. Crypto exchanges cut in UTC and need none |

`cadence --candle H1 --why "..."` keeps calling a chair on every close until `cadence --stop`, so a
chair that forgets to sleep again costs one period, never the night. A longer `sleep` suspends the
rhythm until it ends.

The supervisor can hold the next mission until a moment:

```powershell
sisyphos verdict --turn t0012-worker --accept --why "..." --next "evaluate the 16:00 candle" --candle H1
```

The cycle is committed now; the worker is told nothing until the close, and then its turn opens with
the verdict and the mission in one letter.

> ⚠️ Nothing is called while the pair is parked on the allowance. Due calls go out when the window
> reopens, marked late, with how many closes passed unseen.
>
> ⚠️ A fast candle is allowed, and what it costs is said: an `M1` rhythm is 1,440 calls a day, each one
> a turn somebody pays for. Fast candles are for a bot the pair builds and tests; the chair supervising
> it wants a slower rhythm.

`alarms` lists who is asleep until when, and the last lines of `.sisyphos/clock.log`.

## Stopping everything

Clause I3 says the operator can stop everything, at any moment, and the stop is immediate. Three
ways, because they fail for different reasons:

```powershell
& $S stop --why "reading the night's log"      # works with no bridge running
```

- the red **STOP EVERYTHING** button in the window;
- creating the file `.sisyphos\STOP` by hand — from another machine through a synced folder, if that
  is all you have. An empty file is enough.

Stopped means **nothing new reaches either chair**: no mission, no wake call, no dossier, no wire.
Each chair is told once to finish its sentence, close its envelope and stop anything it started. The
work is not thrown away — a verdict given meanwhile is recorded and committed, and what would have
been delivered is kept on disk and goes out, marked late, when the pair is started again.

Anybody may stop it — a chair included, which is how a trading chair pulls the brake on a loss limit.
**Only the operator starts it again:**

```powershell
& $S go --i-am-the-operator "yes, resume the pair"
```

or **Resume** on the window's band. A `STOP` file that simply disappears without one of those is put
back by the bridge, and says so.

> ⚠️ Every chair is launched with `SISYPHOS_STOP_FILE` in its environment. Anything the pair starts
> that runs by itself — a trading bot above all — checks that file on every loop and exits when it
> exists. That is how I3 reaches a process SISYPHOS did not start.

## Recovering

```powershell
& $S recover                  # puts the pair back after a power cut
& $S rotate --chair worker    # move a chair's handoff along by hand
```

`recover` reopens what is gone and resumes the session that was in it — not just re-adopting a
window that is still there, which is what a power cut leaves you without.

### Coming back by itself after a reboot

`serve` recovers the pair when it starts — but after a Windows update at 3 a.m. nothing starts it.

```powershell
& $S autostart --on        # from an elevated terminal; or pass --autostart to start
& $S autostart             # is it registered, and what does it run
& $S autostart --off
```

It registers a Task Scheduler task for this project that runs a minute after you log on, elevated
(the broker has to be, or it cannot type into the chairs), with no time limit (the default would kill
the bridge after 72 hours). What it runs is `.sisyphos\launch\autostart.cmd`, and the task itself is
`.sisyphos\launch\autostart.xml` — both readable before Windows ever runs them. A `STOP` left in place
stays in force across the reboot.

## SISYPHOS working on SISYPHOS

You cannot compile over the binary that is running the loop, so the reflexive case builds in a
worktree and the swap is a separate, deliberate act:

```powershell
& $S self --prove                                   # build and test the candidate in a worktree
& $S self --promote <id> --i-am-the-operator "..."  # stage it. Nothing is swapped yet
& $S self --swap --i-am-the-operator "..."          # put the staged binary in place
& $S self --rollback --i-am-the-operator "..."      # put the previous one back, no build
```

## The brain

Each project keeps its long memory in an Obsidian vault beside its code — why each decision was
made, each trap with the symptom it produces, and each number with the method that measured it.

```powershell
& $S brain                    # the map of this project's brain; --create makes one
& $S recall <project>         # read another project's brain
& $S runbooks                 # what this machine knows how to do
& $S teach --title ... --command ...
```

The map, never the contents: a whole vault poured into a briefing drowns everything else in the
window, which is how a session with a big memory ends up performing worse than one with none.

## Licence

MIT.
