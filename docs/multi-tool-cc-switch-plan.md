# 多 AI 工具接管方案（借鉴 CC Switch）

> 状态：**M1–M6 已实现并验证**（见文末「实现记录」）
> 调研时间：2026-12-16
> 涉及仓库：`wanvfx/agent-workbench-windows`（C# 客户端）、上游 `winkidney/agent-workbench`（Go 版）
> 参考项目：`farion1231/cc-switch`（https://github.com/farion1231/cc-switch）

---

## 1. 背景与目标

当前客户端只支持 Claude Code、Codex、Antigravity 三个 CLI，且主界面是三者并排选择。目标：

1. 从固定三个工具扩展为**可接管多个本地已安装的 AI 工具**；
2. 启动时**检测安装状态**，已安装的工具才显示；
3. 主界面由"三个并排按钮"改为**单个下拉选择器**，点开列出本机已安装工具；
4. **接管各工具配置**，允许自由选择对应工具的 AI 模型；
5. 配置数据参考 **CC Switch** 的存储方式。

---

## 2. 结论摘要

| 能力 | 可行性 | 工作量 |
|---|---|---|
| 检测本机安装了哪些 AI 工具、只显示已安装的 | 可行 | 低 |
| 主界面改成单个下拉选择器 | 可行 | 中 |
| 读 CC Switch 配置、接管工具配置、切换 provider/模型 | 可行 | 中 |
| 像现在这样驱动所有工具"对话" | 只能逐工具适配协议 | 高 |

**核心判断：CC Switch 是"配置管理"工具，不是"对话驱动"工具。** 它一键切换 API 提供商（base URL、key、model），管理 MCP/Skills/Prompts，但不负责驱动会话。Agent Workbench 的价值在于驱动 CLI 对话（stream-json / JSON-RPC / ACP），这两件事需要分别实现：

- **配置接管**：所有工具都是文件（JSON/TOML/YAML/env），可统一读写，可行；
- **会话驱动**：每个工具协议不同，目前只有 Claude、Codex、Antigravity 三套适配器，新工具必须逐个实现。

---

## 3. 现状调查

### 3.1 后端 C# 硬编码点

| 文件 | 硬编码内容 |
|---|---|
| `Protocols.cs` | `IAgentClient` 接口 + 三个实现（ClaudeProtocol / CodexProtocol / AgyProtocol）；`Protocols.For(agent)` 按名字 switch |
| `Agents.cs` | 工具列表 `new[]{"claude","codex","agy"}`（两处）；`AgentRun.Args`、`Agents.One`、`RunFor` 按名字 switch；home 环境变量映射 `CLAUDE_CONFIG_DIR` / `CODEX_HOME` / `AGY_HOME` |
| `ManagerSessions.cs` | `switch (s.Agent)` 处理初始化（codex / agy / claude） |
| `ManagerTurns.cs` | 多处 `switch (agent)`：中断、发送、审批（cancel 时对 codex 发 `turn/interrupt`，对 agy 发 `session/cancel`） |
| `ManagerReceive.cs` | `switch (r.Session.Agent)` 分发消息解析 |
| `Native.cs` | 三种原生记录读取器：Claude JSONL（`~/.claude`）、Codex SQLite（`~/.codex`）、agy（`~/.gemini`）；`agent switch` 选择读取器 |
| `About.cs` | `new[]{"claude","codex","agy"}` 列表 |
| `Program.cs` | 同样的三个名字循环（doctor 检查） |

### 3.2 前端 TS/TSX 硬编码点

