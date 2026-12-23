<div align="center">

# Agent Workbench for Windows

**中文** · **English**（两种语言都在本文件中）

<p align="center">
  <a href="https://github.com/wanvfx/agent-workbench-windows/actions/workflows/ci.yml"><img src="https://github.com/wanvfx/agent-workbench-windows/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License: MIT"></a>
  <a href="https://github.com/winkidney/agent-workbench"><img src="https://img.shields.io/badge/upstream-Agent%20Workbench-6f42c1?logo=github" alt="Upstream: Agent Workbench"></a>
  <a href="https://www.koolcenter.com/" alt="酷友社"><img src="https://img.shields.io/badge/koolcenter-.com-ff4d23?logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPD94bWwgdmVyc2lvbj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4KPHN2ZyBpZD0ibG9nbyIgeG1sbnM9Imh0dHA6Ly93d3cudzMub3JnLzIwMDAvc3ZnIiB2aWV3Qm94PSIwIDAgNTAwLjQ3IDQ5OS41MyI%2BCiAgPGRlZnM%2BCiAgICA8c3R5bGU%2BCiAgICAgIC5jbHMtMSB7IGZpbGw6ICNmZTUxMjg7IH0KICAgICAgLmNscy0yIHsgZmlsbDogI2ZmZjsgfQogICAgICAuY2xzLTMgeyBmaWxsOiAjZmVkNTQ0OyB9CiAgICAgIC5jbHMtNCB7IGZpbGw6ICM1ZmYwZmU7IH0KICAgICAgLmNscy01IHsgZmlsbDogIzY0NWRmZTsgfQogICAgPC9zdHlsZT4KICA8L2RlZnM%2BCiAgPGc%2BCiAgICA8cGF0aCBjbGFzcz0iY2xzLTIiIGQ9Ik0yNTAuMjMsNDkyLjAzYy02NC43NSwwLTEyNS42NC0yNS4xNC0xNzEuNDctNzAuNzlDMzIuOTIsMzc1LjU4LDcuNjIsMzE0Ljg0LDcuNSwyNTAuMjFjLS4xMi02NC43MSwyNS4wMi0xMjUuNTksNzAuNzgtMTcxLjQzQzEyNC4wNCwzMi45MywxODQuOTUsNy42MiwyNDkuNzksNy41aC40NmM2NC43NSwwLDEyNS42NCwyNS4xNCwxNzEuNDcsNzAuNzksNDUuODMsNDUuNjUsNzEuMTMsMTA2LjM5LDcxLjI1LDE3MS4wMi4xMiw2NC43MS0yNS4wMiwxMjUuNTktNzAuNzgsMTcxLjQzLTQ1Ljc2LDQ1Ljg0LTEwNi42OCw3MS4xNi0xNzEuNTIsNzEuMjhoLS40NloiLz4KICAgIDxwYXRoIGNsYXNzPSJjbHMtMiIgZD0iTTI1MC4yNiwxNWMzMS43MiwwLDYyLjQ4LDYuMTksOTEuNDQsMTguNCwyNy45OCwxMS44LDUzLjEyLDI4LjY5LDc0LjcyLDUwLjIxLDIxLjYsMjEuNTIsMzguNTcsNDYuNTgsNTAuNDQsNzQuNDgsMTIuMjgsMjguODgsMTguNTQsNTkuNTgsMTguNiw5MS4yNC4wNiwzMS43LTYuMSw2Mi40NS0xOC4zMSw5MS40LTExLjc5LDI3Ljk3LTI4LjcxLDUzLjExLTUwLjI4LDc0LjcyLTIxLjU3LDIxLjYxLTQ2LjcsMzguNTgtNzQuNjksNTAuNDYtMjguOTcsMTIuMjktNTkuNzcsMTguNTYtOTEuNTQsMTguNjFoLS40NGMtMzEuNzIsMC02Mi40OS02LjE5LTkxLjQ1LTE4LjQtMjcuOTgtMTEuOC01My4xMy0yOC42OS03NC43My01MC4yMS0yMS42LTIxLjUyLTM4LjU3LTQ2LjU4LTUwLjQ0LTc0LjQ4LTEyLjI5LTI4Ljg4LTE4LjU0LTU5LjU4LTE4LjYtOTEuMjQtLjA2LTMxLjcsNi4xLTYyLjQ1LDE4LjMxLTkxLjQsMTEuNzktMjcuOTcsMjguNzEtNTMuMTEsNTAuMjgtNzQuNzIsMjEuNTctMjEuNjEsNDYuNy0zOC41OCw3NC42OS01MC40NiwyOC45Ny0xMi4yOSw1OS43Ny0xOC41Niw5MS41NC0xOC42MWguNDVzMCwwLDAsMGgwWk0yNTAuMjUsMGMtLjE1LDAtLjMyLDAtLjQ3LDBDMTExLjU4LjI1LS4yNSwxMTIuMjgsMCwyNTAuMjJjLjI1LDEzNy43OSwxMTIuMjMsMjQ5LjMsMjUwLjIyLDI0OS4zLjE1LDAsLjMyLDAsLjQ3LDAsMTM4LjItLjI1LDI1MC4wMy0xMTIuMjgsMjQ5Ljc4LTI1MC4yMkM1MDAuMjIsMTExLjUxLDM4OC4yNCwwLDI1MC4yNSwwaDBaIi8%2BCiAgPC9nPgogIDxwYXRoIGlkPSJoIiBjbGFzcz0iY2xzLTMiIGQ9Ik0xMzEuOTQsNDMxLjk1Yy02MS44Ni0zOS4wNy05OC45LTEwNy44NC05OS41My0xODAuMTYtLjY0LTczLjUzLDM1LjkyLTE0My40Niw5OS42OS0xODQuNjVsLS4xNSwzNjQuODFaIi8%2BCiAgPHBhdGggaWQ9ImxsIiBjbGFzcz0iY2xzLTUiIGQ9Ik00MzIuNDYsMzcwLjE4bC0xMTUuODMtMTE0LjE3LDExOS4zOC0xMTkuMjVjNDMuNyw3MC4zNCw0NC44MywxNTYuNjUtMy41NSwyMzMuNDJaIi8%2BCiAgPHBhdGggaWQ9ImwiIGNsYXNzPSJjbHMtNCIgZD0iTTM4NSw0MjEuMjhjLTUyLjc0LDQwLjY0LTExOC45Myw1NC45My0xODMuMyw0MC41bC0uMDYtMTcyLjIzLDUxLjY0LjI3LDEzMS43MiwxMzEuNDdaIi8%2BCiAgPHBhdGggaWQ9ImgtMiIgZGF0YS1uYW1lPSJoIiBjbGFzcz0iY2xzLTEiIGQ9Ik0yNTUuMiwyMTkuNzZsLTUzLjUyLjgtLjAzLTE4Mi44N2M2Ni43MS0xNC43OCwxMzUuNTYuODUsMTg5Ljc4LDQ1Ljg1bC0xMzYuMjQsMTM2LjIyWiIvPgo8L3N2Zz4%3D" alt="酷友社"></a>
