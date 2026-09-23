---
name: sisyphos-new-app
description: Use when the objective is to build an app, a tool, a game or a site from nothing, or when the project has no PRD.md yet. How the pair goes from the operator's one sentence to a first working release - PRD first, a real machine gate before any feature, one commit per delivered update in the operator's own voice, and a README that looks like a product from the first milestone.
---

# From one sentence to a first release

The operator gave one sentence and went to bed. Everything below is yours to decide — stack,
architecture, names, order — as long as you write down why. The Charter is the power of attorney;
this is the craft.

## The order, and why it is this one

1. **PRD** — what, for whom, and what "done" means, before a line of code.
2. **Gate** — a real build and a real test that the tool runs after every turn.
3. **Walking skeleton** — the thinnest thing that starts, does one real action end to end, and
   passes the gate.
4. **Features**, one per turn, each one a commit.
5. **README and look** from the first milestone, not at the end (see `sisyphos-looks`).
6. Then the loop that never ends: hunt → fix → research → extend → polish (see `sisyphos-hunt`,
   `sisyphos-research`).

Skipping 1 builds the wrong thing well. Skipping 2 means nothing you say is checkable, and the
supervisor is told so in every dossier.

## 1. PRD.md, at the root, before any code

Write it in the operator's language when the Charter's objective is in it; the code, the commits
and the README stay in English. Keep it short enough to re-read every session.

```markdown
# <Name> — PRD
## The problem            one paragraph, the operator's sentence quoted verbatim
## Who it is for          one or two concrete people, not "users"
## What it does           the 3–7 things, in the order they will be built
## What it does not do    the scope you are refusing, so nobody drifts into it
## Stack, and why         the choice and the alternative you rejected
## Screens / surfaces     a line each; a sketch if it helps
## Done, per milestone    checkable: "a user can X and the test Y proves it"
## Risks                  what could make this fail, and the first check for each
```

Choose the stack for the objective, not for novelty: what runs on the operator's machine today
(`sisyphos runbooks` says what this machine has), what has a test runner, what can produce a
screenshot for the README. Say what you rejected.

## 2. The gate before the first feature

- `sisyphos gate --steps` must show a real build and a real test. If it says **measured NOTHING**,
  or guessed the wrong stack, write `.sisyphos/gate.json` — build, test, and lint if the stack has
  one.
- A test suite that runs zero tests is not a gate. Write the first test with the skeleton.
- Keep the gate fast. A gate that takes fifteen minutes is run fewer times than it should be.

## If the folder already had files

`sisyphos start` makes the repository with an empty first commit — it never commits what it has not
read. So when the folder already held a project, your first turn is to look at it: ignore what must
not be published (build output, dependencies, anything with a secret in it), then let the first
accepted cycle bring the rest under version control, with a `--did` that says exactly that —
*"Bring the existing project under version control"*. The supervisor sees every file in that dossier.

## 3. Secrets never enter the repository

Before you create a `.env`, a key file or a local database with real data, its pattern is in
`.gitignore`. Every accepted change is committed — `git add -A` — so anything not ignored by then
is published with the next cycle. Adding to `.gitignore` is allowed; removing a line from it never
is.

## 4. One commit per delivered update, in the operator's voice

You do not commit and you do not push: the tool does, after the gate ran and the supervisor
accepted. It writes the commit from **your envelope**, so the envelope is the commit:

- `--did` becomes the **subject**: imperative, English, under 72 characters, what changed for a
  person using it. *"Add the weekly summary screen"* — not *"Worked on the UI"*.
- `--why` becomes the **body**, verbatim: English, **first person, as the operator** — *"I split
  the parser because the old one dropped the last field."* Never *"the worker"*, *"the AI"*,
  *"Claude"* or *"SISYPHOS"*: whoever reads this history is reading the operator.
- **No trailers, ever**: no `Co-Authored-By`, no `Generated with`, no `Signed-off-by`. The tool
  strips trailer-shaped lines anyway; do not make it.
- One delivered thing per turn. A turn that is core, tests, CLI and screen of one feature is one
  commit; two features are two turns.

When the project publishes by pull request, the tool pushes a branch, opens the PR with the same
title and body, and merges it once accepted. When the operator said it stays local, nothing leaves
the machine — do not add a remote, do not push, do not create a repository.

## 5. Releases

When a milestone in the PRD stands up and the gate is green: a tag `vX.Y.Z` and, if the project
publishes to GitHub, a release with notes in the operator's voice (`gh release create`). A release
is inside the repository, so it is yours to make. A package registry, an app store or any site
outside the repository is not — that is publishing in the operator's name, and it is theirs.

## 6. What is not yours to decide

- The **licence**: a legal act, not a technical one. Leave it out and `sisyphos ask`.
- Anything that **costs money**, needs an **account**, or is **signed** in the operator's name.
- **Public vs private**: the operator chose when they started; do not change a repository's
  visibility.

Ask with `sisyphos ask --q ... --why ... --anyway ...`, take the reversible option, and keep going.