| 文件 | 硬编码内容 |
|---|---|
| `web/src/lib/agents.ts` | `AgentId = "claude" \| "codex" \| "agy"` 联合类型；`AGENT_IDS` 数组；`setupOf` / `sameSetup` 按该数组遍历 |
| `AgentControls.tsx` | 模型/模式/权限选择器，按 agent 显示不同选项 |
| `newsession/NewSession.tsx` | 三个 agent 的并排按钮（`AGENT_IDS.map`）；`agentName` 按名字取 |
| `sidebar/Sidebar.tsx`、`approval/ApprovalCard.tsx`、`attention.ts`、`components/AgentIcon.tsx`、`components/assistantIcons.ts`、`routines/when.ts`、`settings/AgentsTab.tsx` 等 | 多处按三个名字分支 |
| `transcript/claude.ts`、`codex.ts`、`agy.ts` | 三个工具各自的事件解析；`transcript/model.ts` 汇总 |

合计：C# 9 个文件、前端 20+ 个文件含工具名字面量。

### 3.3 当前模型列表来源

- 后端 `GET /api/agents/{id}/capabilities` 目前返回空列表（`models` / `modes` / `skills` / `commands` 都是空数组），前端模型选择器没有可选模型；
- 因此"自由选择模型"需要新的数据源（见 §5.2）。

---

## 4. CC Switch 调研

### 4.1 定位

CC Switch 是 Tauri 2 桌面应用，支持 19 种工具（Claude Code、Claude Desktop、Codex、Gemini CLI、Grok Build、OpenCode、OpenClaw、Hermes Agent、Pi、MiniMax Code、Kimi Code、DeepSeek、Antigravity、Oh My Pi、GitHub Copilot CLI、WorkBuddy、CodeBuddy CLI、ZCode、Qoder CLI）。功能：

- 一键切换 API provider（只改关键字段：endpoint、key、model，插件/hooks/MCP/用户设置保留）；
- 管理 MCP、Skills、Prompts；
- 本地路由 / 聚合 / 故障转移；
- 用量统计、账户登录。

### 4.2 存储结构（本机实测）

路径：`%USERPROFILE%\.cc-switch\cc-switch.db`（SQLite，本机约 90 MB，WAL 模式）。

主要表：

- `providers`：`id, app_type, name, settings_config(JSON), website_url, category, created_at, sort_index, notes, icon, icon_color, meta, is_current, in_failover_queue, cost_multiplier, limit_daily_usd, limit_monthly_usd, provider_type`
- `provider_endpoints`、`mcp_servers`、`prompts`、`skills`、`skill_repos`、`provider_health`、`proxy_request_logs`、`model_pricing`、`stream_check_logs`、`proxy_live_backup`、`session_log_sync`、`usage_daily_rollups`、`profiles`、`proxy_config`

本机 `providers.app_type` 分布：`claude`(6)、`claude-desktop`(15)、`codex`(5)、`copilot`(2)、`dsh`(11)、`gemini`(1)、`grokbuild`(1)、`openclaw`(6)、`workbuddy`(1)、`zcode`(1)。

### 4.3 settings_config 各工具形状（脱敏示例）

- **claude**：`{"env":{"ANTHROPIC_BASE_URL":...,"ANTHROPIC_AUTH_TOKEN":...,"ANTHROPIC_MODEL":...,"ANTHROPIC_DEFAULT_SONNET_MODEL":...}}`
- **codex**：`{"auth":{"OPENAI_API_KEY":...},"config":"<TOML 字符串，含 model=、[model_providers.*]>"}`
- **gemini**：`{"env":{},"config":{}}`
- **dsh**：`{"models":{...},"baseURL":...,"options":{"apiKey":...},"api":"openai-completions"}`
- **zcode**：`{"name":...,"kind":"anthropic","options":{"baseURL":...,"apiKey":...},"models":{...}}`

结论：每个工具的 `settings_config` 形状不同；读取可行，写入需按工具分别映射。

---

## 5. 分层方案

### 5.1 阶段 A：工具注册表 + 安装检测 + 下拉选择

**后端**

