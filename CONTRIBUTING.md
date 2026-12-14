# Contributing

Bug reports, fixes and focused improvements are welcome; for a larger change, open an issue first so we can agree on the approach.

## Setup

Windows 11, the .NET 11 SDK, Node.js 22+ and at least one of the CLIs logged in if you want real sessions.

```powershell
cd web; npm ci; npm run build; cd ..
dotnet build src\AgentWorkbench\AgentWorkbench.csproj
dotnet run --project src\AgentWorkbench -- doctor
```

Layout:

- `src/AgentWorkbench`: the client. The window (`MainWindow.cs`), the HTTP API (`Server.cs`), the engines (`Manager*.cs`, `Protocols.cs`, `DirectProcess.cs`), the native records (`Native.cs`), the store (`Store.cs`), and `Program.cs` for the command line.
- `web/`: the page, a fork of upstream's React app, built to `web/dist` and served from there. `npm run dev` proxies to a running client at `agent.localhost:17880`.
- `assistants/`: definition files for the workbench's assistants, and this repository's own assistant.
- `scripts/`: what the automations run (`check_upstream.py`, `bump.py`).
- `docs/`: `architecture.md` (how it is built), `automation.md` (the four pipelines), `usage.md` (what the window does).

## Running a development client

```powershell
dotnet run --project src\AgentWorkbench -- serve --data-dir $env:TEMP\aw-dev --listen 127.0.0.1:17890
```

It reads the same `~/.claude` and `~/.codex` records as your everyday sessions, so test in a scratch folder. The page is embedded at build time: after changing `web/`, run `npm run build` (or `npm run dev` against the running client) and reload the window.

## Tests

```powershell
cd web; npm test; npm run typecheck; cd ..
dotnet test                     # when tests/ has a project
python scripts/check_upstream.py
```

- The page's tests are Vitest and cover pure logic: the transcript reducer, the sidebar model, the connection's backoff, the diff. Components are rendered with `renderToStaticMarkup`, never mounted.
- C# tests live in `tests/` and cover what has a shape worth pinning: the protocol records, path resolution, the schedule calculator.

## Style

- **C#**: `dotnet format`; warnings are errors; nullable on. Comments explain *why*, in plain English, and point at the document that owns a fact: `(docs/architecture.md#engines)`, `(Server.cs)`.
- **TypeScript/React**: Prettier (`npm run format`); components in PascalCase, pure logic in a `.ts` beside them with a test of the same name.
- **One fact, one document.** `docs/architecture.md` owns how the client is built; `UPSTREAM.md` owns what upstream gave us and where each piece went; this file owns how to work here. Another document links rather than repeats.
- **No ADRs, no design documents**: the plan and the reasons go in the pull request, and git keeps the history.
- **Commits**: short imperative subjects in Conventional Commits style (`feat: …`, `fix: …`, `docs: …`), with a body when the reason isn't obvious.

## Following upstream

The client is a rewrite of https://github.com/winkidney/agent-workbench, and [UPSTREAM.md](UPSTREAM.md) says which commit it follows and which Go file each C# file stands for. When upstream changes:

1. `python scripts/check_upstream.py` says whether it moved.
2. Read the upstream diff in `docs/architecture.md` and the files the table names.
3. Change the C# or the page; `python scripts/bump.py --pin <sha> --tag <tag> --version <version>` moves the pin and the version.
4. One pull request per upstream change: the pin, the code and the document that changed description.

Never edit files under `~/.claude`, `~/.codex` or `~/.gemini`, and never copy a credential out of them into this repository.
