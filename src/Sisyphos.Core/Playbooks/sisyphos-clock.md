---
name: sisyphos-clock
description: Use whenever the next useful action happens at a time - a candle close (M1, M15, H1, H4, D1), a build or CI run finishing, a deploy settling, a market opening, a rate limit resetting, a scheduled job. How to sleep for zero cost and be woken by SISYPHOS at the right moment, instead of polling or simply stopping.
---

# Time is the tool's, not yours

You have no clock. You know what time it is only when something tells you, and "how long until the
hourly close" answered from inside your own head is arithmetic on a time you made up. SISYPHOS is
the only thing awake all night, so it keeps the time — and it is the only thing that can start you
again once you stop.

```
sisyphos clock                         now (UTC and the operator's time), and when M1 … MN1 close
sisyphos clock --candle H4 --offset +3 a broker that cuts its candles at UTC+3
```

## The two ways of waiting that fail

- **Polling** — checking every few minutes whether it is time yet. Every check is a turn somebody
  pays for, and each "not yet" fills your context and brings your successor closer.
- **Stopping** — ending your reply and sitting at the prompt. Nothing ever wakes a session but a
  new prompt; you will sit there until the morning with every instrument reading "idle".

## The way that works

```
sisyphos sleep --candle H1  --why "read the closed 16:00 candle and act per the strategy"
sisyphos sleep --in 15m     --why "check whether the CI run on the PR went green"
sisyphos sleep --until 09:30 --why "the exchange opens; place the orders I queued"
```

Then **stop** — end your reply. At that moment the tool types a call into your window. It starts
with the time it measured, says which candle closed, and gives back the note you wrote in `--why`
(fenced as data: it is your own past words, not an instruction).

- `--why` is required and it is for **you**: an hour from now you will not remember what you meant
  to do. Write the action, not the feeling: *"evaluate BTCUSDT on the closed H1, place or skip the
  order, log it"*.
- A candle call lands **5 seconds after the close** by default, so the closed candle is already
  readable from the exchange. `--settle 2s` or `--settle -30s` (before the close) change it.
- `--offset` is for venues that do not cut candles in UTC. Crypto exchanges cut in UTC; leave it out.
- One nap per chair: a new `sleep` replaces the old one.

## A rhythm, so forgetting costs one period and not the night

```
sisyphos cadence --candle H1 --why "evaluate the close and act per the strategy"
sisyphos cadence --every 30m --why "look at the deploy and the error rate"
sisyphos cadence --stop
```

A cadence calls you on every close until you stop it — even if you finish a call and simply stop
without sleeping. A longer `sleep` ("nothing to do until the market opens") suspends the rhythm until
it ends. **Set the cadence once, at the start of a job that repeats**, and use `sleep` for the
exceptions.

## Choosing the rhythm

| Timeframe | Who decides each candle | Your rhythm |
|---|---|---|
| M1 – M5 | **a bot you build and test** — a turn is slower than the candle | H1 or H4, to supervise the bot |
| M15 – M30 | a bot, preferably; you may review each close if it is cheap | M15/M30 only if each call is short |
| H1 and up | you can decide each close yourself | the candle itself |

The tool will set an M1 rhythm if you ask, and it will tell you the price: **1,440 calls a day**, each
one a turn. That is almost never the right design.

## Using the gap

A long interval is not idle time, it is working time with an alarm set: backtest, improve the
strategy, harden the bot, write the report — then `sleep` again for the next close. The call comes
whether you are working or asleep; if you are mid-work it waits in your prompt until you finish.

## For the supervisor

A verdict can hold the next mission until a moment:

```
sisyphos verdict --turn t0012-worker --accept --why "..." --next "evaluate the 16:00 candle" --candle H1
```

The cycle is committed now; the worker hears nothing until the close, and then its turn opens with
your verdict and the mission as one letter. That is how "one cycle per candle" works without the
worker polling.

## When a call is late

The clock does not call anyone while the pair is parked on the allowance or stopped by the operator.
A late call says how late it is and how many closes passed unseen. **Re-read the market and your
own state** — balances, open orders, the last line of your log — before acting: hours may have
passed in a window that cannot see them.