</p>

</div>

---

## 致敬上游 · A tribute to upstream

> **中文** — 第一次遇见 [Agent Workbench](https://github.com/winkidney/agent-workbench)，就被它的设计打动：一个本地优先的单二进制工作台，把 Claude Code、Codex、Antigravity 三个官方 CLI 收进同一个界面，登录、配置、会话记录原样保留，不重造轮子，只把体验做到极致。见猎心喜，于是特意为 Windows 制作了这个原生客户端：WPF + WebView2 窗口，C# 后端讲同样的三套协议。向作者 winkidney 和上游项目致敬。
>
> **English** — The first time I saw [Agent Workbench](https://github.com/winkidney/agent-workbench) I was genuinely delighted: a local-first, single-binary workbench that brings Claude Code, Codex and Antigravity under one roof, keeping every login, setting and native session record intact — no reinvention, just a great experience. That delight is why this Windows client exists: a native WPF + WebView2 window with a C# backend speaking the same three protocols. Hats off to winkidney and the upstream project.

## 中文

### 这是什么

上游项目是一个 Go 二进制，提供 React 页面，并通过各 CLI 自己的协议驱动你已有的 CLI。本仓库把这一想法带到 Windows：WPF 外壳 + WebView2，C# 后端讲同样的三套协议，窗口就是整个产品。

**它不是 Go 二进制的包装。** 这里不启动 `agent-workbench.exe`，也不要求安装它。客户端读取 CLI 自己的记录（`~/.claude`、`~/.codex`、`~/.gemini`），从不写入，并自己驱动 `claude`、`codex` 和 `agy`。

| | 上游（Go） | 本客户端（C#） |
| --- | --- | --- |
| 界面 | 浏览器访问 `agent.localhost:17880` | WPF 窗口 + WebView2，同一套页面 |
| 后端 | 单个 Go 二进制，跨平台 | 单个 .NET 二进制，Windows 11 |
| 存储 | 数据目录下的 SQLite | `%LOCALAPPDATA%\AgentWorkbench` 下的 SQLite |
| 进程 | systemd unit、作业对象、进程组 | 作业对象，每个引擎一个 |
| 助手、例行任务、侧边对话、终端 | 已提供 | **尚未提供**：见[差距清单](UPSTREAM.md) |

### 安装

Windows 11，x64 或 arm64。[WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/) 已随 Windows 11 提供，无需额外安装。

1. 从 [Releases](https://github.com/wanvfx/agent-workbench-windows/releases) 下载 `AgentWorkbench_<version>_windows_x64.zip`，解压到任意目录。
2. 运行 `AgentWorkbench.exe`，窗口打开在 `http://localhost:17890`。

客户端需要至少一个已安装并登录的 CLI：[Claude Code](https://docs.anthropic.com/en/)、[Codex](https://github.com/openai/codex) 或 Antigravity（`agy`）。`AgentWorkbench.exe doctor` 会告诉你找到了哪些。

从源码构建：`dotnet build src/AgentWorkbench/AgentWorkbench.csproj`，然后 `dotnet run --project src/AgentWorkbench -- start`。

### 命令

```text
AgentWorkbench              启动客户端：API 与窗口
AgentWorkbench serve        仅运行 API，前台模式
AgentWorkbench status       运行位置、数据目录、登录启动状态
AgentWorkbench doctor       检查 CLI、WebView2 和平台
AgentWorkbench version      打印版本
AgentWorkbench install      设为登录启动，并立即启动
AgentWorkbench uninstall    移除登录启动（--purge 同时删除数据）
```

参数：`--data-dir PATH`（私有状态目录；第二个客户端需要自己的目录）、`--listen HOST:PORT`（默认 `127.0.0.1:17890`）、`--port PORT`。

### 如何跟进上游

本客户端跟随上游仓库，并在 [UPSTREAM.md](UPSTREAM.md) 中注明：一个固定的提交，以及每个 C# 文件对应的 Go 文件。三条自动化流程保持它同步；自动化流程的说明见仓库的 workflow 注释。

- **每次推送**都在 `windows-latest` 上构建并测试客户端。
- **每六小时**向上游询问最新的提交和标签；有变化时更新固定点、发起拉取请求，由 CI 决定能否合并。
- **每次发布**都基于固定版本构建，附校验和，并发布在这里。

跟进上游不是自动合并：新的上游提交是一个**需要审阅的信号**，拉取请求会带上具体改动。

> **先读 [REPOSITORY.md](REPOSITORY.md)。** 它写清了两件事：本仓库（Windows 客户端，产品）与上游 Go 项目（只读参考）是**两个独立仓库**，不共享历史、不能互相推送；以及各自的构建顺序、发布方式和功能差异。在动手改代码或发布之前看一遍，避免把改动推到上游仓库。

### 安全

窗口驱动的是能以你的身份读写文件、执行命令的代理，因此访问这个窗口就等于访问你的 shell。

- API 只监听回环地址，并且只响应 Host 为 `agent.localhost` 或 `127.0.0.1` 的请求；其他站点的页面读不到它，指向 `127.0.0.1` 的其他域名也不会匹配。
- 修改类请求要求 `Origin` 等于客户端自己的地址，同一浏览器里的其他站点无法驱动客户端。
- 客户端从不读取 CLI 的凭据，也从不写入它们的记录；审批由 CLI 自己完成，再转发给页面。

### 贡献

`CONTRIBUTING.md` 里有目录结构、命令和代码风格。两条规则最重要：注释解释*为什么*，每个事实只住在一个文档里。

### 许可

[MIT](LICENSE)。上游同样是 MIT；页面是它的分支，本仓库的历史记录了具体提交。

兼容 Claude Code 2.1.3xx、codex-cli 0.17x 和 Antigravity CLI 1.5.x；`AgentWorkbench doctor` 会打印它找到的版本。

---

## English

### What it is

The upstream project is a Go binary that serves a React page and drives the CLIs you already have over their own protocols. This repository is a client for that idea on Windows: a WPF shell with WebView2, and a C# backend that speaks the same three protocols, so the window is the whole product.

**It is not a wrapper around the Go binary.** Nothing here starts `agent-workbench.exe`, and nothing requires it installed. The client reads the CLIs' own records (`~/.claude`, `~/.codex`, `~/.gemini`), never writes them, and drives `claude`, `codex` and `agy` itself.

| | Upstream (Go) | This client (C#) |
| --- | --- | --- |
| Interface | browser at `agent.localhost:17880` | WPF window with WebView2, same page |
| Backend | one Go binary, cross-platform | one .NET binary, Windows 11 |
| Storage | SQLite in the data directory | SQLite in `%LOCALAPPDATA%\AgentWorkbench` |
| Processes | systemd units, job objects, process groups | job objects, one per engine |
| Assistants, routines, side chats, terminals | shipped | **not yet**: see [the gap list](UPSTREAM.md) |

### Install

Windows 11, x64 or arm64. The [WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/) is part of Windows 11; nothing else is needed.

1. Download `AgentWorkbench_<version>_windows_x64.zip` from [Releases](https://github.com/wanvfx/agent-workbench-windows/releases) and unpack it anywhere.
2. Run `AgentWorkbench.exe`. The window opens on `http://localhost:17890`.

The client needs at least one of the CLIs, installed and logged in: [Claude Code](https://docs.anthropic.com/en/), [Codex](https://github.com/openai/codex), or Antigravity (`agy`). `AgentWorkbench.exe doctor` says which it finds.

From source: `dotnet build src/AgentWorkbench/AgentWorkbench.csproj`, then `dotnet run --project src/AgentWorkbench -- start`.

### Commands

```text
AgentWorkbench              start the client: the API and the window
AgentWorkbench serve        run the API alone, in the foreground
AgentWorkbench status       where it runs, its data directory, the login start
AgentWorkbench doctor       check the CLIs, WebView2 and the platform
AgentWorkbench version      print the version
AgentWorkbench install      start at login, and now
AgentWorkbench uninstall    remove the login start (--purge also deletes data)
```

Flags: `--data-dir PATH` (private state; a second client needs its own), `--listen HOST:PORT` (default `127.0.0.1:17890`), `--port PORT`.

### How it stays current

This client follows the upstream repository, and says so in [UPSTREAM.md](UPSTREAM.md): a pinned commit, and the Go files each C# file stands for. Three automations keep it honest; the workflows carry the details.

- **Every push** builds and tests the client on `windows-latest`.
- **Every six hours** a job asks upstream for its head commit and newest tag. When they moved, it bumps the pin, opens a pull request, and CI decides whether it can merge.
- **Every release** is built from the pinned version, with checksums, and published here.

Following upstream is not automatic merging: a new upstream commit is a *signal to review*, and the pull request carries what changed.

> **Read [REPOSITORY.md](REPOSITORY.md) first.** It states that this repository (the Windows client, the product) and the upstream Go project (read-only reference) are **two separate repositories** — no shared history, no cross-pushing — and records each one's build order, release path and feature gaps. Check it before changing code or publishing, so a change never lands in the upstream repository.

### Security

The window drives agents that read and write files as you, so access to it is access to your shell.

- The API listens on loopback and answers only a request whose host is `agent.localhost` or `127.0.0.1`; a page on another site cannot read it, and a name pointed at `127.0.0.1` does not match.
- Changes require an `Origin` equal to the client's own address, so a site in the same browser cannot drive the client.
- The client never reads the CLIs' credentials and never writes their records; approvals are the CLIs' own, forwarded to the page.

### Contributing

`CONTRIBUTING.md` has the layout, the commands and the style. Two rules matter most: comments explain *why*, and each fact lives in one document.

### License

[MIT](LICENSE). Upstream is MIT too; the page is a fork of it, and this repository's history says which commit.

Works with Claude Code 2.1.3xx, codex-cli 0.17x and Antigravity CLI 1.5.x; `AgentWorkbench doctor` prints what it found.