1. 新增工具注册表（静态数据 + 可选扩展），每项包含：

   ```text
   id            工具标识（如 claude、codex、agy、gemini、opencode、kimi ...）
   name          显示名
   binary        可执行名（claude / codex / agy / gemini / opencode / kimi ...）
   args          启动参数（按协议不同）
   homeEnv       home 环境变量（如 CLAUDE_CONFIG_DIR、CODEX_HOME）
   defaultHome   默认 home 目录
   protocol      协议适配器（可为空 → 仅配置管理）
   nativeReader  原生记录读取器（可为空 → 无历史记录）
   ```

2. `Agents.View()` 改为遍历注册表，逐个检测：`Proc.LookPath(binary)` 找到即"已安装"；同时读取 CC Switch 的 `providers.app_type` 作为线索（可选）。
3. `/api/agents/setup` 返回动态工具列表；`/api/agents/{id}/check` 支持新工具。
4. `Protocols.For`、`Agents.RunFor`、`Agents.One` 等从 switch 改为查表。
5. `ManagerSessions` / `ManagerTurns` / `ManagerReceive` 的 `switch(agent)` 改为走协议适配器接口（新增方法如 `Initialize` / `Interrupt` / `Cancel`），无适配器的工具不可启动会话。

**前端**

1. `AgentId` 从联合类型改为 `string`，`AGENT_IDS` 改为运行时从 `/api/agents/setup` 获取；
2. `NewSession` 的"三个并排按钮"改为**单个下拉选择器**：
   - 触发器显示：当前工具图标 + 名称 + 下拉箭头；
   - 展开列表：已安装工具（可选中）；未安装工具不显示或置灰；
   - 每项显示：图标、名称、版本、是否可用；
3. `AgentControls`、`Sidebar`、`approval`、`transcript` 等处按 agent 的分支改为按注册表数据驱动（或保留按 id 的适配器查找）。

**验收**：本机 14 个已装 CLI 中，至少 Claude、Codex、Antigravity 仍可正常对话；其他工具显示在列表里，状态正确。

### 5.2 阶段 B：配置接管 + 模型选择

**数据来源**

- 读取 CC Switch 的 SQLite（只读，`mode=ro`）：
  - `SELECT app_type, name, settings_config, is_current FROM providers WHERE app_type = ?`
  - 提取 base URL、key、模型（按工具解析 `settings_config`）。
- 也可直接读各工具自己的配置文件（Claude `~/.claude/settings.json`、Codex `~/.codex/config.toml` 等）。

**模型列表**

- Claude：`ANTHROPIC_MODEL`、`ANTHROPIC_DEFAULT_SONNET_MODEL`、`ANTHROPIC_DEFAULT_OPUS_MODEL` 等；
- Codex：`config` TOML 中的 `model =`；
- DSH/ZCode：`models` 映射的 key；
- 统一为 `{ id, name, provider }` 列表给前端，供 `AgentControls` 的模型下拉使用。

**写入配置（"接管"）**

- 只改关键字段（base URL、key、model），保留其他字段；
- 写入前备份原文件；
- 检测 CC Switch 是否正在运行/写入，避免同时修改冲突；
- 界面提示"该配置由 CC Switch 管理/本客户端管理"。

**验收**：切换 provider/模型后，对应工具配置文件变化且可回滚；Claude/Codex/Antigravity 的模型下拉出现来自配置的选项。

### 5.3 阶段 C：会话驱动（逐工具协议适配）

现有三套协议：

| 工具 | 协议 |
|---|---|
| Claude Code | `claude -p --input-format stream-json --output-format stream-json ...` |
| Codex | `codex app-server`（JSON-RPC） |
| Antigravity | `agy acp --disable-telemetry`（ACP） |

新增工具需要各自实现 `IAgentClient` 及启动/中断/审批/事件解析。候选（需实测确认）：

- **Gemini CLI**：headless/JSON 输出、是否支持 ACP；
- **OpenCode**：`opencode serve`（HTTP + SSE）；
- **Kimi CLI**：是否支持 ACP；
- 部分工具可能兼容 Claude Code 的 stream-json 参数（可复用 Claude 适配器）。

