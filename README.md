# 通用工作流看板

独立工具仓（**不进** QE 工作台 / PQE 问题平台产品仓）。

## 目标

- **中文只读看板**：按字段驱动展示多仓 GitHub Issue
- **多仓**：通过 `repos.yaml` 配置若干仓库
- **工作流标签**：按 `wf:*` label 过滤 Issue，自动刷新
- **只读**：本仓不做 Issue 写回、不替代产品仓；开发默认本机 Claude Code（cc-switch→shokzai），CloudAgent 仅故障/隔离备用，DSH 仅明示时用
- **原生桌面壳**：`desktop-win/`（WPF）贴边窄条展示板，消费 `Node /api/board`

## 架构

本仓由两部分组成：

1. **Node 服务**（`server/`）：零依赖原生 HTTP 服务，聚合各仓 GitHub Issue，输出 `/api/board` 与 `/api/health`。GitHub token 只存在于服务端环境变量，**绝不进入任何响应体**。
2. **桌面壳**（`desktop-win/`）：Windows 原生贴边看板。启动时探测本机 board 服务，未起则自动拉起；从 `/api/board` 拉数据，收起态窄条（约 40×140）显示各状态计数，点某状态展开（约 250×252）看该状态卡片，展开顶栏第二行显示 Cursor 花费三项。打开 GitHub 用系统浏览器。壳退出**不杀** server（默认保留）。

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
dotnet build desktop-win/WorkflowBoard.csproj   # 或: dotnet build desktop-win
dotnet run --project desktop-win
```

也可直接运行编译产物：`desktop-win/bin/Debug/net10.0-windows/WorkflowBoard.exe`。

壳启动行为：

- 探测本机 `http://localhost:3000/api/health`（可用环境变量 `WORKFLOW_BOARD_URL` 覆盖，如自定义 PORT 时）；未起则从仓根拉起 `node --env-file-if-exists=.env server/index.js`。
- 拉取 `/api/board` 数据，5 秒轮询刷新。
- 壳退出默认**不杀** server（保留常驻，供后续实例复用）。

> 依赖：本机需 .NET SDK 10；Node 服务需 Node ≥ 18.17。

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

不必手改 yaml，也不用重启 Node：

1. 右键托盘图标 → **配置跟踪仓…**（或点顶栏刷新后从托盘进入）。
2. 弹窗里搜索 `owner/repo`（或描述），多选勾选；**已跟踪的仓默认已勾选**，取消勾选即移除。
3. 点「保存」→ 壳调用 `PUT /api/repos`。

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

