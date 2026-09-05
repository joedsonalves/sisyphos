# SISYPHOS

Two Claude Code sessions working as a pair — a supervisor and a worker, each in its own elevated
terminal window — kept in a productive loop with nobody in the room.

The worker executes. The tool measures. The supervisor triages what the tool measured, says what
was done and why, and hands out the next assignment. Then it goes round again. When a session
fills its context window it hands the turn to a successor in the same chair and dies. The chair
does not.

> *Il faut imaginer Sisyphe heureux.* The boulder never reaches the top. The point of this tool is
> not to get it there — it is that nobody has to be awake to push it again.

**Status: design settled, nothing built yet.** This repository currently holds the shape of the
thing. The build order is in the design document.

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

## Licence

MIT.