没有适配器的工具：界面上显示"已安装，可管理配置，暂不支持对话"，不假装可对话。

---

## 6. 落地顺序与里程碑

| 里程碑 | 内容 | 预计 |
|---|---|---|
| M1 | 后端工具注册表 + 动态 `/api/agents/setup` + 检测 | 1–2 天 |
| M2 | 前端下拉选择器 + 动态 AgentId | 1–2 天 |
| M3 | 读 CC Switch 配置（只读）+ 模型列表展示 | 1–2 天 |
| M4 | 写工具配置（备份/回滚）+ 模型选择生效 | 1–2 天 |
| M5 | 逐个新增协议适配器（Gemini/OpenCode/Kimi…） | 每个 2–5 天 |
| M6 | 无适配器工具的"仅配置管理"状态 + 全量回归 | 1 天 |

---

## 7. 风险与对策

| 风险 | 对策 |
|---|---|
| 把"配置切换"当成"能对话" | 界面明确区分"可对话"与"仅配置管理" |
| 写坏用户工具配置 | 只改关键字段、写前备份、支持回滚、检测 CC Switch 写入 |
| 与 CC Switch 同时写同一文件冲突 | 检测 CC Switch 进程/文件锁，提示用户 |
| 密钥明文（CC Switch SQLite 中） | 只读、本地、不回显完整密钥 |
| 新工具协议不稳定 | 每个工具单独适配并真机测试；失败时降级为仅配置管理 |
| Windows 下 CLI 为 `.cmd/.ps1` shim | 沿用现有 `Proc.LookPath` 包装逻辑 |

---

## 8. 待实测清单

1. 每个候选 CLI 的 headless / 协议能力：`gemini`、`opencode`、`kimi`、`copilot`、`codebuddy`、`grok`、`dsh`、`hermes`、`omp`、`mcode`、`pi`；
2. 各工具配置文件路径与格式（用于配置接管）；
3. CC Switch `settings_config` 到各工具配置的字段映射；
4. 本机已装工具清单（当前检测到 14 个：claude、codex、agy、gemini、opencode、kimi、copilot、codebuddy、grok、dsh、hermes、omp、mcode、pi）。

### 8.1 实测结论（2026-12-16 第一轮）

**安装检测可行**：扫描 PATH 实际检测到 12 个工具（claude、codex、agy、opencode、kimi、copilot、codebuddy、grok、omp、mcode、pi、openclaw）。`dsh`、`hermes`、`qoder`、`zcode` 未在 PATH（其中 dsh/hermes 之前用 Get-Command 曾检测到，本轮未命中，需再确认——可能是会话环境差异）。

**协议兼容性（关键结论）**：

| 工具 | `-p` | `serve` | `acp` | `stream-json` | `--output-format` | 实测 Claude stream-json 兼容 |
|---|---|---|---|---|---|---|
| gemini | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ 支持但被自身 settings.json 配置错误阻断 |
| kimi | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ 不支持 `--verbose`（可用精简参数） |
| grok | ✅ | ✅ | ❌ | ✅ | ✅ | ❌ 用 `--single --output-format`（另一种协议） |
| codebuddy | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ **完全兼容**（输出 Claude 原生 stream-json） |
| opencode | ✅ | ✅ | ✅ | ✅ | ✅ | 待实测 |
| omp | ✅ | ✅ | ✅ | ❌ | ❌ | 待实测 |
| hermes | ✅ | ✅ | ✅ | ❌ | ❌ | 待实测 |
| pi | ✅ | ✅ | ❌ | ❌ | ✅ | 待实测 |
| mcode | ✅ | ✅ | ✅ | ❌ | ❌ | 待实测 |
| copilot | ✅ | ✅ | ✅ | ❌ | ✅ | 待实测 |

