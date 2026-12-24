# 通用工作流看板

独立工具仓（**不进** QE 工作台 / PQE 问题平台产品仓）。

## 目标

- **中文只读看板**：按字段驱动展示多仓 GitHub Issue
- **多仓**：通过 `repos.yaml` 配置若干仓库
- **工作流标签**：按 `wf:*` label 过滤 Issue，自动刷新
- **只读**：本仓不做 Issue 写回、不替代产品仓；开发默认本机 Claude Code（cc-switch→shokzai），CloudAgent 仅故障/隔离备用，DSH 仅明示时用
- **原生桌面壳**：`desktop-win/`（WPF）单托盘 + 贴边状态条 + 合并主窗口，进程内直连 `Core`

## 架构

本仓当前包含：

1. **.NET 10 Core**（`Core/`）：看板聚合、花费/网关、DPAPI 密钥、本机服务引擎与 CLI 分发。桌面端进程内直连，不再依赖 Node 或 3000 端口。
2. **桌面壳**（`desktop-win/`）：单一 WPF 进程。1 个托盘、1 个贴边状态条；点击贴边条打开「工作流详细看板 + 端口服务面板」合并主窗口。关窗藏托盘；托盘退出**绝不停止**本机服务。
3. **旧 Node 服务**（`server/`）：Phase 3 删除前仍保留，供旧测试使用。桌面端不再拉起它。

> 技术选型说明：壳优先选 **WinUI 3**，但本机无 Windows App SDK / Windows Kits，无法脚手架编译；故当前实现为 **WPF**（`net10.0-windows`，模板可直接构建）。贴边/布局逻辑与数据模型均与 UI 框架解耦，后续可在 WinUI 3 环境迁移。

## 启动

### 1) Node 服务

```bash
# 配置 token（二选一，推荐 GITHUB_TOKEN）
cp .env.example .env
# 编辑 .env 填入 GITHUB_TOKEN；或直接在 shell 导出：
#   export GITHUB_TOKEN=ghp_xxx   (Windows 用 $env:GITHUB_TOKEN="ghp_xxx")

# 启动（零依赖，无需 npm install）
npm start            # node --env-file-if-exists=.env server/index.js
# 开发热重载：
npm run dev          # node --watch ...

# 自检
curl http://localhost:3000/api/health
```

> 未设 token 也能跑（匿名只读），但 GitHub 未认证配额仅 60 次/小时，多仓很快耗尽。
> GITHUB_TOKEN / GH_TOKEN 只被服务端环境变量读取（`server/config.js`），**绝不进入前端 / 浏览器 / 公开静态资源**。实名 token 生成：GitHub → Settings → Developer settings → Personal access tokens (classic)，勾 `repo`（私有仓）或 `public_repo`（公开仓）只读权限即可。

### 2) 桌面壳（desktop-win，WPF）

```bash
dotnet build WorkflowBoard.sln
dotnet run --project desktop-win
```

也可直接运行编译产物：`desktop-win/bin/Debug/net10.0-windows/WorkflowBoard.exe`。CLI 兼容入口：`pc.bat status|list|start|stop|restart`。

壳启动行为：

- 进程内调用 `Core` 的 `BoardService` / `CursorSpendClient` / `GatewayBalanceClient` / `SecretStore` / `ServiceRuntime`。
- `services.json` 查找顺序：`AISPACE_SERVICES_JSON` → 仓根或工作目录 `services.json` → 缺失时提示，可在维护弹窗新建或导入。
- 贴边条 5 秒刷新（防重入）；服务面板 2 秒探测；日志 1.5 秒跟踪。
- 关主窗口只隐藏；托盘「退出」只结束桌面进程，不停止本机服务。重开后按端口探测接管。

> 依赖：本机需 .NET SDK 10。桌面端不再需要 Node。

## API

| 路径 | 说明 |
|------|------|
| `GET /` | 服务概览（纯文本自检） |
| `GET /api/board` | 聚合 JSON：`{ ok, fetchedAt, total, columns: [{key,title,label,rows}] }` |
| `GET /api/health` | 健康检查：配置概览 + token 是否已设置（不含 token 本体），含 `doneClosedDays` |
| `GET /api/repos` | 当前跟踪列表（与磁盘上 `repos.yaml` 一致），含 `configPath` / `doneClosedDays` |
| `PUT /api/repos` | 合并写回 `repos.yaml` 并**热重载**；body `{ repos: [{ owner, repo, name?, id?, path? }] }` |
| `GET /api/github/repos` | 当前 token 可见的 GitHub 仓库（`?q=` 搜索、`?page=`/`?perPage=` 分页），每项带 `tracked` |
| `GET /api/cursor/spend` | Cursor Spending：`grokBotSpend`、`cursorSpend`（含云端智能体）、`totalSpend`、`spendLimit`、`percent`，以及短文案 `text`。缓存约 10 分钟。缺 token → 503；会话失效 → 401。失败不影响 `/api/board` |
| `GET /api/gateway/balances` | 公司网关每把 key 一项：`remaining` / `limit` / `used` / `percent`。缓存约 10 分钟。没有 key 时 `items: []`。响应不含 key |
| `POST /api/secrets/reload` | 仅本机。丢掉花费与网关缓存并重读 DPAPI 文件。body 被忽略，不能用来提交密钥 |

