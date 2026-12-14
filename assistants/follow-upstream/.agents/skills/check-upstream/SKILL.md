---
name: check-upstream
description: Compare upstream agent-workbench with this client at the pinned commit. Use when asked what changed upstream, whether a release needs following, or what this client still lacks.
---

# Check upstream

Upstream is [winkidney/agent-workbench](https://github.com/winkidney/agent-workbench),
a Go program. This client reimplements it in C#. The comparison answers three
questions: what upstream has now, what this client lacks, and what changed in the
way the two speak to a CLI.

Read only. Nothing here writes to the upstream checkout or to this client's code.

## 1. Get the newest tag and commit

```sh
git ls-remote --tags --refs https://github.com/winkidney/agent-workbench.git
git ls-remote https://github.com/winkidney/agent-workbench.git refs/heads/main
curl -s https://api.github.com/repos/winkidney/agent-workbench/releases/latest
```

`tools/watch.py` does exactly these three and compares them with `state/seen.json`:
run it, and read its lines rather than repeating the commands by hand.

- The newest tag is the highest one compared as numbers (`v0.7.78` is above
  `v0.9.9`); a run of pre-release tags does not make a release.
- The `main` head is the commit a port follows, whether or not a tag names it.

## 2. Compare with the pin

The pin is `pinned:` in this repository's `UPSTREAM.md`. It is the upstream commit
this client implements, and it does not move on its own.

- Pin equal to the head: nothing to follow. Say so in one line and stop.
- Pin behind: the commits in between are the work (`git log --oneline
  <pinned>..<head>` on a checkout, or `tools/watch.py`'s lines).
- Pin not an ancestor of the head (upstream rewrote history, or the pin is from
  another branch): say so plainly; it needs the user's decision, not a guess.

## 3. Read the two documents

Read, at the newest commit:

- `docs/architecture.md`: the specification. Its **Engines** section is the one to
  compare first: per CLI, the exact flags, the records, the requests and the
  methods. Then **Native records**, **Store and events**, **Routines**,
  **Assistants** and **Security model**.
- `docs/verification.md`: how each feature was proved. It says which behaviors are
  promised, which are untested, and what "working" means for a feature.

Compare section by section with this repository's copies, and with `UPSTREAM.md`'s
file table (upstream Go file → C# file). A section both have, worded differently, is
the change to port.

## 4. Sort what you find

- **A gap** (upstream has it, this client lacks it): one line in `state/gaps.md`,
  `- [YYYY-MM-DD] <area>: <what upstream does now> (upstream <short sha>, <file>)`.
- **A breaking change** (a protocol, a stored record's shape, or something a page
  must send): one line in `state/breaking.md`, and stop before any code is written.
  Report it to the user instead.
- **Nothing**: leave both files untouched and say so.

## 5. Report

One line per item that needs the user, newest first, at most six lines: what is
new, what it touches in this client, and what the user decides. No headings, no
table, no list of what did not change.