**结论**：
- `codebuddy` 可直接复用 ClaudeProtocol（stream-json 原生兼容），M5 阶段成本最低；
- `kimi` 大概率兼容 Claude 协议（只是参数集合不同，需去掉 `--verbose` 等不支持的 flag）；
- `gemini` 协议兼容但配置读写需更谨慎；
- `grok` 是 `--single` + `--output-format` 的独立协议，需单独适配；
- 其余工具需逐个个实测 `serve`/`api` 端点格式。

---

## 9. 本机调研记录

- CC Switch 数据库：`%USERPROFILE%\.cc-switch\cc-switch.db`（SQLite，约 90 MB）
- `providers` 表 app_type：claude、claude-desktop、codex、copilot、dsh、gemini、grokbuild、openclaw、workbuddy、zcode
- 当前客户端：`F:\agent-workbench-windows`，端口 17890，三工具硬编码见 §3

---

## 10. 备注

- 本方案基于 2026-12-16 的代码与 CC Switch 本地数据调研；实施前需逐项实测；
- 上游 Go 版同样只有三种工具，如要上游也支持，需要两边同步改。

---

## 11. 实现记录（2026-12-16）

| 里程碑 | 提交 | 内容 |
|---|---|---|
| M1 | `91d21f8` | `Registry.All` 18 个工具；`Agents.View/One/RunFor`、`About`、`Program` doctor、`agents/setup` PUT 改为遍历注册表；`Agents.One` 返回 `name`；实测 `/api/agents/setup` 返回 18 个工具 |
| M1 perf | `124002d` | `Proc.Version` 按 binary size+time 缓存；首次 8.9s → 二次 0.057s |
| M2 | `4b19e04` | `AgentId` 改 `string`、`agentIds(view)`；`setupOf/sameSetup` 遍历全部工具；`NewSession` 三按钮改单个 `<select>`（只列已安装工具，名字来自后端 `name`）；实测 15 个已安装工具，切 CodeBuddy 后标题更新 |
| M3 | `f2bce93` | 新增 `CcSwitch.cs` 只读 `~/.cc-switch/cc-switch.db`，按 `app_type` 解析 `settings_config` 模型；`capabilities` 返回模型列表；实测 claude 6 个、codex 4 个模型 |
| M4 | `725c60e` | 新增 `AgentConfig.cs`：Claude 写 `~/.claude/settings.json` 的 `env.ANTHROPIC_MODEL`，Codex 改 `~/.codex/config.toml` 的 `model` 行，写前备份 `.bak-时间戳` + 原子写入；`POST /api/agents/{id}/model`；前端选模型时调用。实测写入成功、其他字段保留、生成备份（测试后已恢复原状） |
| M5 | `9ebe66f` | CodeBuddy CLI 复用 Claude 协议：专用参数集去掉它不支持的 `--permission-prompt-tool`；`ClaudeTakes.Run` 按 binary 探测 help。实测 codebuddy 会话可启动、发送、收到 assistant 消息与 turn 结束（当前账号未登录，返回 Authentication required，属账号问题） |
| M6 | `f82ca31` | `Protocols.Supports()` 标记 4 个可对话工具；`Agents.One` 返回 `conversation`；前端下拉对 `conversation=false` 禁用并提示「仅配置管理，暂不支持对话」；当前选中的不可对话工具自动回退。全量回归：前端 545 项 + C# 11 项测试通过 |

**当前可对话**：claude、codex、agy、codebuddy。**仅配置管理**：gemini、opencode、kimi、grok、copilot、mcode、omp、pi、hermes、dsh、openclaw（待后续协议适配）。

**已知限制**：
- CodeBuddy 会话未登录时返回 `Authentication required`，需要用户先在该 CLI 登录；
- 其他 11 个工具仅能检测、读配置（CC Switch 模型）、写模型（Claude/Codex），不能对话；
- 模型写入仅支持 Claude 与 Codex（其他工具的配置文件格式尚未适配）；
- 无原生记录读取器的工具（codebuddy 等）历史记录不显示。

