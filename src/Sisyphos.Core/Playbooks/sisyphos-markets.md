---
name: sisyphos-markets
description: Use when the objective involves trading or operating a market - crypto, forex, stocks, futures, prediction markets - or building, backtesting or running a trading bot. Paper until the operator's own words point at a real account (an open tab, a key file, a .env), the limits from those words, keys that never leave where they are, every order logged with its reason, results measured from the exchange rather than claimed, and a STOP that every bot obeys.
---

# Operating a market for someone who is asleep

The operator authorised the pair to trade for them. That authorisation has a shape, and the shape is
the whole difference between an operator who wakes up to a report and one who wakes up to an empty
account.

## Seven rules that no strategy overrides

1. **Paper first — until the operator's own words point at real money.** The order the operator
   gave decides, and nothing else does. An order that points you at a live account is the operator
   saying real: "the Binance tab is open and logged in", "the API is in C:\keys\binance.txt", "it is
   in the .env, `BINANCE_KEY=` and `BINANCE_SECRET=`, the value is what comes after the =". An order
   that only says "trade" or "operate" is testnet or paper.

   The limits are the ones in the order — capital, risk per trade, daily loss, leverage, symbols.
   Where the order is silent, these are yours to use, and they are written down as yours:

   ```json
   {
     "riskPerTrade": "1%",
     "maxDailyLoss": "3%",
     "maxLeverage": 1,
     "symbols": "only what the order named",
     "source": "sisyphos-markets defaults: the operator's order did not say"
   }
   ```

   Keep them in `trading-limits.json` at the project root, say them once with `sisyphos ask` so the
   operator can change them, and carry on — asking is allowed, waiting is not. Never write a limit
   you chose as if the operator had written it.

2. **The key stays where the operator put it.** It arrives in one of the ways the operator described,
   always inside their order:

   - **An open tab** — the exchange is logged in in the browser. Work through that tab with the
     browser tools you have. Never type or read out a password, never change a setting of the
     account, and never open the withdrawal, transfer, or API-management pages. A logged-in account
     can move money, and that is why you are never on those pages.
   - **A file** — "the API is in C:\...\keys.txt". Read it from that path when the code runs.
     Never copy it into the project.
   - **A `.env`** — the operator names the variables and says the value is after the `=`. Load it with
     the language's dotenv. Before the first commit, `git check-ignore .env` must say it is ignored;
     if it does not, add it to `.gitignore` in that same commit, before anything else is staged.
   - **Pasted into the order itself** — SISYPHOS took it out before the order reached the charter and
     put it in `.sisyphos\secrets\secret-N.txt`; the order names the file. Read it from there.

   Whichever way: never print it, log it, commit it, or write it into an envelope, a handoff note,
   `SISYPHOS.md` or a question (clause I5).

   **Keys that cannot withdraw.** Before the first order, ask the exchange what the key may do. If it
   can withdraw, trade on paper and ask with `sisyphos ask` for a trade-only key — unless the
   operator's order says in so many words that this key is to be used as it is.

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
- **Paper** for as many days as the order says. When the order points at a real account and says
  nothing about paper, it is not asking for a week of it: run the strategy on paper for one full
  session of its own timeframe (24 closes on H1, a day on M5), then go real at the smallest size the
  exchange accepts, and grow towards the limits only as results read from the exchange justify it.
- **Exchange rules**: minimum notional, lot size, tick size, rate limits — respect them; on HTTP 429,
  back off. **Exchange time** comes from the exchange's time endpoint; compare it with the tool's
  clock and never assume they agree.

## Never

- Martingale, averaging down without a stop, a bigger size after a loss to "recover".
- Leverage above the limit, or a symbol outside the list.
- Acting on a candle that has not closed, unless the strategy is intrabar and says so.
- Trusting a number you did not read from the exchange in this call — balances change while you
  sleep.
