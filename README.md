# Agent Workbench for Windows

A Windows 11 client for [Agent Workbench](https://github.com/winkidney/agent-workbench): the same local-first workbench for Claude Code, Codex and Antigravity, in a window instead of a browser tab.

[![CI](https://github.com/wanvfx/agent-workbench-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/wanvfx/agent-workbench-windows/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

## What it is

The upstream project is a Go binary that serves a React page and drives the CLIs you already have over their own protocols. This repository is a client for that idea on Windows: a WPF shell with WebView2, and a C# backend that speaks the same three protocols, so the window is the whole product.

**It is not a wrapper around the Go binary.** Nothing here starts `agent-workbench.exe`, and nothing requires it installed. The client reads the CLIs' own records (`~/.claude`, `~/.codex`, `~/.gemini`), never writes them, and drives `claude`, `codex` and `agy` itself.

| | Upstream (Go) | This client (C#) |
| --- | --- | --- |
| Interface | browser at `agent.localhost:17880` | WPF window with WebView2, same page |
| Backend | one Go binary, cross-platform | one .NET binary, Windows 11 |
| Storage | SQLite in the data directory | SQLite in `%LOCALAPPDATA%\AgentWorkbench` |
| Processes | systemd units, job objects, process groups | job objects, one per engine |
| Assistants, routines, side chats, terminals | shipped | **not yet**: see [the gap list](UPSTREAM.md) |

## Install

Windows 11, x64 or arm64. The [WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/) is part of Windows 11; nothing else is needed.

1. Download `AgentWorkbench_<version>_windows_x64.zip` from [Releases](https://github.com/wanvfx/agent-workbench-windows/releases) and unpack it anywhere.
2. Run `AgentWorkbench.exe`. The window opens on `agent.localhost:17880`.

The client needs at least one of the CLIs, installed and logged in: [Claude Code](https://docs.anthropic.com/en/docs/claude-code), [Codex](https://github.com/openai/codex), or Antigravity (`agy`). `AgentWorkbench.exe doctor` says which it finds.

From source: `dotnet build src/AgentWorkbench/AgentWorkbench.csproj`, then `dotnet run --project src/AgentWorkbench -- start`.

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

Flags: `--data-dir PATH` (private state; a second client needs its own), `--listen HOST:PORT` (default `127.0.0.1:17880`), `--port PORT`.

## How it stays current

This client follows the upstream repository, and says so in [UPSTREAM.md](UPSTREAM.md): a pinned commit, and the Go files each C# file stands for. Three automations keep it honest; [docs/automation.md](docs/automation.md) describes all four pipelines.

- **Every push** builds and tests the client on `windows-latest`.
- **Every six hours** a job asks upstream for its head commit and newest tag. When they moved, it bumps the pin, opens a pull request, and CI decides whether it can merge.
- **Every release** is built from the pinned version, with checksums, and published here.

Following upstream is not automatic merging: a new upstream commit is a *signal to review*, and the pull request carries what changed. See [docs/automation.md](docs/automation.md#why-a-pull-request).

## Security

The window drives agents that read and write files as you, so access to it is access to your shell.

- The API listens on loopback and answers only a request whose host is `agent.localhost` or `127.0.0.1`; a page on another site cannot read it, and a name pointed at `127.0.0.1` does not match.
- Changes require an `Origin` equal to the client's own address, so a site in the same browser cannot drive the client.
- The client never reads the CLIs' credentials and never writes their records; approvals are the CLIs' own, forwarded to the page.

## Contributing

`CONTRIBUTING.md` has the layout, the commands and the style. Two rules matter most: comments explain *why*, and each fact lives in one document.

## License

[MIT](LICENSE). Upstream is MIT too; the page is a fork of it, and this repository's history says which commit.

Works with Claude Code 2.1.3xx, codex-cli 0.17x and Antigravity CLI 1.5.x; `AgentWorkbench doctor` prints what it found.