---

## 12. 协议实测记录（2026-12-16）与 DSH 支持（提交 `df9ebbf`）

### 12.1 各工具非交互协议实测

| 工具 | 非交互入口 | 实测结果 |
|---|---|---|
| codebuddy | `codebuddy -p --input-format stream-json --output-format stream-json` | 兼容 Claude 协议；能启动/收消息；账号未登录返回 Authentication required |
| kimi | `kimi -p "<prompt>" --output-format stream-json` | 不支持 `--input-format`、`--verbose`；`-p` 模式输出 `{"role":"meta","type":"system.version",...}`；实测返回 `Prompt turn ended with reason: failed` |
| grok | `grok -p "<prompt>" --output-format streaming-json` | 输出 `{"type":"error","message":"Not signed in..."}`，未登录 |
| hermes | `hermes chat -q "<prompt>" -Q --max-turns 1` | 输出 `Hermes is not connected to any AI provider yet` |
| gemini | `gemini -p "<prompt>" --output-format stream-json` | 被自身 `~/.gemini/settings.json` 配置错误阻断（`mcpServers.obsidian-vault` 未识别键）+ 无 auth |
| opencode | `opencode run --format json "<prompt>"` | ✅ 正常回复 OK；输出 JSON 事件 `step_start` / `text` / `step_finish`（含 `sessionID`）；支持 `--session`/`-c` 续接 |
| omp | `omp -p "<prompt>" --mode=json` | ✅ 正常回复 OK；输出 JSON 事件 `session` / `agent_start` / `turn_start` / `message_start` / ...；支持 `-c`/`-r` |
| dsh | `node bin.js headless --json "<task>"` | ✅ 协议可用：输出 `session` / `status` / `thinking` / `text` / `tool_call` / `tool_result` / `final`；当前缺 `DEEPSEEK_API_KEY` |
| pi | — | help 提示 `No models available. Use /login` |
| mcode / copilot / openclaw | — | 有 `serve`/`acp`/`--print` 等入口，待逐个适配 |

### 12.2 DSH（DeepSeek Harness）支持

- **发现**：`DSH_INSTALL_DIR` 环境变量 → 注册表 `DeepSeek Harness` 的 `InstallLocation`（`<loc>\resources\app\dsh\node_modules\@deepseek-ai\dsh\lib\bin.js`）→ npm shim 同目录；用 `node` 运行 `bin.js`（`Dsh.cs` 的 `DshCli`）。
- **协议**：`node bin.js headless --json [--session-id <native>] <text>`，**每条用户消息启动一次**一次性进程；stdout 是 NDJSON 事件；`session` 事件给出 `sessionId` → 会话迁移到 `dsh:<sessionId>`；`final` 事件结束回合（`error` 时 emit error 并 `EndTurn(failed)`）。
- **Manager**：`Start` 对 dsh 直接就绪（无常驻进程）；`Send` 走 `DshStartTurn`；`OnMessage` 增加 `dsh` 分支 `DshRecord`；`OnExit` 加进程归属检查避免一次性进程竞态；`DshFinal` 抑制 `final` 之后的退出码重复报错。
- **前端**：`transcript/model.ts` 的 `Agent` 加 `"dsh"`；`reducer.ts` 中 dsh 走 `applyClaude`（后端把 `final` 文本投影成 Claude 的 assistant 记录）。
- **实测**：`/api/agents/setup` 的 dsh 返回 `conversation=true`、`path=...\bin.js`、`version=0.3.0-rc.2`；创建 dsh 会话 → 发送消息 → nativeId `dsh:session-...` → 缺 API key 报错 → 状态回到 idle（无重复错误）。
- **限制**：DSH headless 需要 `DEEPSEEK_API_KEY`（或通过 DSH 的 Models 页面写入凭据）；dsh 原生会话文件是 zstd 压缩的 JSONL，历史读取未实现（刷新后历史为空）。
