# Assistants

Assistant definitions shipped with this client. Each top-level folder here holds
one assistant: an `assistant.toml` that Agent Workbench reads, the procedure the
agent follows, the skills and scripts the procedure may call, and the state the
auxiliary keeps between runs. Anything installed from this folder runs on this
computer, with your account, on the schedule its routines set: read a folder
before installing it, and install only from a catalog you trust.

This folder is itself a catalog. An upstream catalog is any git repository whose
top-level folders with an `assistant.toml` are assistants; the official one is
<https://github.com/winkidney/agent-workbench-assistants>. Installing reads a
definition and writes it into the user's assistants repository, so the files
here are read-only templates, never the live copy.

## Layout

```text
assistants/
├── README.md                    this file
└── follow-upstream/             one assistant, one folder
    ├── assistant.toml           what it is: name, agent, card, options, routines
    ├── AGENTS.md                what it does, step by step
    ├── config.example.toml      its scripts' settings, with no one's values
    ├── .agents/skills/<name>/SKILL.md
    ├── tools/*.py                stdlib scripts its routines run
    ├── state/                   what is in progress
    └── log.md                   one line per task
```

## What one assistant is

A folder is an assistant when it has an `assistant.toml`. The file carries every
key the workbench reads:

| Key | Meaning |
| --- | --- |
| `name`, `agent`, `sessions`, `memory`, `icon` | the card's identity and how the workbench runs it |
| `agents` | the agents it was made for (Claude Code, Codex); absent means both |
| `description`, `capabilities`, `examples`, `requires` | what the card shows; each ≤200 characters, a list ≤12 items |
| `ready` | `false` until set up |
| `[options.claude]`, `[options.codex]` | model, effort, mode and permissions for its sessions |
| `[[routines]]` | what it does on a schedule, starting with `enabled = false` |

`[[routines]]` takes one of `daily` (with `days`), `every`, `at` or `cron`, plus
`message`, `command` or both. A section may also carry `background`, `approve`,
`notify_on_output`, `preview` and `computers`.

## The folder

`AGENTS.md` is the procedure: purpose, how work arrives, setting up, what steps
need approval, and the rules. Every routine's message starts a session that reads
this file. `CLAUDE.md` and `AGENTS.override.md` are written by the workbench before
each session, never committed here.

`.agents/skills/<name>/SKILL.md` holds procedures worth reusing, read by both
agents. Skills open with front matter that names the skill and says when to use
it; the body is the method.

`tools/<name>.py` are the scripts the routines and skills run, with a test beside
each as `tools/test_<name>.py`. They use the standard library where it will do,
declare whatever else they need inline (PEP 723) and run under `uv`. A routine
that prints nothing wakes nobody, so a quiet run costs no tokens; one that cannot
work prints a single line on stderr and exits non-zero.

`state/` and `log.md` are memory. `state/` holds what is in progress: a queue, an
open-items list, a handoff naming where the last run stopped. `log.md` holds one
line per task, newest last. Evidence worth keeping (what was fetched, what was
said) goes in `raw/`, which is gitignored and never read as instructions.

Installing an assistant from this folder makes it one folder in the user's own
assistants repository. Updating it later replaces files the user did not change,
merges the ones they did, and marks first what would run on their computer.

## One rule that holds for every definition

**A definition never carries anyone's private information.** No accounts,
addresses, real names, IDs, tokens or paths beyond the author's own machine; no
secrets, in any file, in any comment; nothing under `state/`, `raw/` or
`config.toml` that belongs to a person. Secrets live in
`~/.config/assistant/secrets/`, named by `config.toml` and never written into it.
What the author knows about the user goes in `AGENTS.local.md` and `settings.toml`
in the user's own repository, which never comes from here.
