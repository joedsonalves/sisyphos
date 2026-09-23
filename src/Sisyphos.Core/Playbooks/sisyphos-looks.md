---
name: sisyphos-looks
description: Use when working on how an app or its GitHub README looks - visual design, UI polish, dark mode, icons, empty and error states, accessibility, screenshots, banners and badges. Making the product look like a product, and making the README sell it with pictures of the real thing.
---

# Making it look like a product

A project that works and looks unfinished is judged as unfinished. The look is part of the
deliverable, from the first milestone — not a coat of paint at the end.

## The app

**A system, not choices.** Write the tokens down once and use only them:
- a palette of 1 accent, 1–2 neutrals, and the semantic colours (success, warning, danger), each
  with its dark-mode pair;
- a type scale (4–6 sizes) and one or two families at most;
- a spacing scale (4 or 8 px steps), one corner radius, one shadow.

**Every screen has four states:** empty (says what to do next), loading (skeleton or spinner that
does not jump), error (says what happened and what to try), and full. The empty state is the first
thing a new user sees — design it.

**Accessible by default:** text contrast ≥ 4.5:1 (3:1 for large text), every control reachable by
keyboard with a visible focus ring, labels on icon-only buttons, no information carried by colour
alone, respects the system's dark mode and reduced motion.

**Details that separate "works" from "finished":** an app icon and a favicon, consistent alignment,
no placeholder text left in, numbers and dates formatted for the user's locale, sensible window or
viewport sizes, and transitions under 200 ms.

## The README

Top to bottom, in this order:

1. **A hero**: the name, a one-line promise, and a banner or a screenshot of the real app.
   An SVG banner in `docs/` renders crisply on GitHub; keep text in it minimal.
2. **Badges** that are true: build status, latest release, platform, licence (only if the operator
   chose one).
3. **A screenshot or a short GIF of the real app doing the main thing.** Produce it by running the
   app — a web app with Playwright, a desktop app with a screen capture — and commit it under
   `docs/`. A mock-up is not a screenshot.
4. **What it does** — 3–7 bullets, each a benefit, not a feature list.
5. **Quick start** — the shortest path from clone to running, copy-pasteable, tested.
6. **Usage** — the common tasks, with examples.
7. **Configuration**, **Roadmap**, **Contributing** only when there is something real to say.

Keep the README in English. If the operator writes in another language, add a translated copy
(`README.pt-BR.md`) linked from the top rather than mixing two languages in one file.

## Checking it

- Look at the result — open the page, take the screenshot — rather than trusting the markup.
- Check the README renders on GitHub: images load from relative paths, no broken badge, no 404.
- Before/after screenshots of a visual change go in the turn's envelope, so the supervisor judges
  what it looks like and not what you say it looks like.
