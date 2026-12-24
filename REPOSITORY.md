# 仓库关系与构建说明

> **给人和 AI 看的唯一事实来源。** 先读这一份，再动代码。
> 最后更新：2026-12-23（七项功能已移植进客户端之后）
> 维护规则：每次发布或移植功能后，更新第八节的功能清单和第十节的变更记录。

---

## 一、一句话结论

| | |
| --- | --- |
| **产品** | **Windows 客户端** — 仓库 `wanvfx/agent-workbench-windows`，C# + WPF + WebView2，只跑 Windows 11 |
| **上游** | **Go 项目** — 仓库 `winkidney/agent-workbench`，Go + React 单二进制，跨平台，**别人维护，我们只读参考** |
| **关系** | Windows 客户端是**参照上游重写**的，不是上游的 fork、不是包装、不启动 `agent-workbench.exe` |
| **不能做的事** | 把 Go 仓库的提交推到会覆盖 C# 客户端；把 C# 的发布标签推到 Go 仓库；把两个仓库当同一份代码改 |

---

## 二、两个仓库的对照

| 项目 | Windows 客户端（**产品**） | Go 上游（**参考**） |
| --- | --- | --- |
| 仓库 | `wanvfx/agent-workbench-windows` | `winkidney/agent-workbench` |
| 本机路径 | `F:\agent-workbench-windows` | `F:\开发中\agent-workbench` |
| 写权限 | **有**（我们的账号 `wanvfx`） | **无**（只读，推任何东西都会 403） |
| 语言 / 框架 | C# / .NET 11（`net11.0-windows`）+ WPF + WebView2 | Go（`module github.com/winkidney/agent-workbench`）+ React |
| 后端代码 | `src/AgentWorkbench/`（35 个 `.cs`，`Server.cs` 最大） | `internal/workbench/`（206 个 `.go`，98 个测试文件） |
| 前端代码 | `web/`（React + Vite，12 个 i18n part） | `web/`（React + Vite，13 个 i18n part，多出 `wiki.ts`、`work.ts`） |
| 入口 | `AgentWorkbench.exe`（`Program.cs`） | `agent-workbench`（`cmd/agent-workbench`） |
| 默认地址 | `http://127.0.0.1:17890` | `agent.localhost:17880` |
| 数据目录 | `%LOCALAPPDATA%\AgentWorkbench` | 默认实例 `agent-workbench` 的数据目录 |
| 前端如何进二进制 | `<EmbeddedResource Include="..\..\web\dist\**\*" LogicalName="web.%(RecursiveDir)%(Filename)%(Extension)" />` | `go:embed` |
| 测试 | `tests/AgentWorkbench.Tests`（14 项）+ `web`（83 文件 / 563 项） | `go test ./...`（98 个测试文件）+ `web`（93 文件 / 644 项） |
| 版本号 | `Directory.Build.props` 的 `WorkbenchVersion` | 上游 tag（`v0.11.1` 等） |
| 发布标签 | `client-<上游tag>-<日期>-<短哈希>`，如 `client-v0.11.1-20261223-34dd0f0` | `v*`，如 `v0.11.1` |
| 发布方式 | `release-tag.yml` + `ci.yml` 的 release job | `release.yml` + goreleaser |
| 产物 | `AgentWorkbench_<ver>_windows_{x64,arm64}[_slim].zip` + `checksums.txt` | 三平台 cli + windows windowless + deb/rpm + checksums |

---

## 三、为什么特别容易搞混

这次（2026-12-23）就出过这个错，根因是三条同时成立：

1. **两个仓库都有 `web/`，结构相似**，`App.tsx` 都在 10 万字节量级，看起来像同一份。
2. **两个仓库都有 `assistants/`**，`assistant.toml` 格式相同。
3. **两个仓库都能 `npm ci && npm run build`**，命令一样。

于是「在 Go 仓库里改完，直接 push」这种直觉操作，会去推 `winkidney/agent-workbench`，得到：

```
remote: Permission to winkidney/agent-workbench.git denied to wanvfx.
fatal: unable to access 'https://github.com/winkidney/agent-workbench/': The requested URL returned error: 403
```

**这不是凭据坏了，也不是今天才坏。** 你的账号对你的仓库一直有写权限（`git push --dry-run` 可验证），只是对上游没有。

### 三条硬规则

1. **改产品，就在 `F:\agent-workbench-windows` 改。** 在 Go 仓库里改出来的东西，只是**参考实现**，不会自动进入产品。
2. **要发布，就在 `F:\agent-workbench-windows` 发。** 产品仓库的 `main` 变更会触发 `release-tag.yml`；Go 仓库的 `main` 变更不会触发任何东西（而且你推不上去）。
3. **不要合并两个仓库的历史。** 它们没有共同祖先：Go 仓库 249 个提交，C# 仓库 70 个，互不包含。任何 `merge` / `rebase` / `push --force` 都会毁掉一边。

---

## 四、代码怎么对应

`UPSTREAM.md` 里的映射表是权威版本，这里只列最容易找错的几条：

| Go 上游 | C# 客户端 | 说明 |
| --- | --- | --- |
| `internal/workbench/server.go` | `src/AgentWorkbench/Server.cs` | 所有 `/api/` 路由；C# 版 87 KB，是最大的单文件 |
| `internal/workbench/manager.go` | `Manager.cs` / `ManagerReceive.cs` / `ManagerSessions.cs` / `ManagerTurns.cs` / `ManagerArchive.cs` | C# 按职责拆成五个文件 |
| `internal/workbench/native.go`、`claude_records.go`、`rollout.go` | `Native.cs` | 读 CLI 自己的记录，从不写入 |
| `internal/workbench/proc_windows.go`、`launch_direct.go` | `DirectProcess.cs` / `ConPty.cs` | Windows 进程与伪终端 |
| `internal/workbench/dirs.go`、`instance.go` | `Paths.cs` | 路径与实例名 |
| `web/`（`go:embed`） | `web/`（`<EmbeddedResource>`） | 同一套 React 思路，代码已各自演进 |

### C# 客户端独有的部分（Go 上游没有）

这些是 Windows 原生能力，**不是从 Go 抄的**，也没有 Go 对应物：

| 文件 | 作用 |
| --- | --- |
| `MainWindow.cs`、`SplashWindow.cs`、`BrandMark.cs` | WPF 窗口、启动画面、品牌图形 |
| `Win32.cs`、`Native.cs` | Win32 互操作、原生调用 |
| `ConPty.cs`、`Terminals.cs` | Windows 伪控制台（ConPTY），全屏程序能正常绘制 |
| `KeepAwake.cs` | 阻止系统睡眠/锁屏 |
| `CcSwitch.cs` | 与 cc-switch 的集成 |
| `Dsh.cs`、`DshNative.cs`、`DshPresets.cs` | DeepSeek Harness 集成与预设 |
| `ToolModes.cs`、`ToolModels.cs` | 多工具模式与模型名 |
| `FolderPicker.cs` | 原生文件夹选择对话框 |
| `app.manifest` | DPI 感知、Windows 11 兼容性声明 |

---

## 五、构建

### 5.1 Windows 客户端（产品）

前置：.NET 11 SDK、Node.js 22+、WebView2 运行时（Windows 11 自带）。

```powershell
cd F:\agent-workbench-windows

# 1) 前端：必须先构建，C# 项目用 EmbeddedResource 把 web/dist 打进程序集
cd web
npm ci
npm test              # 83 文件 / 563 项
npm run build         # 产出 web/dist
cd ..

# 2) 后端
dotnet build src/AgentWorkbench/AgentWorkbench.csproj -c Release --nologo
dotnet test tests/AgentWorkbench.Tests/AgentWorkbench.Tests.csproj -c Release --nologo

# 3) 运行
dotnet run --project src/AgentWorkbench -- start
```

**顺序不能颠倒。** 先 `dotnet build` 再 `npm run build` 会打进旧的 `web/dist`，页面是旧的但编译不会报错。

单文件发布（与 CI 一致）：

```powershell
dotnet publish src/AgentWorkbench/AgentWorkbench.csproj -c Release -r win-x64 `
  -p:PublishSingleFile=true -p:SelfContained=true `
  -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none --nologo -o dist/win-x64/full
```

