# DSH ACP 移植规划（C# 客户端）

> 状态：规划（未开工）。最后更新：2026-12-24。
> 依据：上游 `origin/main` 的 `4d8a714 feat(dsh): add DeepSeek Harness as an agent (#5)`（95 文件，+6495/−427）及其后续 `c6c7a97`（余额显示为金额）、`82fde1f`（approvals 的 Windows 根路径）。

## 一、为什么必须做

- 前端已合并上游 v0.13.0：`web/src/transcript/reducer.ts` 现在把 `dsh` 交给 `applyAgy`（**ACP 形状**）读取，`web/src/transcript/dsh.test.ts` 给出了契约（`reply_dropped`、`plan_proposal`、`tool_call`、`user_message_chunk`、`agent_message_chunk`、命令 exitCode、图片等）。
- C# 后端仍是旧的 **headless 一次性适配器**：
  - `ManagerReceive.cs` 的 `DshRecord` / `DshShow` 发的是 **Claude 形状**的事件（`assistant`/`user` 消息块）；
  - `DshNative.cs` 把 dsh 记录投影成 **Claude 形状**的 native 事件；
  - `Dsh.cs` 只有 headless 的 `--profile headless --json` 参数与 overlay。
- 结果：**合并后的前端里，dsh 会话显示会不对**（Claude 形状的事件进了 ACP 读取器）；dsh 余额、模型/选项、goal、side、审批等新能力也没有数据源。
- 其他 agent（claude / codex / agy / opencode / codebuddy）不受影响。

## 二、上游 DSH 的形态（要移植的东西）

上游把 dsh 做成了一个 **ACP 风格的 agent**：

- 每个会话一个进程：`dsh --profile web --patch <patch.yml>`（`dsh.go`）。
- 一个内嵌的 dsh 插件 `dsh/bridge.mjs` 把 dsh 自己的 web 接口经 **stdin/stdout 的 JSON 帧**（一行一个）暴露出来：`{id, call, args}` → `{id, value}`/`{id, error}`；`{id, open, args}` → `{id, item}…{id, end:true}`；`{cancel:id}` 结束流；先发 `{ready:true}`。
- `dshConn` 对 manager 呈现成「ACP agent」：JSON-RPC 请求/应答 + `session/update` 通知；另外还有 `dsh/turn`、`dsh/state`、`dsh/notice`、`dsh/questions`、`dsh/plan`、`dsh/resolved`。
- dsh 的事件 `{type, seq, time, data}` 由 `dsh_events.go` 投影成 ACP `session/update`（运行中与历史用同一套，行与 key 一致）。
- dsh 的记录：`$DSH_HOME/sessions/--<folder>--/<session>/session.v<N>.jsonl.zstd`（zstd 压缩的 jsonl）。
- dsh 的余额来自引擎（`dsh_engine.go`：`balance`/`bonus` 钱包），前端 `dshBalance` 已改成按金额显示（`c6c7a97`，我们的 `web/src/lib/quota.ts` 已含）。

### 上游文件 → 行数 → 职责