- **托盘常驻，不占任务栏**：`ShowInTaskbar=false`，任务栏无本应用按钮；关窗只隐藏到托盘（进程与轮询继续），只有托盘「退出」才真正结束。
- 托盘菜单：显示/隐藏看板、贴左边、贴右边、立即刷新、**配置跟踪仓…**、**密钥配置…**、开机自启（开关）、退出；左键点托盘图标 = 显示/隐藏。
- **自由拖 + 近边才贴**：收起条与展开详情都能拖（按住空白处拖动）。松手时只有距工作区左/右边缘 **≤12 px** 才吸附贴边，否则保持浮动；离开边缘后不再被钉死。阈值在 `MainWindow.xaml.cs` 的 `SnapThreshold` 可调。
- 显式钉边仍可用：顶栏两个小图标、右键菜单、托盘菜单「贴左边 / 贴右边」。贴边侧直角、内侧圆角；浮动时四角都圆。
- 收起态：宽仍约 **40 px**，5 行轨道约占 140 px；底部是花费圆环（Cursor 总花费%，再加上每个网关 key 一个）。圆环多于 3 个时在这一条里滚动，窗口最多再高约 3 个圆环。
- 展开态：**约 250×300 px**，左侧保留同一组 5 行竖排轨道（当前行高亮），右侧显示该状态的卡片（1–2 张可见，其余滚动）。顶栏第二行仍是 Cursor 花费三项，第三行是同一组圆环（横向排列）。
- 点击同一行或窗口空白处收回；`Esc` 亦可收回。
- 卡片：圆角 + 标题（`#编号 标题`）/ 仓库 · 相对时间（closed 项追加「已关闭」）/ 灰色结论 / 幽灵按钮「打开 GitHub」；点该按钮用系统浏览器打开原 Issue（点卡片本体不会开浏览器）。
- 启动时探测本机 board HTTP；未起则拉起 `node --env-file-if-exists=.env server/index.js`（工作目录为仓根）；壳退出默认不杀 server。
- **拉取结果会明确反映在顶栏**：成功显示 `已同步 · 刚刚`；拉取 / HTTP / 反序列化任一失败则显示 `拉取失败` 并标红（带上次成功时间），**不会**继续冒充已同步。失败时保留上一版列与卡片（避免闪空白），但顶栏始终反映真实状态。
- **花费**：展开顶栏第二行仍是短文案 `Bot $34 · Cursor $73 · 限 $601`。Cursor 总花费（Bot + Cursor，含云端智能体）相对限额的百分比画成圆环，**收起和展开都显示**。每个已配置的网关 key 再加一个圆环（剩余 / 上限 / 已用% 在提示里）。圆环是壳里自绘的圆弧，不引图表库。花费或网关失败只让对应圆环 / 花费行标红，**不会**改写成「已同步」，也**不会**清掉看板列。
- **密钥配置**：托盘菜单写入 `%LocalAppData%\WorkflowBoard\secrets.json`。文件是 `{ v, alg:"dpapi", blob }`，blob 用 Windows DPAPI（当前用户）加密，磁盘上看不到 Cursor 会话或网关 key。保存后壳 `POST /api/secrets/reload`（空 body）让服务重读。没有这个文件时，服务仍可读 `.env` 里的 `CURSOR_SESSION_TOKEN` / `SHOKZAI_KEYS`，Windows 上会在首次使用时迁进加密文件；文件一旦存在，就以文件为准。
- `/api/board` 的 `linkedPRs` 是数字数组（如 `[62]`），`Models.cs` 用 `LinkedPrsConverter` 读取，同时容忍字符串写法；单个字段异常不会拖垮整板。
- 开机自启写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WorkflowBoard`，只在托盘菜单里开关，不需要管理员权限。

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
| `desktop-win/` | WPF 桌面壳：`MainWindow.xaml(.cs)`(窗口/拖拽/吸附/轨道/卡片/圆环布局) / `SpendRing.cs`+`SpendRingView.xaml`(自绘百分比圆环) / `SecretsWindow.xaml(.cs)`(托盘密钥配置) / `SecretStore.cs`(DPAPI) / `RepoPickerWindow.xaml(.cs)`(配置跟踪仓弹窗) / `RepoPickerViewModel.cs`(勾选状态机) / `TrayIcon.cs`(托盘图标与菜单) / `AutoStart.cs`(开机自启) / `Themes/Dark.xaml`(深色玻璃主题与控件模板) / `MainViewModel.cs`(状态与同步态) / `ColumnVm.cs`(列视图模型+状态配色) / `BoardClient.cs`(HTTP) / `LinkedPrsConverter.cs`(linkedPRs 容错) / `ServerProbe.cs`(探测+拉起 server) / `Models.cs`(DTO) |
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
| `WORKFLOW_BOARD_URL` | 否 | 壳端 board 服务地址，默认 http://localhost:3000（壳自定义 PORT 时设置） |

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

## 下一步（产品实现，非本脚手架）

- [ ] 支持更多 `repos.yaml` 配置项（如 per-repo label 别名、显示字段裁剪）
- [ ] 服务端可选启用 timeline cross-reference 关联 PR（减少 API 调用）+ 对应的 `linkedPRs` 合并
- [ ] 「配置跟踪仓」弹窗增加本机 `path` 绑定（本 Issue 明确非目标，可留空）
- [ ] WinUI 3 迁移：本机具备 Windows App SDK / Windows Kits 后，将 `desktop-win` 迁至 WinUI 3（贴边窗口更适合 WinUI 的自定义非客户区），复用现有数据模型与 `/api/board` 消费逻辑
- [ ] 壳端增强：贴边动画 / 拖拽吸附 / 系统托盘图标 / 全局快捷键