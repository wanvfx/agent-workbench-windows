# Architecture

Agent Workbench for Windows is one .NET program (`src/AgentWorkbench`): a WPF window that hosts a WebView2, and the HTTP server the page talks to. The page is a fork of upstream's React app, embedded into the assembly. The C# code drives the same three CLIs the Go workbench drives, over the same protocols, and reads the same records.

```text
window (WPF) ── WebView2 ──▶ agent.localhost:PORT ──HttpListener──▶ AgentWorkbench.exe
                                                                        │
                                                                        ├── SQLite (index, settings, events)
                                                                        ├── engines: claude -p … / codex app-server / agy acp
                                                                        └── native records (~/.claude, ~/.codex, ~/.gemini) — read only
```

## Layout

- `src/AgentWorkbench/Program.cs` — the command line (`start`, `serve`, `status`, `doctor`, `version`, `install`, `uninstall`) and the single-instance guard.
- `MainWindow.cs` — the window: a WebView2 on the client's own address, a fallback when the page does not load, and nothing else. The page is the product.
- `Server.cs` — the HTTP API under `/api/` and the page's static files. One `HttpListener` with a wildcard prefix; a request is admitted by its Host (`agent.localhost` or `127.0.0.1`), not by the listener.
- `Manager.cs`, `ManagerSessions.cs`, `ManagerTurns.cs`, `ManagerReceive.cs` — one `Manager`, split across four files. It owns every session's `Runtime`: the engine process, the turn, the requests waiting for the user, the queue.
- `Protocols.cs` — one class per agent (`ClaudeProtocol`, `CodexProtocol`, `AgyProtocol`) holding that agent's message, answer and control shapes. `Protocols.For(agent)` picks one.
- `DirectProcess.cs` — an engine as a child process in a Job Object; `Win32.cs` is the P/Invoke for that.
- `Native.cs` — `NativeCatalog` and its three readers: `ClaudeNative` (JSONL), `CodexNative` (`state_5.sqlite`), `AgyNative` (`conversation_summaries.db`). All read-only.
- `Store.cs` — SQLite in WAL mode: the session index, settings and a seven-day event cache.
- `Agents.cs` — which program runs each agent, and where its home is.
- `Uploads.cs`, `Session.cs`, `Runtime.cs`, `Json.cs`, `LineReader.cs`, `Paths.cs`, `About.cs` — the rest, each by its own name.

The whole `internal/` of upstream maps onto `src/AgentWorkbench/`; [UPSTREAM.md](../UPSTREAM.md) is the table of which Go file each C# file stands for.

## Engines

Each session's agent is the official CLI, started in the session's launch directory and spoken to over stdin and stdout. `DirectProcess.Start` runs it through the `.cmd` shim npm installs; the shim resolves to `claude.exe`, and stdin/stdout reach it through `cmd.exe` because the process inherits the same handles.

- **Claude Code:** `claude -p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --permission-prompt-tool stdio --allowedTools=…` plus `--include-hook-events --prompt-suggestions` when the binary's `--help` lists them (`ClaudeTakes`, the same reason as upstream's `claudeTakes`). `--resume <id>` continues a session. The engine is `ready` when the `control_response` to the `initialize` control request arrives; that request is sent with the fixed id `init`.
- **Codex:** `codex app-server`, JSON-RPC. `initialize` then `thread/start` or `thread/resume` (with `excludeTurns`, since history comes from `thread/turns/list`). Server-initiated requests with an `id` are approvals or questions.
- **Antigravity:** `agy acp --disable-telemetry`, JSON-RPC (ACP). `initialize` then `session/new` or `session/resume`. Permissions arrive as `session/request_permission`, questions as `elicitation/create`. An answer picks an `optionId` the request offered, rather than writing a decision.

## Records are the truth

The CLIs' records are read, never written. `NativeCatalog` projects them into a session list:

- Claude's `~/.claude/projects/<project>/<session>.jsonl`, read by name and summarized from the first records only.
- Codex's `~/.codex/state_5.sqlite`, opened `mode=ro`.
- agy's `~/.gemini/antigravity-cli/conversation_summaries.db`, opened `mode=ro`, with the conversation's folder taken from its `workspace_uris`.

The client's own `workbench.db` holds only what has no native record: the session index, settings, and a seven-day event buffer. Dropping it loses settings and a week of events, not a conversation.

## A session's life

1. `POST /api/sessions` makes a session under a workbench token.
2. The first message calls `Manager.Start`, which launches the engine, sends the initialize, and waits up to 30 s for the CLI to answer.
3. The CLI names the session; `MoveToNative` re-keys it from the token to `claude:<id>` (or `codex:` / `agy:`), drops the token's store row, and emits a status with `previousId`.
4. A turn runs; the engine's records arrive in `Manager.OnMessage` (keyed by the stable `Runtime`, so the token→native move never drops a record).
5. The turn ends at the CLI's own end-of-turn record; the queue goes on unless the turn failed.

## Event stream

`Store.Append` records every event in order; the SSE loop on `/api/events` reads after the page's cursor and sends `event: hello`, per-event `id:`/`data:`, and `event: ping` when quiet. A page reconnects and resumes after the last id it saw.

## Security model

- The listener is loopback, and a request is admitted only when its Host is `agent.localhost` or `127.0.0.1`: a page on another site cannot read it, and a name pointed at `127.0.0.1` does not match.
- A change (`POST`/`PATCH`/`DELETE`) must carry an `Origin` equal to the client's own address, so a site in the same browser cannot drive it.
- The client never reads the CLIs' credentials and never writes their records; approvals are the CLIs' own, forwarded to the page.

## Limits

Not included: multiple user accounts, a desktop shell, handing context between agents, automatic worktrees, Docker, remote SSH execution, and — as of this write — assistants, routines, side chats and terminals (upstream has them; this client does not yet). See [UPSTREAM.md](../UPSTREAM.md) for the gap list.

## One note for anyone who ports this to a new machine

`HttpListener` needs an http.sys URL reservation for the port it binds. On a fresh Windows install, run once, elevated:

```text
netsh http add urlacl url=http://*:17890/ user=%USERNAME%
```

The `install` command registers the login start but does not yet add this reservation itself.