| 上游文件 | 行数 | 职责 | C# 目标 |
|---|---|---|---|
| `dsh.go` | 214 | 版本检查（0.3.0-rc.4+）、overlay/patch 生成、bridge 写入、models/options/goal 解析、checkpoints | `Dsh.cs`（重写） |
| `dsh/bridge.mjs` | 109 | dsh 插件：web 接口 ↔ stdio JSON 帧 | 内嵌资源，写到 `<dataDir>/dsh/bridge.mjs` |
| `dsh_conn.go` | 872 | dshConn：帧协议（call/open/cancel/ready）、ACP 兼容层、`dsh/*` 通知 | `DshConn.cs` |
| `dsh_engine.go` | 939 | 启动/驱动引擎：turn、选项/模型、goal、余额、审批、压缩、warm | `DshEngine.cs` + Manager 接入 |
| `dsh_events.go` | 351 | dsh 事件 → ACP `session/update` + notice 的投影 | `DshEvents.cs` |
| `dsh_native.go` | 714 | 读 dsh 记录（zstd jsonl）、历史分页、删除、子代理 | `DshNative.cs`（重写） |
| `dsh_side.go` | 72 | side chat：在会话引擎里 fork 出 side | `DshSide.cs` |
| `dsh_test.go` | 962 | 上游测试（含 testdata/dsh/*.jsonl） | C# 测试参考 |

### `4d8a714` 还触及的既有模块（C# 对应处需要加 dsh 分支）

`approvals`（+106）、`background`（+38）、`commands`（+66）、`archive`（+34）、`agents_setup`（+42）、`agents_api`（+14）、`attention`、`assistant`、`assistant_background`、`assistant_options`、`external`、`holder`、`manager`、`native`、`options`、`options_refresh`、`queue`、`retention`、`server`、`side`、`sidebar`、`steer`、`stream`、`subagents`、`telemetry`、`warm`、`welcome`。

C# 侧对应文件：`Approvals.cs`、`Background.cs`、`Manager*.cs`、`Native.cs`、`DshNative.cs`、`SideChats.cs`、`Subagents.cs`、`Server.cs`、`Probe.cs`、`Runtime.cs`、`Agents.cs` 等。

## 三、里程碑（建议顺序与粗估）

| 里程碑 | 内容 | 验证 | 粗估 |
|---|---|---|---|
| **M0 准备** ✅ 已完成 | `DshCli` 版本检查（0.3.0-rc.4+）；overlay/patch 生成；`bridge.mjs` 内嵌（`DshBridge.cs`，上游原文）并写到 `<dataDir>/dsh/`；启动参数 `--profile web --patch <patch.yml>` | `DshPatchTests`：版本解析 8 例、patch/bridge 写入与内容、file URL、WebArgs | 0.5 天 |
| **M1 连接层** ✅ 已完成（未接线） | `DshConn.cs`：帧协议（call/open/cancel/ready）、JSON-RPC（initialize/session/new|resume|fork/prompt/cancel/command/set_model/set_permissions/rename、models/catalog、permissionPresets/catalog、account/getState|getBalance、commands/list|execute、skills/list）、side/*、job/*、subagent/stop、`dsh/turn`/`state`/`notice`/`questions`/`plan`/`resolved`/`child`/`jobs`/`lost`、审批 held 直到 tool/call 已知（500ms 超时）、`reply` → `$events/result` | `DshConnTests`：5 项（initialize/ready、session/new→snapshot、turn 流与 reply_dropped、审批与回复、plan-review） | 1–2 天 |
| **M2 事件投影** ✅ 已完成 | `DshEvents.cs`：`DshTranscript.Show/Result/ChildStarted` + `DshEvents` 辅助（ToolName/Arguments/Output/ExitCode/Failure/GoalControl/State/Live/Slim），dsh 事件 `{type,seq,time,data}` → ACP `session/update` + notice，与前端 `applyAgy` 的期望一致 | `DshEventsTests`：上游 `session.record.jsonl`、`subagent.record.jsonl` 喂入 `Show`，断言 user/assistant/tool_call/tool_call_update/plan_proposal/plan、Shell/Task 名、子代理 childSession、exitCode/去包装/参数解析/失败文本 | 1–2 天 |
| **M3 历史与记录** | `DshNative` 重写：读 `$DSH_HOME/sessions/--<folder>--/<session>/session.v<N>.jsonl.zstd`（C# 已有 zstd 解压）、历史分页、删除、子代理 | 历史事件形状与 M2 一致；删除安全（路径校验） | 1–2 天 |
| **M4 引擎与运行时** | `DshEngine`：进程管理、选项/模型（`models/catalog`）、goal、**余额**（`balance`/`bonus`，前端 `dshBalance` 已就绪）、审批（`questions`/`plan`）、压缩、warm；接入 `Manager` 的会话生命周期 | 真实 dsh 会话：开会话、发消息、工具调用、审批、余额 | 2–3 天 |
| **M5 侧聊与集成** | `DshSide`（`side/open` + fork）、`background`、`commands`、`archive`、`subagents` 的 dsh 分支 | 侧聊、后台运行、会话删除/归档 | 1 天 |
| **M6 收尾** | `agents/setup` 的 dsh（检测、版本、登录）、usage 的余额来源（`Probe` 或引擎）、approvals 的 `absUnder`/Windows 根路径（上游 `82fde1f`，仅在 DSH ACP 审批出现后需要）、测试与冒烟 | 全套 `dotnet test` + 隔离实例冒烟 | 1 天 |

合计约 **8–11 天**（不含真实 dsh 环境调试的意外）。

## 四、契约与测试

- 前端 `web/src/transcript/dsh.test.ts`（已通过）是事件形状的**契约**：`reply_dropped`、`plan_proposal`、`tool_call`（含子代理 `threadId`）、命令 exitCode、用户图片等。
- 上游 `internal/workbench/dsh_test.go`（962 行）与 `testdata/dsh/*.jsonl` 是行为参考：事件投影、记录读取、审批、余额、选项。
- C# 侧建议新增 `tests/AgentWorkbench.Tests/DshTests.cs`，先覆盖 M1/M2/M3（纯数据变换，不需要真实 dsh），M4 之后再用真实 dsh 冒烟。

## 五、风险与对策

| 风险 | 对策 |
|---|---|
| `bridge.mjs` 依赖 dsh 0.3 的插件接口（`connection`/`typertGateway`/`appReady`） | 版本检查锁定 `0.3 (0.3.0-rc.4 or later)`；版本不符时明确报错（同上游 `dshVersion`） |
| Windows 路径（`fileURL`、反斜杠） | 按上游 `fileURL`/`filepath.ToSlash` 处理；patch 里用 file URL |
| 与现有旧 DSH 实现（`Dsh.cs` headless、`DshPresets.cs`、`DshNative.cs`）冲突 | 旧的 headless 适配器退役；`DshNative` 重写为 ACP 投影；保留 `DshPresets` 里仍需要的预设 |
| 前端已按 ACP 形状 | C# 必须输出同形状；`dsh.test.ts` 作为契约测试 |
| 工作量大、易中途停 | 按 M0→M6 顺序，每个里程碑可独立验证并提交 |

## 六、本次已核对的小项（结论：C# 无对应代码路径，或依赖 DSH）

| 上游提交 | 内容 | C# 现状 | 结论 |
|---|---|---|---|
| `0119e6f` | agy side 回答超过 20 秒被 `rpcTimeout` 截断 | C# 没有 20 秒的 `session/prompt` RPC 超时（事件驱动，`turn:` 响应）；`SideChats` 无此超时 | **不适用**（Go 专属） |
| `40037ab` | agy 回合中读完整 transcript（`transcript_full.jsonl`） | C# 没有 agy transcript 读取器：`AgyNative.History` 返回空，无 `transcript.jsonl` 引用 | **不适用**（Go 专属） |
| `82fde1f` | approvals：Windows 根路径不进项目（`absUnder`） | C# `ApprovalData` 原样传请求给页面，没有 `describeDshRequest`/`absUnder` | **并入 DSH M6**（DSH 审批出现后才需要） |
| `c6c7a97` | dsh 余额显示为金额 | web 部分已在（`quota.ts` 的 `dshBalance` 已是金额逻辑）；C# 没有 dsh 余额数据源（`Probe.Ask` 对 dsh 落到 `AskAgy`） | **并入 DSH M4**（余额来自新引擎） |
