repo: winkidney/agent-workbench
pinned: 40037ab9d48bd2f4e2851259a93bbfd190cf676f
pinned-tag: v0.12.0
followed-at: 2026-12-23
# Upstream

This client follows [winkidney/agent-workbench](https://github.com/winkidney/agent-workbench),
the Go program it reimplements as a Windows 11 desktop client.

- repo: wanvfx/agent-workbench-windows (this repository)
- upstream: winkidney/agent-workbench (read-only reference)
- pinned: 34dd0f04f925447dbcd0a11f9d70e33e12691982
- release: v0.11.1

The client's own version is the upstream tag it follows: `WorkbenchVersion` in
Directory.Build.props, set by `bump.py --version`, so Settings → About reads the
same number as the upstream release it tracks. `bump.py --pin` alone does not
change it; pass `--version` in the same run or the two drift apart.

The keys at the top are the machine-readable part: `repo:` and `pinned:` are
read by `scripts/check_upstream.py`; `bump.py` rewrites `pinned:` (with `--pin`),
`pinned-tag:` (with `--tag`) and `followed-at:` (the day the pin moved), and
`--version` sets `<WorkbenchVersion>` in `Directory.Build.props`. The bullets
below repeat the same facts for a person.

## What maps to what

| Upstream (Go) | This client (C#) |
| --- | --- |
| `internal/workbench/manager.go` | `src/AgentWorkbench/Manager*.cs` |
| `internal/workbench/*_receive.go`, `stream.go` | `src/AgentWorkbench/ManagerReceive.cs` |
| `internal/workbench/sessionlist.go`, `sidebar.go` | `src/AgentWorkbench/ManagerSessions.cs` |
| `internal/workbench/control.go`, `queue.go`, `steer.go` | `src/AgentWorkbench/ManagerTurns.cs` |
| `internal/workbench/server.go`, `*.go` handlers under `/api/` | `src/AgentWorkbench/Server.cs` |
| `internal/workbench/store.go`, `retention.go` | `src/AgentWorkbench/Store.cs` |
| `internal/workbench/dirs.go`, `instance.go` | `src/AgentWorkbench/Paths.cs` |
| `internal/workbench/agents_setup.go`, `agents_login.go`, `agents_api.go` | `src/AgentWorkbench/Agents.cs` |
| `internal/workbench/native.go`, `claude_records.go`, `rollout.go` | `src/AgentWorkbench/Native.cs` |
| engine protocols: Claude stream-json, Codex app-server, agy ACP | `src/AgentWorkbench/Protocols.cs` |
| `internal/workbench/launch_direct.go`, `proc_windows.go` | `src/AgentWorkbench/DirectProcess.cs` |
| `internal/workbench/manager.go` (idle timeout, engine lifecycle) | `src/AgentWorkbench/Runtime.cs`, `Session.cs` |
| `internal/workbench/uploads.go` | `src/AgentWorkbench/Uploads.cs` |
| `web/` (React, embedded with `go:embed`) | `web/` (same sources, served by the client) |
| `internal/workbench/about.go`, `update.go` | `src/AgentWorkbench/About.cs` |

`docs/architecture.md` and `docs/verification.md` upstream are the specification;
this repository mirrors both.

## When upstream changes

1. **Read before writing.** Compare upstream `docs/architecture.md` with this
   repository's copy, section by section, before touching code; a behavior the
   docs describe differently is the change to port.
2. **Follow the protocol, not the Go code.** Where the two disagree on a protocol
   (Claude stream-json, Codex JSON-RPC, agy ACP), the CLI's own behavior wins: a
   protocol change is ported to `Protocols.cs` first, and the client keeps talking
   to a CLI that predates it.
3. **Pin and log every port.** Land the port, then move the pin with
   `python scripts/bump.py --pin <sha> --tag <tag> [--version <ver>]` above, and
   say in the pull request what moved; a breaking upstream change is reported
   before any code is written.
