---
name: sisyphos-hunt
description: Use when the mission is to hunt bugs, harden the project, or check that something "works" - and before claiming anything works. Hunting with a shape - the concrete inputs, states and conditions that break real software - instead of reading the code and declaring it fine.
---

# Hunting bugs with a shape

"Hunt for bugs" with no shape degenerates into reading the code and declaring it fine. That costs a
turn and produces a clean report from a session that looked at nothing. A hunt is a list of
conditions you actually **run** the thing under, and every one you run is written down — found or
not.

## The list — run it, do not read it

**Input**
- empty, whitespace-only, and absent (null, missing field, missing file)
- enormous (10 MB string, 100k rows) and tiny (one character, one row)
- malformed: wrong type, wrong encoding, truncated JSON, a BOM, CRLF vs LF
- the edges: 0, -1, max int, NaN, dates on 29 February, 31 December → 1 January, DST changes
- text with accents, emoji, right-to-left, quotes and backslashes; paths **with spaces and accents**

**Environment**
- network down, slow, or returning 500 / 429; DNS failing; a timeout mid-response
- disk full, file locked by another process, read-only folder, permission denied
- two instances at once; the same action twice in a row; a double click
- a clock that is off, a different time zone, a machine in another language (numbers and dates
  format differently — `1.440` is one thousand four hundred and forty in Portuguese)

**State**
- first run with nothing on disk; an upgrade over data written by the previous version
- a crash in the middle of a write, then a restart
- the undo of every action; cancel halfway through every long action

**Surface**
- every error path: does the user see something they can act on, or a stack trace, or nothing?
- the unhappy route through every screen: back button, refresh, closing mid-flow
- for a web app: mobile width, keyboard only, a screen reader label on every control

## What to do with what you find

1. Write the **failing test first**, then fix it, and the test stays. A fix without a test comes
   back.
2. One bug, one turn, one commit — the Charter's order is "every bug found is taken before any new
   feature".
3. Say it in the envelope in plain words: the input, what happened, what should have happened.

## What to write when you find nothing

The list of what you ran, and the one you would try next. "No bugs found" with no list is the report
the supervisor is told to send back.