`IncludeAllContentForSelfExtract=true` 是必需的：WPF 的 `DirectWriteForwarder.dll` 是混合模式程序集，塞进单文件再读回来会 `BadImageFormatException`。

### 5.2 Go 上游（参考）

前置：Go 1.26+、Node.js 22+。

```powershell
cd F:\开发中\agent-workbench

# 前端（必须先构建，go:embed 会打进二进制）
cd web && npm ci && npm test && npm run build && cd ..

# 后端
go vet ./...
go test ./...                 # internal/workbench 约 8 分钟
go build -o agent-workbench.exe ./cmd/agent-workbench

# 运行（隔离数据目录，不碰用户实例）
.\agent-workbench.exe serve --listen 127.0.0.1:17983 --data-dir .smoke-data
```

Go 侧的 `npm run build` 同样必须先于 `go build`，原因相同（`go:embed`）。

---

## 六、发布

### 6.1 Windows 客户端（产品）

发布是**两步自动流程**，不要手工打 `client-*` 标签。

```
改 UPSTREAM.md 的 pinned/pinned-tag
        ↓  push 到 main
release-tag.yml  （监听 UPSTREAM.md 路径）
        ↓  生成并推送 client-<tag>-<YYYYMMDD>-<HEAD短哈希>
ci.yml 的 release job  （监听 client-* 标签）
        ↓  windows-latest 上 dotnet publish 两套（full + slim）× 两架构
publish job
        ↓  softprops/action-gh-release 上传 4 个 zip + checksums.txt
```

手工触发（不改 pin 也能发）：

```powershell
gh workflow run release-tag.yml -f pinned-tag=v0.11.1
# 或在 GitHub Actions 页面点 Run workflow
```

**注意**：`release-tag.yml` 用 `secrets.UPSTREAM_FOLLOW_TOKEN || secrets.GITHUB_TOKEN` 推送标签，并需要 `actions: write`——因为用仓库自己的 `GITHUB_TOKEN` 推的标签不会触发后续 workflow。

**标签名里是 HEAD 的短哈希，不是 pin 的。** 早期版本用 pin 的哈希，于是「同一天 + 同一个 pin」只能有一个标签：代码改动后想再发一版，名字已被占用，工作流判定「已存在」直接退出，新代码就没发出去（2026-12-23 实际发生过）。改成 HEAD 后每次发布都是唯一名字；同一提交重复触发仍然正确退出，因为那确实是同一个版本。pin 现在写在标签信息里（`Pin:` 一行）和 `UPSTREAM.md` 里。

**`ci.yml` 只监听 `v*` 标签**，`client-*` 标签由 `release-tag.yml` 新建后主动 `gh workflow run ci.yml --ref $tag` 触发。手工打 `client-*` 标签不会自动构建，需要手动 dispatch。

`upstream.yml` 每六小时轮询上游，发现 `pinned` 或 `pinned-tag` 变化就自动提交 `chore(upstream): follow main at <sha>`。这类提交同样会触发 `release-tag.yml`，所以**仓库可能在你不知情时已经前进了一个版本**。推文档前先 `git fetch`，避免基于旧 pin 提交。

**已知故障（2026-12-23 实测）**：`upstream.yml` 的自动提交用 `GITHUB_TOKEN` 推送，GitHub 会抑制它触发的 workflow。结果 pin 已经到 `v0.11.1`，但 `release-tag.yml` 从未运行，也就没有 `client-v0.11.1-*` 标签和 release。此时必须手动触发：

```powershell
# 用有写权限的 PAT 调 API（GITHUB_TOKEN 不行，它没有 actions:write）
gh workflow run release-tag.yml -f pinned-tag=v0.11.1
```

或者推一个空提交到 `main`，让 `release-tag.yml` 的 `paths: [UPSTREAM.md]` 之外的触发条件生效。手动触发后约 3 分钟出标签，再约 3 分钟出四个 zip。

`Upstream` 轮询工作流本身也在失败（连续三次 `failure`），怀疑是 GitHub 公开 API 的 60 次/小时限额。发版前顺手看一眼它的结论。

### 6.2 Go 上游（参考）

上游的发布由作者做，我们**不发布**。若要在本地验证 goreleaser 配置：

```powershell
cd F:\开发中\agent-workbench
make dist          # goreleaser snapshot，产物在 dist/
make release-check # 发布前自检
```

---

## 七、版本与 pin

### 7.1 产品版本号

`Directory.Build.props` 的 `WorkbenchVersion`，当前 `0.11.1`。它同时是 `AssemblyVersion`、`FileVersion`、`InformationalVersion`，也是 zip 文件名的来源。

**它等于上游 tag，不带 `v`。** 上游现在是 `v0.11.1`，客户端就显示 `0.11.1`；设置 → 关于里也是这个数，后面不跟 `+<git sha>`（csproj 关掉了 `IncludeSourceRevisionInInformationalVersion`）。跟随上游时用 `bump.py --pin <sha> --tag v0.11.1 --version 0.11.1`，一条命令把三处一起改；只给 `--pin` 会让版本号停在旧值。

`scripts/bump.py --version <ver>` 会改它，但**只有 `--pin/--tag` 变更才会触发发布**，所以改版本号不会单独出包。

### 7.2 上游 pin

`UPSTREAM.md` 顶部四行是机器可读的：

```yaml
repo: winkidney/agent-workbench
pinned: 34dd0f04f925447dbcd0a11f9d70e33e12691982
pinned-tag: v0.11.1
followed-at: 2026-12-23
```

- `pinned` 是**上游 tag 指向的提交**（不是 tag 对象本身）。`v0.10.0` 的 tag 对象是 `0ab54cb`，它指向的提交是 `53d3123`。
- 当前 pin：`v0.11.1` 的 tag 对象是 `5f4f4a3`，指向的提交是 `34dd0f0`。
- `pinned-tag` 决定发布标签名。
- `followed-at` 是 pin 移动的日期。

更新命令（**必须用仓库自带脚本，不要手改**）：

```powershell
cd F:\agent-workbench-windows
py -3 scripts/bump.py --pin 34dd0f04f925447dbcd0a11f9d70e33e12691982 --tag v0.11.1
git add UPSTREAM.md
git commit -m "chore(upstream): follow main at 34dd0f0 (v0.11.1)"
git push origin main
```

`py -3` 而不是 `python`：本机 `python` 不在 PATH，`py` 启动器可用（Python 3.13.3）。

检查上游是否又动了：

```powershell
py -3 scripts/check_upstream.py          # 一行结论
py -3 scripts/check_upstream.py --json   # 给脚本用
```

---

## 八、功能差异（截至 2026-12-23）

### 8.1 上游 `v0.9.0`→`v0.11.1` 的七项功能：**已移植**

2026-12-23 全部移植进客户端（提交 `4c71878`）。两边现在都有：

| 功能 | Go 上游 | Windows 客户端 |
| --- | --- | --- |
| 只读知识库浏览器（页面/反向链接/大纲/搜索/关系图/媒体） | ✅ `internal/workbench/wiki.go` | ✅ `src/AgentWorkbench/Wiki.cs` + `web/src/wiki/` |
| 侧栏 Knowledge 分区置顶 | ✅ | ✅ `Sidebar.tsx` 顶部 |
| 知识库分组折叠 | ✅ | ✅ `WikiView.tsx` + `groups.test.tsx` |
| 折叠回复工作过程 + 双语偏好 | ✅ | ✅ `transcript/details.ts` + `DetailToggles.tsx` |
| 撰写消息时预热 Codex/Antigravity | ✅ `internal/workbench/warm.go` | ✅ `src/AgentWorkbench/Warm.cs` + `lib/warm.ts` |
| 知识库关系图触屏手势 + 缩放控件 | ✅ | ✅ `Graph.tsx` |
| 知识库侧栏可调宽度 | ✅ | ✅ `columns.ts` + `ResizeHandle` |

**但 `pinned-tag` 仍然不是功能清单**：它只表示「我们参考到那个版本」。新增功能必须在 `src/AgentWorkbench/` 有实现、`web/src/` 有界面，才算客户端具备。

