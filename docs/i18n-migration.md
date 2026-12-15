# 国际化（i18n）迁移记录

本文记录本项目界面国际化的实现方式、已迁移文件与键名，方便上游更新后快速重新套用。

## 实现方式

- 入口：`web/src/main.tsx` 用 `<I18nProvider>` 包裹 `<ThemeProvider>` 和 `<App>`。
- 实现：`web/src/i18n.tsx`
  - 类型：`UiLanguage = "en" | "zh"`；`UI_LANGUAGES` 为语言列表。
  - 词典：基础词典在 `i18n.tsx` 的 `BASE_STRINGS`（通用命名空间）；各模块词典在 `web/src/i18n/parts/<module>.ts`，形如 `export const appPart = { en: {...}, zh: {...} } as const;`，由 `i18n.tsx` 的 `PARTS` 合并。这样上游更新时可以按模块重放。
  - 键为扁平字符串（如 `side.title`、`settings.tab.general`），`STRINGS.en` / `STRINGS.zh` 导出供测试使用。
  - Hook：`useI18n()` 返回 `{ uiLanguage, setUiLanguage, t }`；`t(key, vars?)` 支持 `{name}` 占位符。
  - 默认语言：**简体中文**（`initial()` 无 localStorage 记录时返回 `"zh"`）。
  - 记忆：`localStorage["workbench-ui-language"]`，取值为 `"en"` 或 `"zh"`。
  - 语言切换：`web/src/components/Appearance.tsx`（设置 → 通用 → 外观，以及 `⋯` 菜单的外观区域）。
  - **无 Provider 时的回退上下文使用英文**，供现有测试与静态渲染保持上游断言通过；应用内始终有 Provider，默认中文。
- 组件接入方式：
  ```tsx
  import { useI18n } from "../i18n";
  const { t } = useI18n();
  // JSX 文本 / aria-label / title / placeholder 使用 t("namespace.key")
  ```
- 纯函数/非组件模块：改用返回键名（`StringKey`），由组件调用 `t()`；或组件内调用 `t()` 后再传入。
- 测试：未包 `I18nProvider` 时上下文默认中文，断言英文原文的测试需改为中文或包一层 Provider。

## 已迁移文件

| 模块 | 文件 |
|---|---|
| 核心 | `web/src/i18n.tsx`、`web/src/main.tsx`、`web/src/i18n/i18n.test.ts`、`scripts/i18n-scan.mjs` |
| 设置 | `components/settings/` 下 SettingsDialog、GeneralTab、AboutTab、AccessTab、AgentsTab、AssistantsTab、RoutinesTab、OptionsRefresh、TerminalActivity、UsageTab |
| 外观/侧边 | `components/Appearance.tsx`、`ManualCopyDialog.tsx`、`KeepAwakeToggles.tsx`、`NotifyToggle.tsx`、`SuggestToggle.tsx`、`AgentIcon.tsx`、`AssistantIcon.tsx`、`BankedResets.tsx`、`Logo.tsx` |
| 侧边栏 | `sidebar/Sidebar.tsx`、`sidebar/limit.tsx`、`sidebar/tree.ts`、`sidebar/FolderDialog.tsx`、`snippets/SnippetsDialog.tsx` |
| 侧边对话 | `side/SidePanel.tsx` |
| 输入区 | `composer/` 下 Composer、AttachmentStrip、BackgroundTray、CommandMenu、ElsewhereBar、GoalBar、QueueList、StatusLine、TodoPanel，以及 attachments/background/goal/targets |
| 对话记录 | `transcript/` 下 Timeline、AskCard、CopyButton、Markdown、MermaidBlock、PlanPrompt、RecordMissing、media、summarize、mermaid、diff、model、claude、codex、reducer；新增 `transcript/liveI18n.ts` |
| 审批 | `approval/` 下 ApprovalCard、Choices、ElicitationForm、answers |
| 助手 | `assistants/` 下 AssistantHome、AssistantSettings、CatalogSection、CatalogUpdatePanel、Changes、IconPicker、QuickStart、SetUpDialog、assistantIcons；`lib/assistants.ts` |
| 例行任务 | `routines/` 下 Heartbeat、RoutineDialog、RoutineLine、RunNowButton、when |
| 预览/媒体 | `preview/` 下 PreviewPanel、FileList、TerminalView、TextEditor、TextView、tabs、text、unsaved、usePreviewTabs；`media/MediaViewer.tsx`、`markup.ts` |
| 工具库 | `lib/` 下 agents、about、access、update、connection、quota、api；`attention.ts`、`agentOptions.ts`、`NotFound.tsx`、`newsession/DirBrowser.tsx` |
| 主界面 | `App.tsx`、`AgentControls.tsx`、`newsession/NewSession.tsx`、`ProjectPicker.tsx`、`layout/ResizeHandle.tsx` |

## 键名命名空间

- 基础（`i18n.tsx` 的 `BASE_STRINGS`）：`appearance.*`、`mode.*`、`side.*`、`files.*`、`notFound.*`、`dir.*`、`copy.*`、`common.*`、`folder.*`、`unit.*`、`settings.*`、`general.*`
- 模块词典（`i18n/parts/*.ts`）：`app.*`、`settings.*`（about/access/agentsTab/assistantsTab/routinesTab/usage/terminal）、`sidebar.*`、`toggles.*`、`snippets.*`、`composer.*`、`transcript.*`、`attention.*`、`options.*`、`approval.*`、`assistants.*`、`routines.*`、`preview.*`、`media.*`、`lib.*`

## 跨模块接口约定（上游重放时需保持）

