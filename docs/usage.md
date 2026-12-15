# Usage

Run `AgentWorkbench.exe` and a window opens on `http://localhost:17890`. It is the same workbench upstream ships in a browser, in a window, and it drives the Claude Code, Codex and Antigravity CLIs you already have.

## First run

1. Install at least one CLI and log it in: [Claude Code](https://docs.anthropic.com/en/docs/claude-code), [Codex](https://github.com/openai/codex), or Antigravity (`agy`).
2. Run `AgentWorkbench.exe doctor` — it prints which CLIs it finds, their versions, and whether WebView2 is present.
3. If `doctor` says the port cannot bind, reserve it once, elevated:
   ```text
   netsh http add urlacl url=http://*:17890/ user=%USERNAME%
   ```

## The window

- The left sidebar is every session the CLIs have, grouped by project. A session another client is running is read-only.
- **+** starts a new session: pick a folder and an agent, type the first message.
- During a turn, Enter steers a message into it and Esc interrupts.
- `AgentWorkbench.exe install` starts the client at login.

## Commands

```text
AgentWorkbench              start the client: the API and the window
AgentWorkbench serve        run the API alone, in the foreground
AgentWorkbench status       where it runs, its data directory, the login start
AgentWorkbench doctor       check the CLIs, WebView2 and the platform
AgentWorkbench version      print the version
AgentWorkbench install      start at login, and now
AgentWorkbench uninstall    remove the login start (--purge also deletes data)
```

Flags: `--data-dir PATH`, `--listen HOST:PORT` (default `127.0.0.1:17890`), `--port PORT`.

## Data

Everything the client writes is under `%LOCALAPPDATA%\AgentWorkbench`:

- `workbench.db` — the session index, settings and a seven-day event buffer.
- `uploads/` — images added to messages.
- `webview2/` — the WebView2 runtime's cache and cookies.
- `logs/` — one file a day.

The CLIs' own records (`~/.claude`, `~/.codex`, `~/.gemini`) are read and never written. Deleting the data directory loses settings and a week of events, not a conversation.

## What is not here yet

Upstream has assistants, routines, side chats and terminals; this client does not yet. See [UPSTREAM.md](../UPSTREAM.md) for the exact gap list and which upstream file each piece would come from.

## Updates

The client follows upstream on a schedule; when a new upstream version lands, a pull request proposes the pin move, and CI decides whether the client builds against it. To update the client itself, download the newest `AgentWorkbench_*.zip` from [Releases](https://github.com/wanvfx/agent-workbench-windows/releases), stop the running client, and replace the exe — the data directory carries over.