### 8.2 Windows 客户端有、Go 上游没有

见第四节「C# 客户端独有的部分」：WPF 窗口、ConPTY 终端、登录启动、托盘、cc-switch / DSH 集成、工具模式、原生文件夹选择。

### 8.3 两边都有但实现不同

| 方面 | Go 上游 | Windows 客户端 |
| --- | --- | --- |
| 进程管理 | 进程组 + 作业对象 | 作业对象（每个引擎一个） |
| 存储 | 数据目录下 SQLite | `%LOCALAPPDATA%\AgentWorkbench` 下 SQLite |
| 后台运行 | systemd unit | 登录启动（`install`/`uninstall`） |
| 打包 | 单二进制（`go:embed`） | 单 exe（`EmbeddedResource` + `PublishSingleFile`） |

---

## 九、本次会话的改造记录（2026-12-22 ~ 12-23）

### 9.1 做了什么

在 **Go 仓库**（`F:\开发中\agent-workbench`）把上游 `v0.9.0` → `v0.11.1` 的 7 个功能适配进本地分支，共 10 个提交。这 7 个功能分布在上游 `v0.9.0`（知识库）、`v0.9.1`（分组折叠）、`v0.10.0`（回复折叠）、`v0.11.0`（预热）、`v0.11.1`（触屏手势、列宽）：

| 提交 | 内容 |
| --- | --- |
| `a6bcf1f` | 只读知识库浏览器：`internal/workbench/wiki.go`、`web/src/wiki/*`、i18n、依赖 `d3-force` + DOMPurify 3.5.2 |
| `4075cb8` | Knowledge 分区置顶、Moss 未配置提示、`mossIn()`、本地化 |
| `217a05d` | Wiki 页面分组折叠、`stored.ts`、`PageGroup`、共享 Show more/less |
| `a097fd3` | 折叠回复工作过程、`DetailToggles`、`details.ts`、`WorkRow`、双语 |
| `4d5440f` | 撰写消息时预热 Codex/Antigravity：`warm.go`、`warm.ts`、`engineStart.ts`、`Loading.tsx`（上游 `v0.11.0`） |
| `e1cff21` | 关系图触屏手势 + 缩放按钮双语（上游 `v0.11.1`） |
| `10aaf3b` | Wiki 侧栏可调宽度（`columns.ts`、`ResizeHandle`，上游 `v0.11.1`） |
| `0d34a94` | Wiki 状态化 + Ask Moss 预填草稿 + 加载文案本地化 |
| `4825032` | 记录本次适配与验证 |
| `36e5576` | 新增文件 Prettier 格式化 |

验证：`go test ./...` 全通过（`internal/workbench` 473s）、前端 644 项、`tsc`、`vite build`、真实 Chromium 冒烟 36 + 25 项、跨平台编译（linux/darwin/windows × amd64/arm64）。

### 9.2 这些改动在哪

| | 状态 |
| --- | --- |
| Go 仓库 `F:\开发中\agent-workbench` | 在 `main` 的 `36e5576`，领先 `origin/main` 17 个提交，**未推送**（上游仓库我们无写权限） |
| Windows 客户端 `F:\agent-workbench-windows` | **没有这些功能**；pin 为 `34dd0f0`（`v0.11.1`），已发布 `client-v0.10.0-20261223-53d3123` 和 `client-v0.11.1-20261223-34dd0f0` |

### 9.3 移植进 Windows 客户端（2026-12-23，提交 `4c71878`）

按这个顺序完成，每步都单独验证：

| 步骤 | 落点 | 验证 |
| --- | --- | --- |
| `/api/wiki` 与 `/api/wiki/media` | `src/AgentWorkbench/Wiki.cs`、`Server.cs` 路由 | `WikiTests` 8 项 |
| `/api/engines/warm` 与 `starting` | `src/AgentWorkbench/Warm.cs`、`Manager.AttachWarm`、`Create` 接管 | `WarmTests` 8 项 |
| `web/src/wiki/` 六个模块 | `model.ts`、`layout.ts`、`columns.ts`、`WikiView.tsx`、`Graph.tsx`、`wiki.css` | `vitest` 32 项 |
| 侧栏 Knowledge 置顶 | `Sidebar.tsx` + `sidebar.wiki` 词条 | 浏览器冒烟 |
| 折叠回复工作过程 | `transcript/details.ts`、`WorkRow`、`DetailToggles.tsx`、设置页 | `details.test.tsx` 14 项 |
| 预热接线 | `lib/warm.ts`、`newsession/engineStart.ts`、`NewSession.tsx` | 浏览器冒烟 |
| 词典 | `i18n/parts/wiki.ts`、`work.ts` 注册进 `PARTS` | `i18n.test.ts` |

移植时改了五处客户端特有的地方，**不要照抄 Go 版**：

1. `lib/base.ts` 的 `apiUrl` / `storageKey` 在客户端不存在：直接用 `/api/...` 路径与 `localStorage` 原键。
2. `ResizeHandle` 的签名不同：客户端没有 `limits` 属性，`onCommit` 只收一个参数。
3. `Env` 类型不同：客户端的 `thumb(path, base, stamp)` 取代了 Go 的 `media(...)` 四参数。
4. `summarize.ts` 没有导出 `firstLine`：在 `details.ts` 内置了一份。
5. `reducer.ts` 缺时间继承：`Draft.upsert` / `replace` / `native` 分支补上 `time`，否则流式回复的时间不对。

---

## 十、给后续 AI 的维护规则

1. **先判断在哪个仓库。** 看 `go.mod`（Go 上游）还是 `Directory.Build.props` + `*.csproj`（Windows 产品）。看错仓库，后面全错。
2. **产品改动只进 `F:\agent-workbench-windows`。** Go 仓库的改动是参考，不会自动成为产品功能。
3. **发布只从产品仓库。** `client-*` 标签由 `release-tag.yml` 自动生成，不要手工 `git tag`。
4. **pin 用 `scripts/bump.py` 改。** 手改 `UPSTREAM.md` 会漏掉 `followed-at` 或写成 tag 对象哈希。
5. **构建顺序：前端先于后端。** 两边都是把前端产物嵌进二进制，顺序反了不报错但产物是旧的。
6. **功能声明要对应代码。** 说「支持 X」之前，确认 `src/AgentWorkbench/` 有实现、`web/src/` 有界面。`UPSTREAM.md` 的 pin 不是功能清单。
7. **每次发布后更新本文档第八节和第十一节。**

---

## 十一、变更记录

