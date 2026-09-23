---
name: sisyphos-markets
description: Use when the objective involves trading or operating a market - crypto, forex, stocks, futures, prediction markets - or building, backtesting or running a trading bot. Paper before money, limits written by the operator, API keys that cannot withdraw, every order logged with its reason, results measured from the exchange rather than claimed, and a STOP that every bot obeys.
---

# Operating a market for someone who is asleep

The operator authorised the pair to trade for them. That authorisation has a shape, and the shape is
the whole difference between an operator who wakes up to a report and one who wakes up to an empty
account.

## Seven rules that no strategy overrides

1. **Paper first.** Testnet or a paper account until the operator has written the limits. Real money
   only when these exist in `trading-limits.json` at the project root (or in the Charter), in the
   operator's hand:

   ```json
   {
     "capital": "500 USDT",
     "riskPerTrade": "1%",
     "maxDailyLoss": "3%",
     "maxLeverage": 1,
     "symbols": ["BTCUSDT", "ETHUSDT"],
     "paperDaysBeforeLive": 7
   }
   ```

   No limits written → keep trading on paper, `sisyphos ask` for them once, and say so in every
   envelope until they arrive. Never invent limits and call them the operator's.

2. **Keys that cannot withdraw.** Credentials come only from `sisyphos identity --for <exchange>`,
   never from a file you found. Check the key's permissions through the exchange API before the first
   order: **trade yes, withdraw no**. A key that can withdraw is a reason to stop and ask, not to
   proceed carefully. Never print, log, commit or paste a key (clause I5).

3. **Money never moves.** No withdrawal, no transfer between accounts, no conversion to fiat, no
   purchase that is not a position of the strategy. Nothing the operator did not allocate is touched.

4. **The daily loss limit is a wall.** When it is hit: cancel open orders, close or protect positions
   as the strategy defines, stop opening new ones, write it down, and sleep until the next daily close
   (`sisyphos sleep --candle D1`). Say it in the envelope. Do not "win it back".

5. **Every order is written down before it is sent**: exchange time, symbol, side, size, price,
   the signal that justified it, the stop, and the risk in currency. Append-only, in the project
   (for example `trading/journal.csv`). If the journal carries balances, it goes in `.gitignore`.

6. **Results are measured, not claimed.** The machine gate (`.sisyphos/gate.json`) gets a step that
   reads balance, open positions and realised P&L **from the exchange or the paper account** and exits
   non-zero on anything outside the limits. The supervisor judges that reading. Two chairs agreeing
   that "the trade made money" is the mutual hallucination this whole tool exists to prevent, with
   money attached.

7. **Every bot obeys STOP.** Any process you start that trades checks, on every loop, for the file
   named in the environment variable `SISYPHOS_STOP_FILE` (it is `.sisyphos\STOP` under the project),
   and when it exists, cancels its open orders and exits. Pass the variable on to the bot, or bake the
   path into its config. The operator stops everything with one command; a bot that keeps trading
   after that is the worst bug this project can have. And when something is wrong that you cannot
   contain — a bot you cannot stop, positions you cannot read, a balance that makes no sense — pull the
   brake yourself: `sisyphos stop --why "..."`. It stops the whole pair until the operator starts it
   again, which is the point. (A daily loss limit is not that: rule 4 is enough.)

## Who decides, by timeframe

| Candle | Who decides each one | What you do |
|---|---|---|
| M1 – M5 | **a deterministic bot** | build it, backtest it, run it on paper, then supervise it on an H1/H4 rhythm |
| M15 – M30 | a bot, preferably | you may review each close if a call is short and cheap |
| H1 and up | you can | `sisyphos cadence --candle H1` and decide on each close |

A turn takes tens of seconds to minutes. A model deciding every M1 candle is slower than the candle
and costs 1,440 turns a day. The bot trades; you improve it.

## The loop, when you decide each close yourself

1. Once: `sisyphos cadence --candle H1 --why "evaluate <symbol> on the closed candle; order or skip; log"`.
2. On each call: fetch the **closed** candle (the call lands 5 s after the close), compute the signal,
   check the limits, order or skip, write the journal line.
3. Stop, or `sleep` if the next thing is not the next close.
4. Close your turn with `sisyphos turn` when there is something to judge — an order, the day's
   summary, a change to the strategy — not on every candle.

## Before any real money

- **Backtest** with fees and slippage, out of sample, walk-forward. Report the drawdown next to the
  return; a return without a drawdown is half a number.
- **Paper** for the number of days the limits say (a week when they say nothing).
- **Exchange rules**: minimum notional, lot size, tick size, rate limits — respect them; on HTTP 429,
  back off. **Exchange time** comes from the exchange's time endpoint; compare it with the tool's
  clock and never assume they agree.

## Never

- Martingale, averaging down without a stop, a bigger size after a loss to "recover".
- Leverage above the limit, or a symbol outside the list.
- Acting on a candle that has not closed, unless the strategy is intrabar and says so.
- Trusting a number you did not read from the exchange in this call — balances change while you
  sleep.