`/api/board` 每行结构：`{ id, repo, repoName, number, title, url, state, labels, wf, assignees[], updatedAt, createdAt, closedAt, task, conclusion, dataNote, linkedPRs[] }`。

`/api/cursor/spend` 成功时：`{ ok, grokBotSpend, cursorSpend, totalSpend, spendLimit, percent, text, asOf, period, cached }`。金额单位是美元；`text` 形如 `Bot $34 · Cursor $73 · 限 $601`（`spendLimit` 为空时写成 `限 —`）。`totalSpend` 是前两项之和，`percent` 是它相对 `spendLimit` 的百分比（限额缺失或为 0 时为 `null`）。`cursorSpend` 含云端智能体。数字来自 Dashboard Spending（`get-current-period-usage` + 日花费按产品汇总，必要时回退到 usage events），与 [Spending](https://cursor.com/dashboard?tab=usage) 日浮层同一口径，允许最多约 10 分钟缓存延迟。响应里**没有** `CURSOR_SESSION_TOKEN`。未配置返回 503 `{ ok:false, error, code:"missing_token" }`；上游 401 / 跳登录返回 401 `{ code:"session_expired" }`。

`/api/gateway/balances` 成功时：`{ ok, items: [{ id, name, ok, remaining, limit, used, percent }], asOf, cached }`。上游是 `GET {SHOKZAI_ORIGIN}/key/info`（默认 `https://www.shokzai.com`），请求头同时带 `Authorization: Bearer` 和 `x-api-key`，key 不进 URL。`used` 取 `info.spend`，`limit` 取 `info.max_budget`，`remaining = limit - used`，`percent = used / limit`。某一把 key 失败只让该项 `ok:false`，其它 key 照常返回。整段响应以及日志都不会出现 key 或 Cursor 会话。

`state` 如实为 `open` 或 `closed`（不再一律 `open`）；`closedAt` 仅 closed 行有值。

## 「已完成」列：补充近期 closed issue

关单后 issue 状态变为 `closed`，若只看 open，「已完成」列会随关单变空。因此看板在原有
**open + 各 `wf:*` label** 的拉取之外，对每个仓额外拉一次 `state=closed&labels=wf:done`：

- 只保留 `closed_at` 在最近 **N 天**内的 closed 项，并入 `done` 列，与 open+`wf:done` 混排。
- `N` 默认 **14**；优先级 `环境变量 DONE_CLOSED_DAYS` > `repos.yaml` 顶层 `doneClosedDays` > 14；非正整数 / 缺失一律回落 14。
- 去重：按 `id`（`<repo>#<number>`）同一 issue 只留一条，open 优先。
- 排序：`done` 列内仍按 `updatedAt` 倒序（open / closed 统一排序）。
- 其它列（`wf:backlog` / `wf:doing` / `wf:review` / `wf:blocked`）**始终只收 open**。
- 未挂 `wf:done` 的 closed issue 不会被拉取，也不会进入任何列。
- closed 侧拉取失败（限流 / 权限）只降级这一补充块，open 数据照常上板。

## wf label 约定（互斥工作流状态）

每个 open issue 至多挂一个 `wf:*` label，对应看板一列：

| label | 列 | 含义 |
|-------|----|------|
| `wf:backlog` | 待办 | 未开始 |
| `wf:doing` | 进行中 | 进行中 |
| `wf:review` | 评审中 | 等待验收 / 合并 |
| `wf:done` | 已完成 | 待观察 / 归档 |
| `wf:blocked` | 阻塞 | 有外部依赖 |

> `wf:done` 列额外收纳最近 N 天内 **closed** 且仍挂 `wf:done` 的 issue（避免关单后 done 列变空），
> 详见上文「已完成」列一节；其它列仍只收 open issue。

若一个 issue 挂了多个 `wf:*`（违反约定），看板按 `repos.yaml` 的 `columns` 顺序取第一个命中的列。无 `wf:*` 的 open issue 不进入看板。

### 增加 / 修改仓库

编辑 `repos.yaml` 的 `repos` 段（`id` / `name` / `owner` / `repo`，可选本机 `path`，`labels` 照抄五个 `wf:*`）。本仓自己也已上板（`id: workflow-board`，名称「看板本仓」）。

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

### 托盘「配置跟踪仓」（写 repos.yaml + 热重载）

不必手改 yaml，也不用重启桌面进程：

1. 右键托盘图标 → **配置跟踪仓…**（或点顶栏刷新后从托盘进入）。
2. 弹窗里搜索 `owner/repo`（或描述），多选勾选；**已跟踪的仓默认已勾选**，取消勾选即移除。
3. 点「保存」→ 壳直连 `ReposYamlStore` 合并写回并热重载。

服务端行为：

- 用 `GITHUB_TOKEN`（或 `GH_TOKEN`）拉 token 可见的仓，标出 `tracked`；**响应里不含 token**。
- **合并写回** `repos.yaml`：只重写 `repos:` 段的条目，顶层 `columns` / `doneClosedDays` / 文件头注释、以及既有仓的原文（`path`、注释）都保留；新仓套默认 `wf:backlog/doing/review/done/blocked`，`path` 留空。
- 去重键 `owner/repo`（大小写不敏感）；非法 body 返回 4xx 且不动文件；写后若解析不回原样会**回滚**。
- 写完立即**热重载**内存配置并清空聚合缓存——`/api/health` 与下一次 `/api/board` 就是新仓清单，进程不用重启。
- `PUT` 默认只允许本机调用（改的是磁盘文件）；确需远程写时设 `ALLOW_REMOTE_WRITE=true`。

> 仍可手改 `repos.yaml`：`/api/repos` 与 `/api/health` 都以磁盘为准；只是手工改完要等下一次聚合（缓存 30 秒）或点「立即刷新」。
>
> 本机 `path` 绑定不在这次范围（可留空）；看板只读 GitHub Issues，不改任何 issue。

## Issue 正文约定（在 QE / PQE 仓内维护）

卡片会解析正文的 `## 标题` 分节；`## 结论` 缺失时卡片显示「（暂无结论）」：

```markdown
## 任务
（要做什么）

## 结论
（完成结论 / 验收要点，看板展示节）

## 数据备注
（可选：数据来源 / 口径说明）
```

关联 PR：看板从正文提取——`pull/N` 链接、`closes|fixes|resolves|关联|相关|PR` + `#编号` 关键字，以及 timeline 事件里的 cross-reference（服务端可选开启）。点击卡片在 GitHub 新标签打开原 Issue。

## 短轮询刷新

- 壳端每 5 秒请求一次 `/api/board`、`/api/cursor/spend`、`/api/gateway/balances`，都只打本机。
- 服务端聚合结果缓存 30 秒（`server/index.js` 的 `CACHE_TTL_MS`）——轮询打的是缓存，不重复打 GitHub API。
- Cursor Spending 与网关余额各自缓存约 10 分钟（含失败），5 秒轮询不会把上游打爆。

## 桌面壳行为（desktop-win）

- **单一托盘**：打开主窗口、显示/隐藏贴边条、贴左/贴右、立即刷新、配置跟踪仓、密钥配置、开机自启、退出。
- **贴边状态条**：常驻左/右边缘，无任务栏图标；可拖拽，距左右边缘 ≤12px 自动吸附。展示五列计数与服务运行概览（如 `3/10`）。点击打开合并主窗口。
- **合并主窗口**：深色主题。顶栏含 Cursor 花费圆环、网关余额、`stale` 提示、服务概览、刷新、跟踪仓与密钥配置。Tab 切换工作流五列看板与端口服务三栏面板。
- 关主窗口只隐藏回托盘；托盘「退出」不停止任何本机服务。
- 密钥仍写入 `%LocalAppData%\WorkflowBoard\secrets.json`（DPAPI）。明文不进日志、界面异常或 CLI 输出。
- 开机自启写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WorkflowBoard`。

### 状态配色（固定）

| 状态 | 标签 | 颜色 |
|------|------|------|
| backlog | 待办 | 蓝 `#4C8DFF` |
| doing | 进行中 | 琥珀 `#F0A93B` |
| review | 评审中 | 紫 `#A78BFA` |
| done | 已完成 | 青绿 `#2FC7A4` |
| blocked | 阻塞 | 珊瑚 `#F2685E` |

> 视觉：`Themes/Dark.xaml` 统一色板与控件模板（`#1B1C22` 半透明底、圆角卡片、细滚动条、暗色右键菜单）。
> 无边框窗口用 `WindowStyle=None + AllowsTransparency`，因此无法叠加 DWM 亚克力模糊；玻璃感由半透明底色 + 圆角 Border 实现，`NativeMethods.ApplyDarkChrome` 只负责系统菜单/提示框配色。

## 目录

| 路径 | 说明 |
|------|------|
| `repos.yaml` | 多仓配置：QE / PQE / 看板本仓 + `columns` 列定义 + wf label 约定 + `doneClosedDays` |
| `server/` | 服务端：`index.js`(HTTP+路由+缓存+热重载) / `aggregate.js`(逐仓采集+closed 补充) / `github.js`(GitHub API，含可见仓列表) / `cursorSpend.js`(Dashboard Spending 代理) / `gatewayBalance.js`(shokzai `/key/info`) / `secrets.js`(DPAPI 密钥文件，明文不出响应) / `config.js`(配置+token+窗口天数) / `repos.js`(repos.yaml 合并写回) / `board.js`(归一化+分列) / `markdown.js`(正文解析) / `yaml.js`(解析 repos.yaml) |
| `Core/` | .NET 10 核心类库：看板、花费/网关、密钥、服务引擎、CLI |
| `Core.Tests/` | `dotnet test` 单元测试 |
| `desktop-win/` | 统一 WPF 桌面端：托盘、贴边条、合并主窗口、服务维护弹窗 |
| `pc.bat` | CLI 兼容入口，透传 `status / list / start / stop / restart` |
| `services.example.json` | `services.json` 脱敏示例 |
| `test/` | 单元测试 + 端到端聚合回归（`npm test`，node:test；`aggregate.test.js` 用本地 stub GitHub） |

## 开发约定

1. 开发执行面默认 **本机 Claude Code**（cc-switch→shokzai）
2. **CloudAgent** 仅故障 / 隔离备用（本机不可用时才考虑）
3. **DSH** 仅明示时使用（默认不走 DSH）
4. 开发中：改完开 **PR**（一 Issue 一 PR、双向关联），自测写回 Issue，过 `wf:review`

## 环境变量

| 变量 | 必填 | 说明 |
|------|------|------|
| `GITHUB_TOKEN` | 推荐 | GitHub 只读 token，仅服务端读取 |
| `GH_TOKEN` | 备选 | 与 GITHUB_TOKEN 二选一（优先 GITHUB_TOKEN） |
| `PORT` | 否 | 服务端口，默认 3000 |
| `REPOS_YAML` | 否 | repos.yaml 的替代路径（测试用） |
| `GITHUB_API` | 否 | GitHub API 基址，默认 https://api.github.com（测试指向本地 stub） |
| `GITHUB_DEFAULT_OWNER` | 否 | 「配置跟踪仓」默认优先展示的 owner，默认 `Eris-ZZX`；无 token 时也用它拉公开仓 |
| `ALLOW_REMOTE_WRITE` | 否 | `true` 时允许非本机调用 `PUT /api/repos`（默认只允许 127.0.0.1/::1） |
| `ENRICH_LINKED_PRS` | 否 | `true` 时额外用 timeline 补充关联 PR（默认关闭，省配额） |
| `DONE_CLOSED_DAYS` | 否 | 「已完成」列额外保留 closed issue 的天数，默认 14；优先于 `repos.yaml` 的 `doneClosedDays` |
| `CURSOR_SESSION_TOKEN` | 否 | Cursor 网页会话 cookie（`WorkosCursorSessionToken` 原值）。没有本机 DPAPI 文件时用来拉 Spending；文件存在则忽略这里。不进响应、不进日志。缺省时圆环显示未配置，看板仍可用 |
| `SHOKZAI_KEYS` | 否 | 首次迁移用的网关 key，格式 `名称=sk-…`，逗号分隔。托盘保存后以 DPAPI 文件为准 |
| `SHOKZAI_ORIGIN` | 否 | 网关根地址，默认 `https://www.shokzai.com`（请求 `GET /key/info`） |
| `WORKFLOW_BOARD_SECRETS_PATH` | 否 | 密钥文件路径，默认 `%LocalAppData%\WorkflowBoard\secrets.json`（测试用） |
| `AISPACE_SERVICES_JSON` | 否 | 本机 `services.json` 路径；未设则查仓根 / 工作目录 |
| `WORKFLOW_BOARD_ROOT` | 否 | 仓根目录覆盖 |

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

## 下一步（产品实现，非本脚手架）

- [ ] 支持更多 `repos.yaml` 配置项（如 per-repo label 别名、显示字段裁剪）
- [ ] 服务端可选启用 timeline cross-reference 关联 PR（减少 API 调用）+ 对应的 `linkedPRs` 合并
- [ ] 「配置跟踪仓」弹窗增加本机 `path` 绑定（本 Issue 明确非目标，可留空）
- [ ] WinUI 3 迁移：本机具备 Windows App SDK / Windows Kits 后，将 `desktop-win` 迁至 WinUI 3（贴边窗口更适合 WinUI 的自定义非客户区），复用现有数据模型与 `/api/board` 消费逻辑
- [ ] 壳端增强：贴边动画 / 拖拽吸附 / 系统托盘图标 / 全局快捷键