| 日期 | 变更 |
| --- | --- |
| 2026-12-23 | 初版。记录两个仓库的关系、构建、发布、功能差异，以及 v0.9.0→v0.11.1 的适配过程。 |
| 2026-12-23 | 远端 `upstream.yml` 已把 pin 自动推进到 `34dd0f0`（`v0.11.1`）；本文档随之更正 pin 事实与功能覆盖范围。 |
| 2026-12-23 | 记录自动 pin 不触发发布的故障，以及手动触发 `release-tag.yml` 的恢复步骤；补发 `client-v0.11.1-20261223-34dd0f0`。 |
| 2026-12-23 | 七项功能移植进客户端（`4c71878`）：`Wiki.cs`、`Warm.cs`、`web/src/wiki/`、折叠回复、预热接线、Knowledge 置顶。C# 31 项、前端 612 项、浏览器 21 + 11 项全通过。 |
| 2026-12-23 | 修发布标签命名：改用 HEAD 短哈希，同一天可以发多个版本；标签信息补 `Built from:`，并修掉 `$(...)` 后跟 `.Matches[0]` 导致 pin 显示成 PowerShell 源码的 bug。发布 0.2.0（`client-v0.11.1-20261223-5611a93`）。 |
| 2026-12-23 | 版本号与上游统一：`WorkbenchVersion` 从 `0.2.0` 改为 `0.11.1`，关掉 `IncludeSourceRevisionInInformationalVersion` 去掉 `+<sha>` 后缀；关于页的发布链接改指 releases 列表（原链接拼 `v<version>` 会 404）。 |
| 2026-12-23 | 移植例行任务后端（`e4a8e22`）：`Routine.cs`（once/daily/interval/cron 调度计算）、`routine_runs` 表、`RoutineScheduler`（定时器、到点执行、命令输出交给会话）、`/api/routines` 路由。前端 `routines/` 与 `RoutinesTab` 原有界面现在有真实数据。C# 测试 42 项通过（含 11 项例行任务测试），隔离实例实测命令运行与每分钟自动触发。 |
| 2026-12-23 | 移植边栏对话（`9942a7a`）：`SideChats.cs`、`/api/sessions/{parent}/side-chats`（GET/POST）与 `/api/side-chats/{id}[/history|/live|/events|/send|/interrupt|/reply|/close]`。每条边栏对话是一个独立会话（继承父会话的 agent 与目录），用 settings 标记 `side.parent.*` 并从侧栏列表与主事件流中过滤；引擎命名会话后保持原 id。C# 测试 49 项通过，隔离实例用真实 Claude 引擎完成一轮边栏提问（user → turn_started → native → idle）。 |
| 2026-12-23 | 移植助手目录与安装（`7d95728`）：`Catalogs.cs`（目录源、git clone/fetch、assistant.toml 顶层字段、定义文件过滤）、`/api/assistants/catalogs` GET/PUT、`/api/assistants/catalog?url=`、`/api/assistants/install`。`Agents.Home` 支持 `AGENT_WORKBENCH_HOME` 覆盖，测试不碰真实用户目录。C# 测试 54 项通过；隔离实例从默认目录列出 7 个助手并安装 `mail`（写入 assistant.toml、AGENTS.md、tools/、.agents/skills/ 等），重复安装与非法目录名正确返回 400。 |
| 2026-12-23 | 移植助手登录（`8527029`）：`Logins.cs` 启动 CLI 自己的登录（codex `--device-auth`、agy `acp --login`、claude `auth login`），从输出里读登录链接与设备码，把粘贴的验证码写到 CLI 的 stdin，10 分钟超时、可取消。路由 `GET/POST/DELETE /api/agents/{id}/login`、`POST /api/agents/{id}/login/code`；`agents/setup` 在有登录进行时附带 `login` 状态。C# 测试 59 项通过；隔离实例实测 claude 登录进入 `waiting` 并给出 oauth 链接与 `needsCode`，提交验证码进入 `verifying`，取消后回到 `none`。 |
| 2026-12-23 | 移植远程访问（`730b75a`）：`Remote.cs`（本机判定、私网地址规则、配对码/密码登录、会话 cookie、失败次数限制、登出其他设备），`GET /api/auth/status`、`POST /api/login`、`GET /api/settings/secrets`、`settings` PUT 保存用户名密码、`signout-others`。`--listen 0.0.0.0:PORT` 有 URL ACL 时绑定 `http://+:PORT/`，否则回退回环并提示。C# 测试 65 项通过；隔离实例验证 off/pairing 模式、错误码 401、正确码 200+Set-Cookie、localSignin 开启后无 cookie 401、带 cookie 200。**注意**：对外监听需要管理员执行 `netsh http add urlacl url=http://+:PORT/ user=Everyone`（当前会话非管理员，实测回退到回环）。 |
| 2026-12-23 | 修助手重复（`fd2ae30`）：上游只有一个 Moss（`main` 目录，`mainName = "Moss"`），`sortAssistants` 把它排最前。Windows 库里出现两条 Moss（`main` 与 `catalog`），原因是 `Assistants.Patch`/`GET /api/assistants/{dir}` 对未知目录会 `Ensure` 凭空建记录；`catalog` 那条就是一次 `PATCH /api/assistants/catalog` 留下的。修复：`All()` 始终保留 `main` 且排第一；`Patch` 与 GET 对未知目录不再创建（404）；实现 `POST /api/assistants`（校验名称/目录/agent/sessions、拒绝重复目录与重复名称）；安装目录助手前先 `Ensure`。备份真实库到 `%LOCALAPPDATA%\AgentWorkbench\backup-20261223-191818` 后删除遗留的 `assistant.catalog` 记录。C# 测试 69 项通过；隔离实例与真实客户端均验证只剩一个 Moss。 |
| 2026-12-23 | 补完目录安装的更新/锁文件/变更跟踪（`2c84a7b`）：`CatalogLock` 读写与上游同形的 `assistants.lock.toml`（catalog/path/commit/files 摘要）；`Install` 写入锁条目；`CatalogUpdate.Run` 计算并应用更新（update/add/delete/same/kept/conflict/merge，本地改动用 `git merge-file` 三方合并，冲突时把 base/theirs 存到数据目录 `merges/`，`choices` 可选 theirs 或 mine），目录在计划后又有新提交时拒绝应用；`POST /api/assistants/{dir}/update`；助手视图带 `catalog.url/path/commit/changed/missing` 与待更新；后台启动 1 分钟后及每天检查一次。C# 测试 73 项通过；隔离实例用本地 git 目录实测安装→锁文件→检查→应用→冲突（theirs）→自动合并（merge）→已最新全流程。`assistants/changes`（后台运行的变更记录）仍为空数组，待后台运行移植后接入。 |
| 2026-12-23 | 移植子代理的 Claude 部分（`9dccb23`）：`Subagents.cs` 用 `agent-*.meta.json` 把父会话的 Agent 调用（tool_use id）对应到子代理，读子代理自己的 `agent-*.jsonl`，把其 tool_use / tool_result 作为 `native` 事件（`parent_tool_use_id`、`uuid: sub:*`、输入与结果有界、最多 200 次调用、每页 1 MiB）附在父行之后；`ClaudeNative.History` 调用它。C# 测试 76 项通过；隔离实例用伪造的 Claude 项目目录实测 `/api/history` 返回 4 个事件，其中 `sub:s1`（tool_use）与 `sub:s2`（tool_result）的 `parent_tool_use_id=toolu_1`。Codex 子线程（`codexSubagentTail`）未做。 |
| 2026-12-23 | 移植摄取与记忆 wiki 写入（`4db507d`）：`AssistantIngest.cs` 从原生记录整理对话轮次（Claude / Codex item / agy update；排除子代理行与 tool_result 用户行），写出 `raw/sessions/<日期>-<会话短id>-<起始轮>.md` 到助手目录（密钥正则脱敏：sk-/ghp_/AKIA/JWT/Bearer/URL 凭据/`password=` 赋值），在 `assistant_changes` 表记一条 ingest 变更，用助手自己的 agent 在助手目录起会话并发送 ingest 提示词；会话空闲后变更置 `done` 并写入进度 `assistant:ingested:<session>`。路由：`POST /api/assistants/{dir}/memory` → `{started}`、`GET /api/assistants/changes`、`POST /api/assistants/changes/{id}/retry`（undo 返回 400，本客户端不做 git 撤销）。C# 测试 80 项通过；隔离实例实测：memory=state 时 400「does not keep the wiki」、无会话时 400「no ongoing conversation」、有会话时写出脱敏记录、变更 `done`、再调返回 `started:false`。 |
| 2026-12-23 | 补完子代理的 Codex 部分（`13286bf`）：`CodexRollout.cs` 把 Codex rollout 的 `event_msg` 记录转成页面读的 `item/completed`（类型 PascalCase→camelCase，`AgentMessage` 取 `text`），每个回合以 `turn/completed` 结束；`SubAgentActivity` 项之后追加子线程 rollout 的最新工具项（`workbenchChild` 记录、`FileChange` 只留路径/类型、输出裁剪 300、最多 200 项、1 MiB 预算）和 `workbench/subagent` 头（`earlier`/`more`）。`CodexNative.History` 改为按这些事件分页。C# 测试 83 项通过；隔离实例用伪造的父/子 Codex rollout 实测 `/api/history?session=codex:<parent>` 返回 6 个事件：userMessage、subAgentActivity、`workbench/subagent` 头、子线程 commandExecution、agentMessage、turn/completed。 |
| 2026-12-23 | 移植仓库克隆（`e73f126`）：`Repository.cs` 校验地址（单行、非选项、不带凭据）、未设置时 `git clone` 到助手目录、已设置时加 remote + fetch + 把本地工作存到 `before-clone-<时间>` 分支再切到远端默认分支、远端为空时推送本地、同地址返回 `already`；克隆/切换后把仓库里的助手文件夹导入为记录（本客户端助手记录在库中）。`LocalAgent.cs` 生成 `agent-token`（数据目录），本地代理请求需本机地址、无代理头、`X-Workbench-Agent` 令牌；`POST /api/local/assistants/clone` 是第一条本地代理路由。C# 测试 86 项通过；隔离实例实测：无令牌/错令牌 403、全新克隆（branch=main，assistants=[Moss,Demo] 并导入记录）、重复克隆 `already:true`、不同地址 400、带凭据地址 400、已设置场景保留 `before-clone-20261223-202043` 并切到 main、空远端 `pushed:true` 且远端得到 `notes/a.md`。 |
| 2026-12-23 | 移植模型/选项探测（`95047d1`）：`Probe.cs` 对 Codex 起 `codex app-server` 走 JSON-RPC（`initialize` → `model/list` → `permissionProfile/list` → `collaborationMode/list`），对 Claude 起 `claude -p --input-format stream-json --output-format stream-json --verbose` 发 `control_request`（`initialize` 返回 `models`/`commands`），20 秒截止、用完杀进程、结果缓存 5 分钟；`GET /api/agents/{agent}/capabilities?cwd=` 对 codex/claude 返回探测结果，CLI 问不到时回退到 `CcSwitch.Capabilities`（静态表 + CC Switch 供应商）。C# 测试 86 项通过；隔离实例实测：codex 12 个模型 / 3 个权限 / 2 个模式（1.7 秒），claude 5 个模型 / 221 个命令 / 5 个权限 / 2 个模式（1.4 秒），二次调用命中缓存，agy 回退到静态表。agy 的模型探测（ACP）、usage 配额与 defaults/skills 未做。 |
| 2026-12-23 | 补完探测（`982b98a`）：agy `models` 输出解析（`ParseAgyModels`：efforts 归到基础 id、首行默认、按 low→max 排序）、agy 权限/模式/`settings.json` 默认值；Codex `config/read` 默认值（`codexDefaults`）与 `skills/list` 启用技能；Claude `settings.json` 默认值（model/effortLevel/fastMode/permissions.defaultMode）与 init 行的 skills/terminal 命令；三家 usage 配额（Codex `account/rateLimits/read`、Claude `get_usage`、agy `usage --json`）经 `GET /api/agents/{agent}/usage[?refresh=1]` 返回，缓存 1 分钟，CLI 的错误信息进 `usageError`。C# 测试 90 项通过；隔离实例实测：codex 12 模型/285 技能/默认 gpt-5.6-terra high，claude 5 模型/221 命令/186 技能/4 终端命令，claude usage 返回真实 `session.total_cost_usd` 等，codex/agy usage 因隔离 home 未登录返回各自的认证错误信息。 |
| 2026-12-23 | 移植助手后台运行（`1b78644`）：`Background.cs` —— 后台前言（无人应答，只改自己的 `state/`、`drafts/`、`log.md` 与共享 wiki，结尾 `Summary:` 行）；`Finish` 在助手仓库（git）里把本次允许范围内的改动（含 ingest 刚写的 `raw/sessions/…md`）提交为 `<kind>: <title>` 并把 commit/files 写回变更，范围外的改动还原（已跟踪文件 checkout、新增文件删除）并列入 `blocked`，出错置 `failed`；`Undo` 用 `git revert` 撤销变更提交并在其文件有未提交改动时拒绝；`EndOpen` 把重启遗留的 `running` 变更置 `failed`。ingest 两个 watcher（`IngestNow`/`Retry`）改为以 `Background.Finish` 收尾并发送前言；`POST /api/assistants/changes/{id}/undo` 由拒绝改为调用 `Undo`。C# 测试 96 项通过（新增 6 项后台测试）；隔离实例 + 助手目录 git 仓库实测：`memory` POST → 写出记录 → 变更 `done`、commit `ingest: Wiki chat`（files 含记录）→ `undo` → `status: undone`、`reverted: de53717…`、记录被 revert 删除、工作区干净、进度已写入；范围外改动被还原见单测（`mail/AGENTS.md` 恢复、`new-file.txt` 删除、列入 `blocked`、状态 `failed`）。 |
| 2026-12-24 | 补完后台运行的启动与提交（`02c4adc`）：`Background.RunAgent` 起一次 CLI 而不起可见会话——Claude 仅 `--tools Read,Edit,Write,Glob,Grep` 且无 MCP（`Known`：解析 stream-json 里 Edit/Write 的 file_path 跟踪写文件）、Codex `exec --ephemeral --sandbox workspace-write`（无网络）、agy `--print=… --output-format json --mode accept-edits --sandbox`；`Background.Run` 先 `SnapshotOutside` 快照本次不得改动的文件、跑 agent、再由 `Finish` 只提交它自己的写、还原越界改动。**修复**：ingest 记录（source）现在始终提交，即使运行失败也 `commit` 保留记录、可 undo（对齐上游 failed 也 commit）；`RoutineTarget` 增加 `Background`，例行任务指定助手后台运行时走同一路径并回报摘要；变更保存通过 `Background.OnChange` 发 `assistant` 事件通知页面。C# 测试 98 项通过（新增 claimed/snapshot 两项）；隔离实例实测：claude 后台失败（本机 API 403）时记录仍被提交（commit `ingest: Wiki chat`、files 含 `raw/sessions/…md`），`undo` → `undone`、`reverted`、记录被删、工作区干净。 |
| 2026-12-24 | 移植通道/队列（`403d5b0`）：`Lane.cs`（Manager partial）——助手车道一次只放一个例行任务，`TakeLane` 忙时记 `held`、否则 `sent`；`DispatchLane` 车道空后放最老的 held 并把同一 routine 的其它 held 合并进去（`MergeRuns`/`JoinOutputs`：每份输出带各自运行时间、按 4 KiB 交接额裁剪）；`HoldLane` 是 ingest 的占用、结束时释放。`RoutineRun` 增加 `assistant/sent/merged/mergedInto`；`Store.LaneRuns` 按助手+状态列出；`RoutineScheduler` 发助手前 `TakeLane`、运行终结（done/failed/skipped）时 `LaneFreed`、held 经 `LaneDeliver` 重新派发；ingest 前后 `HoldLane`/释放。C# 测试 103 项通过（新增 5 项 lane 测试）；隔离实例实测两个 assistant 例行任务同时触发：第一个 `sent`、第二个 `held`，车道串行正确。未做：`tickLanes` 的 laneQuiet（2 分钟）回收失联会话、`ApproveWaiting`/`StartHeld`/`dismissHeld`（审批与手动放行/驳回 held）。 |
| 2026-12-24 | 补完通道/队列（`e82322c`）：`TickLanes`（每分钟调度时跑）把 `sent` 超过 2 分钟且会话已失联或终结（sleeping/stopped/error/idle）的 run 置 `done` 并释放车道，让下一个 held 走；启动时对有 held 的助手各派发一次（重启后 held 不丢）。`StartHeld`（held→sent 立即派发）/`DismissHeld`（held→skipped）经 `POST /api/routines/{id}/runs/{run}/start|dismiss` 暴露；`ApproveRun`/`ApproveWaiting` 不适用（Windows 无 waiting 状态）。例行消息加 `[Routine: name]` 首行（名字里的 `]` 中和为 `)`）与 `reportNote`（非后台运行）。`Store.GetRun`/`RunsWithStatus` 新增。C# 测试 107 项通过（新增 StartHeld/DismissHeld/非 held 拒绝/RoutineText 四项）；隔离实例实测三个 assistant 例行任务：A `done`、B 被 held 后经 `start` 放行 `done`、C 被 held 后经 `dismiss` → `skipped`「dismissed: nothing was sent」。 |
| 2026-12-24 | 移植例行任务的 waiting 审批（`ec528d2`）：`Routine` 加 `approve`/`preview`；命令有输出且 `approve` 时 run 记 `waiting`（`notify`）不发送；`ApproveRun` 批准（`handOff(message, output)` 发送）或驳回（`skipped`「dismissed: nothing was sent」），held 驳回走 `DismissHeld`；`ApproveWaiting` 批量（批准时把多个 waiting 合并进最老的 `JoinOutputs`，其余 `merged`；驳回全 `skipped`）。列表带 `waiting[]`、`held[]`（含 `behind`/`behindSession`）、`assistantOff`、`approve`、`preview`；`GET /api/routines/{id}/preview[?file=]` 读预览文件（只在命令目录内、链接文件只 `.md`、1 MiB 截断）。常驻批准 `Approvals.cs`：`shared/approvals.toml` 的 routine 规则 + 命令首行 `auto-approve` 标记让 file 例行任务自动放行。`POST /api/routines/{id}/seen` 标记报告已读。路由：`runs/{run}/approve|dismiss` → `ApproveRun`，`{id}/approve|dismiss` → `ApproveWaiting`。C# 测试 119 项通过（新增 8 项审批测试 + 4 项常驻批准测试）；隔离实例实测：`approve:true` routine run → `waiting`，`dismiss` → `skipped`，`approve` → `sent`→会话→`done`，`preview` 返回文件文本、越界 `../` 被拒（400）。 |
| 2026-12-24 | 移植本地代理（`d342258`）：`/api/local/*` 全路由——`routines`（GET/POST/DELETE，agent 例行任务只发消息、至少每 15 分钟、每个 caller 最多 20 个启用、只能删 agent 自己建的）、`sessions`（POST，只有助手会话可发起新会话，首条消息带 `[From another session: …]` 标签）、`assistants`（POST 新建 / `memory` / `clone` / `install` / `update` / `reload` / `catalog`）、`targets`、`memory`。`server.json`（pid/listen/version/mode/token）启动时写入、退出时删除；引擎进程环境带 `AGENT_WORKBENCH_BIN`/`AGENT_WORKBENCH_DATA_DIR`/`AGENT_WORKBENCH_SESSION`。`AgentCli.cs`：`agent-workbench routine add|list|rm`、`session new`、`assistant new|memory|clone|install|update|reload|catalog`、`targets`、`memory`，读 `server.json` 与 `agent-token` 调本地 API。C# 测试 126 项通过（新增 7 项 `AgentRoutesTests`）；隔离实例实测：`server.json` 与 `agent-token` 写入；CLI `routine add` 成功（`createdBy: agent:cli`）、`every 5m` 被拒「at least 15 minutes」、`routine list`、`routine rm`、`targets`、`assistant reload`、`assistant memory`（非 wiki 报错）、`session new`（非助手会话被拒）。修复：CLI 对回环地址改用 `localhost`（http.sys 只认注册的前缀，`127.0.0.1` 返回 400 Invalid Hostname）。未做：`messages/*`（agent 间消息/信箱）、`assistant send`、`approvals/log`、`approvals/suggest`。 |
| 2026-12-24 | 补完本地代理（`e3b2a34`）：`AgentMessages.cs` —— agent 间消息：`agent_messages` 表；`POST /api/local/messages`（ask：助手或会话，助手无会话时新建会话，带 `[From another session: … · message <id>]` 头与回复提示）、`GET /api/local/messages/{id}`、`POST /api/local/messages/{id}/reply`（`answered`，后续回复追加到 `reply`，回复以 `[Reply from …]` 发回发送方会话）、`POST /api/local/assistants/{dir}/send`；`approvals/log` 与 `approvals/suggest` 返回空（本客户端不保留审批日志）。限制：每个会话 10 分钟最多 30 条消息、深度 4、轮次 20、树 60。CLI：`ask TARGET TEXT [--new] [--wait]`、`reply MESSAGE-ID TEXT`、`sessions [--all]`、`assistant send ASSISTANT TEXT`。C# 测试 133 项通过（新增 7 项 `AgentMessagesTests`）；隔离实例实测：`ask mail "check the mail"` → 新建会话 `toSession`、`state: sent`、`status: working`；以该会话为 caller `reply m-… "done, nothing new"` → `answered`、`reply` 与 `outgoing` 正确；`assistant send mail …` 返回 `{id}`；`sessions`、`approvals/log`（`[]`）、`approvals/suggest`（`{rules:[],toml:""}`）正常。简化：未做 follow-up（同一发送方再次发给同一助手沿用其会话）、steer 进运行中回合、接收方空闲未回复时自动转发其末段回复（`messageFallbackLoop`）、信箱（mailbox）与无网络沙箱回退。 |
| 2026-12-24 | 补全 agent 消息生命周期（`6a6ba99`）：`Queued.Tag` 与 `Runtime.TurnTag`/`SteeredTags`，`Send(..., tag)` 在开始回合或 steer 时调用 `MessageStarted`（`msg:<id>` → working，`rep:<id>` → delivered）；`EndTurn` 按 tag 收集本回合处理的消息并 `NoteLastWords`；队列移除/会话停止 `EndTagged`（未送达通知发送方 / 回复标 undeliverable）；`MessageFallback` 每 20 秒扫一次，接收方空闲 1 分钟未回复则 `ForwardLastWords`（自动标记）；`RecoverMessages` 启动时重发排队与未送达的回复、给正在处理的消息记重启说明；`FollowUp`（同一发送方再发给 per-task 助手沿用上次会话，`--new` 另起）；`AgentTargets` 完整字段（detail/agent/status/updated，仅启用的助手）；返回 `state`（steered/queued/sent）与 `continued`/`started`。C# 测试 133 项通过。仍缺：`mailbox`（`local_mailbox.go`）与无网络沙箱回退、continuous 助手的主题（`assistantTopicNow`）——Windows 未实现 continuous 话题。 |
| 2026-12-24 | 补完 continuous 助手话题与信箱：`AssistantTopics.cs` —— 话题状态（`current`/`previous` ≤50/`rotateNext`）存 `assistant:<dir>`；话题日 04:00 起算；`CurrentTopic` 在休息态且（`rotateNext` 或 `updated < 话题日`）时轮换；`NewTopic` 把旧的移入 `previous` 并对 wiki 助手触发摄取；`TopicMoved` 跟随会话 id 变成原生 id；`TopicNow`/`Open`/`NewTopicFor`/`AssistantMessage`（continuous 有话题则入队到该会话，否则新建会话并设为话题）。接线：`/api/assistants/{dir}/message|open|topic`、发给助手的 agent 消息、routine 发给 continuous 助手。`Assistants.New` 现在创建助手文件夹。`AgentMailbox.cs` —— `local_mailbox.go` 的 Windows 版：临时目录下按数据目录哈希命名的信箱文件夹，`<id>.req` 每 200ms 轮询（过期/过大清理），用请求携带的 token 走环回调同一本地 API，答复写 `<id>.res`；引擎环境带 `AGENT_WORKBENCH_MAILBOX`；CLI 在环回不可达时回退到信箱。C# 测试 140 项通过（新增 7 项 `AssistantTopicsTests`）；隔离实例实测：`POST /api/assistants` 建 continuous 助手并建目录 → `message` 建会话 → 会话 id 变为原生 `claude:…`（`TopicMoved` 生效）→ 第二条 `message` 进同一会话 → `/open` 返回该会话 → `/topic` 后 `/open` 返回 `fresh:true` 与 `previous`；信箱投递 `.req` → `.res` 返回 200 与 targets 列表。仍未做：`assistantTurnEnded`（上下文占比 ≥60% 标记 `rotateNext`）与助手从 per-task 切到 continuous 时自动开新话题。 |
| 2026-12-24 | 对齐 `assistantTurnEnded` 与切换 continuous（`c2b8888`）：`Runtime.ContextUsed`/`ContextWindow` —— Claude 回复的 `message.usage`（input + cache read + cache write，跳过 `<synthetic>` 与子代理回复）给出上下文用量，`result` 的 `modelUsage` 给出窗口（按模型记入 store 的 `context-window:<model>`）；Codex 的 `thread/tokenUsage/updated` 给出两者。`EndTurn` 调 `AssistantTopics.TurnEnded`：占比 ≥60% 时把该目录下 continuous 助手的 `RotateNext` 置 true，下一条消息开新话题。`Assistants.Patch` 把 `sessions` 切到 `continuous` 时调 `NewTopic`（旧的移入 `previous`）。测试 142 项通过（新增 2 项：上下文超限标记轮换、切到 continuous 开新话题）；`AssistantTopicsTests` 加入 `wiki-home` collection（`AGENT_WORKBENCH_HOME` 是进程级的，不能与 `WarmTests`/`WikiTests` 并行）。 |
| 2026-12-24 | 预览服务（对齐 `preview.go`/`files.go`）：`Preview.cs` —— `Previews.Create` 支持 `file`（页面从会话目录提供；文件在会话目录外时从其所在目录提供）、`service` 附着（回环 http 目标）与托管（`command`+`port`，启动 cmd 进程、日志写 `data\previews\<id>.log`、等待端口 10s、DELETE 时杀进程树）；`POST /api/previews` → `{preview, grant}`，`GET /api/previews` 列出现有预览，`POST /api/previews/{id}/authorize` 发新 grant，`DELETE /api/previews/{id}` 停止并移除。`/__preview/{id}/__authorize` 表单校验一次性 grant 后设 `preview_access` cookie 并 303 到 entry；其余路径要求 cookie；文件带沙箱 CSP（iframe 中的 HTML 注入导航脚本）；服务经 HttpClient 代理（丢弃 Cookie/Origin/Set-Cookie）。文件预览另有 `fileUrl`（工作台地址下 `/__files/{grant}/{path}`，独立可复用 grant，前端追加 `?r=` 不影响）。`mayServe`：根目录含 home 或数据目录时只提供文件自身及其目录下的内容。Windows 适配：`p-<id>.agent.localhost` 前缀需 URL ACL，改用同源路径 `/__preview/{id}/`（前端 `previewMode` 判为 origin 模式，grant 表单照常提交）。冒烟：文件预览未授权 401、fileUrl 200 返回 HTML 带沙箱 CSP、`?r=1` 仍 200、authorize 303 + Set-Cookie、grant 复用 401、GET 列表 1、DELETE 成功；service 附着代理 200、非回环目标被拒、托管命令（`py -3 -m http.server`）启动并代理 200、DELETE 后端口关闭。C# 测试 142 项通过（预览未加单测）。未做：预览标签 `preview-tabs` 路由、`preview_nav` 的完整协议（仅注入简单导航脚本）、预览的 `textfile` 编辑已有旧实现。 |
| 2026-12-24 | 预览服务补全（对标 `preview_tabs.go`/`textfile.go`/`files.go`/`preview_nav.go`/`store_previews.go`）：`PreviewTabs.cs` + `preview_tabs`/`file_previews` 表；`GET/PUT /api/sessions/{id}/preview-tabs`（校验：文件/服务最多 6 个、终端另算最多 16、终端 id 48 hex 或 Windows `t`+32hex、服务需回环 http 或 command+port；回填 `stamp`/`missing`/`running`/`code`）。`/api/text` 完整版：GET 读会话文件（UTF-8、无 NUL、≤1 MiB）带 `stamp`（`size:ticks`）；PUT 原地写、stamp 不符 409 `{error:"changed",stamp}`、超限 413、非文本 415、只读 403。文件预览为 store 行（同文件同 id、会话目录外文件从自身目录提供、`Text`=editableText）；`fileUrl` 按响应签发 12h 可复用 grant（`/__files/<tok>/<entry>`）。导航脚本为 Go 的 `previewNavScript`：仅 iframe（`Sec-Fetch-Dest` 空/iframe/frame）、≤8 MiB、无扩展名时嗅探、XHTML 不注入、`ETag` 加 `-nav`、`Vary: Sec-Fetch-Dest`；代理的 HTML 同样注入，并把根相对链接与 `Location` 改写到 `/__preview/<id>/` 下。服务 target 必须显式端口；`Json.Num` 兼容 int 节点。C# 测试 150 项通过（新增 8 项 `PreviewTests`）；冒烟：文本 GET/PUT（409→200→新文本）、preview-tabs PUT/GET（4 个 tab：stamp/missing/running/missing）、非回环服务被拒、同文件二次打开同 id、两次 fileUrl 不同（按响应签发）、iframe 请求带脚本与 `-nav` ETag、非 iframe 不带、旧 fileUrl 仍有效、authorize 303 + Set-Cookie、服务代理 iframe 注入脚本且 `href="/a.html"` 改写为 `/__preview/<id>/a.html`、标签 `running` 随 DELETE 变空。仍属 Windows 适配差异：预览走同源 `/__preview/<id>/` 路径而非 `p-<id>.agent.localhost` 子域（非管理员无法注册该主机前缀），故增加根相对链接改写；`mayServe`/`holdsPrivate` 按 Go 逻辑移植。 |
| 2026-12-24 | 方案 A：预览独立 origin（`Server.cs`/`Preview.cs`/`Program.cs`）。注册端口 URL ACL 后（`AgentWorkbench.exe install --urlacl` → 提权 `netsh http add urlacl url=http://+:PORT/ user=Everyone`；`uninstall --urlacl` 删除），监听器改用通配前缀 `http://+:PORT/`（`wildcard`），`Handle` 在 `remote.Allowed` 之前按 Host 路由：`p-<id>.<page host>:<port>` → `Previews.Serve`，`frame-ancestors` 用页面 host。预览 URL 变为 `http://p-<id>.<page host>:<port>`（`Previews.UrlFor`，`SubdomainOrigins`），cookie `Path=/`，authorize 303 重定向到该 origin 的 `Entry`——与 Go 一致：独立 origin、无根相对链接改写、`pushState` 导航原样。无 ACL 时 `Start` 回退到 localhost，预览仍走 `/__preview/<id>/`（原行为）。C# 测试 152 项通过（新增 `UrlFor` 两种模式、`TryPreviewHost` 解析）。冒烟（非管理员、无 ACL 回退路径）：`preview.url=http://localhost:18020/__preview/<id>`、未授权 401、`fileUrl` 200 带导航脚本、`/__authorize` 303。说明：本机非管理员，`install --urlacl` 的提权注册与通配分支未实测（逻辑已编译通过并由 `TryPreviewHost`/`UrlFor` 单测覆盖）。 |
| 2026-12-24 | Kestrel 替换 HttpListener（`1dc05b3`）：`Http.cs` 适配层（`HttpReq`/`HttpRes`/`HttpCtx`/`CookieJar`/`ResHeaders`/`WsAccept`）包住 Kestrel `HttpContext`，处理器签名由 `HttpListener*` 机械替换为适配类型（`Server.cs`/`Remote.cs`/`Preview.cs`/`LocalAgent.cs`）；csproj 加 `FrameworkReference Microsoft.AspNetCore.App`。`Server` 改为 `WebApplication.CreateSlimBuilder()` + `UseWebSockets()` + `Run(ctx => Handle(new HttpCtx(ctx)))`，回环用 `ListenLocalhost(port)`、远端访问用 `ListenAnyIP(port)`；`wildcard=true` 恒成立、`Previews.SubdomainOrigins=true`；SSE 的 `SendChunked` 清空 ContentLength；`while (listener.IsListening)` 改为 `while (!stop.IsCancellationRequested)`；`Dispose` 停 Kestrel。修正：`holdsPrivate` 按 Go 语义（目录是/包含 home 或数据目录）；代理仅在路径模式下改写根相对链接。`--urlacl` 不再提示（Kestrel 不需要）。C# 测试 152 项通过；冒烟（隔离实例，非管理员、无 URL ACL）：Kestrel 启动，`Host: agent.localhost:18021` 与 `localhost:18021` 都 200，`Host: evil.com` 403；文件预览 `preview.url=http://p-<id>.agent.localhost:18021`，未授权 401，`/__authorize` → 303 `Location: /a.html` + `Set-Cookie preview_access=…; Path=/`，带 cookie `GET /a.html` 200，子目录文件 200，越界 404，iframe 请求注入导航脚本；服务预览子域 origin 代理 200，根相对链接不再被改写，iframe 注入导航脚本。 |
| 2026-12-24 | 合并上游 v0.13.0 的 `web/`（`ef1fdc5`）：以上游 `origin/main`（v0.13.0）为基准、保留 Windows i18n 的三方合并。新增 17 个上游文件（`ContinueToggle`、`Choice`、`slassgear-vi` 动效集、`lib/base`、`preview/frameHistory`、`dsh`/`knowledge` 测试等）；8 个只有上游改的文件与 `preview/terminal.ts`（base 路径支持）取上游；39 个冲突文件逐个解决（Logo → slassgear-vi、DetailToggles → 三档 `Choice`、AgentIcon 新网格、AboutTab 铭牌 + i18n 保留、UsageTab dsh 余额 + i18n、AgentsTab/AssistantSettings/SetUpDialog 保留 AgentPicker 与 `tr()`、Sidebar/FolderDialog 保留 fork 的 opencode 支持等）。补 i18n 新键：`work.thoughtFor`、`transcript.tool.asked`、`usage.dshBalanceOnly`。类型修正：`lib/agents.ts`（`Tr` 类型、`agentIds` 断言、`deletable/archivable` 改 `string[]`、`sameSetup` 断言）、SidePanel `details` 传递、AgentIcon `DSH_ICON` 导出并前置、Sidebar `wikiOpen` 可选。验证：`tsc -b` 0 错误；`vite build` 成功（dist 已更新）；`vitest` 663 通过 / 10 失败（6 个文件：attention、AgentIcon、warm、side/status、knowledge、dsh transcript——i18n 默认语言与上游英文断言、dsh transcript 还原逻辑尚未对齐）。 |
| 2026-12-24 | 修完 web v0.13.0 合并后的 10 个失败测试（`45c98ab`）：attention/side-status 测试改用上游期望（`agentLabel` 短名）；`startingVerb` 对任意 agent 走 `composer.status.startingAgent`（含 dsh）；`AgentIcon` 的 `DSH_ICON` 换成上游鲸鱼版（墨迹 1..14）；Knowledge 区段改为上游逻辑（`assistantsReady && !model.searching` 才渲染，无 Moss 时显示「Set up Moss」并点击去设置），`lib/assistants.ts` 补 `mossIn`，新增 i18n 键 `sidebar.wikiSetUpTitle`、`sidebar.setUpName`；reducer 把 dsh 改走 `applyAgy`（ACP 形状），codebuddy 仍在 Claude 读取路径。验证：`tsc` 0 错误、`vite build` 通过、`vitest` **673/673 全通过**。 |
| 2026-12-24 | C# 后端补齐 v0.13.0 偏好（`bba7bbd`）：`/api/preferences` 返回 `continueAfterUpdate` + `assistantDetail`/`sessionDetail`（`replies`/`messages`/`everything`，默认 `messages`，未知值读作 `messages`）；PATCH 先校验三档值（非法 400 `unknown level of detail "x"`）再保存，去掉旧布尔 `assistantDetails`/`sessionDetails`。隔离实例冒烟：GET 新字段、PATCH 有效值 200 且持久化、非法值 400。`dotnet build` 通过、C# 测试 152/152。**发现前端已把 dsh 改走 `applyAgy`（ACP 形状），而 C# 的 DSH 仍是旧 headless 适配器（发 Claude 形状事件）→ dsh 会话显示会不对，需移植上游 DSH ACP（约 3200 行 Go）**。 |
| 2026-12-24 | 核对 v0.13.0 四个小项在 C# 的对应情况并写 DSH ACP 规划（`DSH-ACP-PLAN.md`）：`0119e6f`（agy side 20s 超时）与 `40037ab`（agy 完整 transcript）是 Go 专属（C# 无 20s rpc 超时、无 agy transcript 读取器）→ 不适用；`82fde1f`（approvals Windows 根路径）→ 并入 DSH M6；`c6c7a97`（dsh 余额金额）web 部分已在 `quota.ts`，数据源并入 DSH M4。规划：M0 准备（版本检查/overlay/bridge.mjs 内嵌）→ M1 DshConn 帧协议与 JSON-RPC → M2 DshEvents 投影（`dsh.test.ts` 为契约）→ M3 DshNative 记录读取 → M4 DshEngine（选项/goal/余额/审批）→ M5 side/background/archive/subagents → M6 收尾；上游 `4d8a714` 约 3200 行 Go + 109 行 bridge.mjs，粗估 8–11 天。 |
| 2026-12-24 | **DSH ACP 移植 M0 完成**：新增 `DshBridge.cs`（内嵌上游 `dsh/bridge.mjs` 原文，3266 字节）；`Dsh.cs` 的 `DshCli` 增加 `Version`（解析 `dsh --version`，0.3.0-rc.4+ 为支持）、`FileUrl`（`C:\x` → `file:///C:/x`，路径转义）、`Overlay`（`- insert: magi-dock-bridge` + 禁用 webserver/web-runtime/client-hmr/config-editor + storage-json root）、`Patch(dataDir)`（原子写入 `<dataDir>/dsh/bridge.mjs` 与 `patch.yml`）、`WebArgs`（`--profile web --patch <patch>`）；新增 `tests/.../DshPatchTests.cs`（10 项）。验证：`dotnet test` **162/162 通过**（含新 10 项）。下一步 M1 `DshConn` 帧协议 + JSON-RPC。 |
| 2026-12-24 | **DSH ACP 移植 M2 完成（事件投影，M1 的前置）**：新增 `DshEvents.cs`——`DshShown`、`DshTranscript`（`Show` 把 dsh 事件投影为 ACP `session/update`：user/assistant 消息块、tool_call/tool_call_update（含 exitCode、declined、diff、image、childSession）、`exit_plan_mode`→`plan_proposal`、`todo_write` 隐藏、`todo/write`→`plan`、command/run|done、compaction、turn/end 的 notice、subagent/catalog 关联）、`DshEvents` 静态辅助（ToolName、Arguments、Output 去包装、ExitCode、Failure、GoalControl、State、Live、Slim）。测试：`tests/.../DshEventsTests.cs` 3 项，用上游 `testdata/dsh/*.jsonl`（已复制进测试项目并 `<Content CopyToOutputDirectory>`）断言投影形状。`dotnet test` **165/165 通过**。下一步 M1 `DshConn`（依赖已就绪的 DshTranscript）。 |
| 2026-12-24 | **DSH ACP 移植 M1 完成（`DshConn`，尚未接入 Manager）**：新增 `src/AgentWorkbench/DshConn.cs`（上游 `dsh_conn.go` 移植）——`DshConn(input, output)`：`Call`/`Answer`/`Input`（initialize、session/new|resume|fork|prompt|cancel|command|set_model|set_permissions|rename、models/catalog、permissionPresets/catalog、account/getState|getBalance、commands/list|execute、skills/list、side/open|prompt|cancel|close、job/kill|output、subagent/stop）、`Receive`/`Frame`（ready→`$events`、call 应答、end、output:/child:/side: 流、`dsh/lost`）、`Followed`/`Stream`/`Happened`（snapshot、assistant-stream start|chunk|end→`reply_dropped`、turn/start|end→`dsh/turn`、assistant/message usage 累加、tool/call|result、subagent/catalog→`dsh/child`）、`Event`/`Asked`/`Release`/`Reply`（waterfall 审批 `session/request_permission`（held 直到 tool/call 已知，`AskWait` 500ms 超时释放）、`user-questions/request`→`dsh/questions` 或 `plan-review`→`dsh/plan`、cancel→`dsh/resolved`、回复 `$events/result`）、`ChildFollowed`/`ChildLine`、`Usage`、`ToolKind` 及 `DshSide`/`DshCall`/`DshJobOutput`/`DshAttempt`/`DshAsk`。测试：`tests/.../DshConnTests.cs` 5 项（initialize/ready、session/new→snapshot、turn 流与 reply_dropped、审批与回复、plan-review）。`dotnet test` **170/170 通过**。下一步 M3 `DshNative`（记录读取）与 M4 `DshEngine` + 接入 `Manager`。 |