- 纯函数翻译器统一为“可选 `t` 参数，缺省英文/`liveT()`”，组件调用处传 `tr`：
  - `sidebar/tree.ts`：`relativeTime(iso, now, t?)`、`workspaceName(path, paths, t?)`
  - `routines/when.ts`：`describeWhen(w, t?)`、`shortTime(iso, now?, t?)`、`routineState(r, now?, t?)`、`runSummary(run, t?)`、`whereRuns(run, t?)`、`heartbeatSummary(runs, t?)`、`runResult(run, t?)`、`runDuration(run, t?)`、`since(started, now?, t?)`、`routineOf(d, t?)`
  - `lib/assistants.ts`：`changeText(c, t?)`、`UPDATE_RESULT` 存键（调用方 `tr(UPDATE_RESULT[r])`）、`mainStarters(examples, t?)`、`localizeStarter(s, t)`
  - `lib/*`：`automaticHome`、`signInText`、`loginText`、`accessWarning`、`connection`、`diagnostics`、`uptime`、`engineText`、`restartEffect`、`lastUpdate`、`footerConnection`、`resetTime`、`quotaWindows`、`quotaSummary` 等均接受可选 `t`
  - `preview`：`tabTitle`、`tabLabel`、`mayLeave(guard, t?)`、`loadText`、`saveText`
  - `transcript`：`toolTitle`、`toolSummary`、`withContext`、`openLabel`、`refusalOf`、`refusalHint`、`planChoices`、`permissionItems`、`parseRequest`、`optionName`、`defaultLabel`；非 React 代码用 `transcript/liveI18n.ts` 的 `liveT()`
  - `attention.ts`：`ATTENTION_LABEL` 为 getter，按当前语言解析；`notificationFor`、`notifyRun`、`notifyChange` 接受可选 `t`
  - `composer`：`activity`、`statusVerb`、`taskTitle`、`taskState`、`summary`、`goalLabel`、`goalMeta`、`endQuestion`、`routeTargets`、`normalize`、`uploadFile` 接受可选 `t`
  - `media`：`VIEWPORTS`、`COLORS`、`TOOLS` 带 `labelKey`/`hintKey`
- 模块级标签常量改为“键映射”，渲染时 `tr(...)`；测试不包 Provider 时走英文回退。
- `StatusLine` 会把 App/SidePanel 传入的英文 verb 在渲染时本地化。

## 有意保留英文（非界面文案）

- 产品/代理名：Agent Workbench、Claude、Codex、Antigravity、Moss、GitHub。
- 工具名与协议值：Shell/Read/Write/Edit 等工具名、`user_note:`、`Routine`/`Workbench` 类型值、API 错误原文、终端 action 值。
- 发送给 agent 的消息载荷（`targets.ts` 的 `(Workbench: ask …)` 等）、命令名、文件路径、文件名、示例 URL/路径、cron 示例。
- 代码片段字面量、单位（KB/MB、CPU、tok/s）、按键名。

## 验证记录

- 2026-12-15：`web/src/i18n/i18n.test.ts` 通过（中英键集一致、至少一种语言非空、占位符一致；个别后缀允许单侧为空）。
- 2026-12-15：各模块子任务自测通过：settings 20 项、composer 48 项、sidebar 43+72 项、preview/media/lib 134 项、transcript/approval 144 项、assistants/routines 64 项。
- 2026-12-15：收口补齐 `SidePanel.tsx` 剩余英文（连接中断提示、输入框占位符、发送/引导按钮、关闭确认框、清理重试等）与 `App.tsx` 菜单分组标题 `Workbench` → `app.workbench`。
- 2026-12-15 最终验证：
  - `npx tsc --noEmit -p .`：通过，0 错误。
  - `npx vitest run`：80 个测试文件、545 项全部通过。
  - `npm run build`：通过（30.61s，`web/dist` 已更新）。
  - `node scripts/i18n-scan.mjs`：剩余候选均为误报（`Promise<`、示例 URL/命令占位符、产品名、文件名、按键名等），界面文案已无遗漏的硬编码英文。
  - `prettier --check src` 报大量文件：未改动文件同样被报，属仓库在 Windows 上 CRLF 换行的既有问题，与本次改动无关，未做全量格式化以免产生无关 diff。

## 新增的辅助文件

- `web/src/i18n/parts/*.ts`：按模块拆分的词典（settings / app / sidebar / composer / transcript / approval / assistants / routines / preview / media / lib）。
- `web/src/i18n/i18n.test.ts`：词典一致性测试。
- `web/src/transcript/liveI18n.ts`：非 React 代码用的 `liveT()`。
- `scripts/i18n-scan.mjs`：扫描仍含硬编码英文的界面文件。
- `scripts/i18n-matches.mjs`：打印具体匹配内容，便于确认误报。

## 上游更新后的重放步骤

1. 先合入上游改动；若 `web/src/i18n.tsx` 不存在，从本次提交取回该文件及 `main.tsx` 的 Provider 包裹。
2. 按本文“已迁移文件”表逐个文件重放改动：优先保留上游新增功能代码，只替换界面文字。
3. 用脚本扫描漏网英文（见下）。
4. 运行 `cd web && npm run typecheck && npm test`。

### 扫描剩余硬编码英文

```powershell
node scripts/i18n-scan.mjs
```

（脚本会列出仍含候选英文界面文案的文件与数量，并标出是否已接入 `useI18n`。）

## 验证记录

- 每批改动后运行：`npx tsc --noEmit -p .` 与 `npx vitest run`。
- 2026-12-15：设置页（SettingsDialog / GeneralTab）类型检查通过，`settings.test.tsx` 7 项通过。
