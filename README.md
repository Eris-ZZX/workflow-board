# 通用工作流看板

独立工具仓（**不进** QE 工作台 / PQE 问题平台产品仓）。

## 目标

- **中文只读看板**：按字段驱动展示多仓 GitHub Issue
- **多仓**：通过 `repos.yaml` 配置若干仓库
- **工作流标签**：按 `wf:*` label 过滤 Issue，自动刷新
- **只读**：本仓不做 Issue 写回、不替代产品仓；改码经 DSH 派全栈
- **原生桌面壳**：`desktop-win/`（WPF）贴边窄条展示板，消费 `Node /api/board`

## 架构

本仓由两部分组成：

1. **Node 服务**（`server/`）：零依赖原生 HTTP 服务，聚合各仓 GitHub Issue，输出 `/api/board` 与 `/api/health`。GitHub token 只存在于服务端环境变量，**绝不进入任何响应体**。
2. **桌面壳**（`desktop-win/`）：Windows 原生贴边看板。启动时探测本机 board 服务，未起则自动拉起；从 `/api/board` 拉数据，窄条显示各状态计数，点击展开卡片列表，打开 GitHub 用系统浏览器。壳退出**不杀** server（默认保留）。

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
| `GET /api/health` | 健康检查：配置概览 + token 是否已设置（不含 token 本体） |

`/api/board` 每行结构：`{ id, repo, repoName, number, title, url, state, labels, wf, assignees[], updatedAt, createdAt, task, conclusion, dataNote, linkedPRs[] }`。

## wf label 约定（互斥工作流状态）

每个 open issue 至多挂一个 `wf:*` label，对应看板一列：

| label | 列 | 含义 |
|-------|----|------|
| `wf:backlog` | 待办 | 未开始 |
| `wf:doing` | 进行中 | 进行中 |
| `wf:review` | 评审中 | 等待验收 / 合并 |
| `wf:done` | 已完成 | 待观察 / 归档 |
| `wf:blocked` | 阻塞 | 有外部依赖 |

若一个 issue 挂了多个 `wf:*`（违反约定），看板按 `repos.yaml` 的 `columns` 顺序取第一个命中的列。无 `wf:*` 的 open issue 不进入看板。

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

- 壳端每 5 秒请求一次 `/api/board`。
- 服务端聚合结果缓存 30 秒（`server/index.js` 的 `CACHE_TTL_MS`）——轮询打的是缓存，不重复打 GitHub API。

## 桌面壳行为（desktop-win）

- 左右可贴边窄条窗口（默认贴右），`贴左`/`贴右` 按钮切换。
- 收起态：5 行极小计数行，对应全部 `wf:*` 列（`repos.yaml` 的 `columns`）。
- 点击某一行：展开该状态的卡片列表（标题、仓库、链接等，列表可滚动）；再点同行或 ✕ 收回。
- 打开 GitHub 用系统浏览器（`Process.Start` + shell）。
- 启动时探测本机 board HTTP；未起则拉起 `node --env-file-if-exists=.env server/index.js`（工作目录为仓根）；壳退出默认不杀 server。

> 骨架说明：当前为最小可编译骨架（占位 UI + 结构正确）；贴边动画、拖拽、吸附、系统托盘为后续迭代（见「下一步」）。

## 目录

| 路径 | 说明 |
|------|------|
| `repos.yaml` | 多仓配置：QE / PQE 仓库 + `columns` 列定义 + wf label 约定 |
| `server/` | 服务端：`index.js`(HTTP+聚合) / `github.js`(GitHub API) / `config.js`(配置+token) / `board.js`(分列) / `markdown.js`(正文解析) / `yaml.js`(解析 repos.yaml) |
| `desktop-win/` | WPF 桌面壳：`MainWindow.xaml(.cs)`(窗口/贴边/列表) / `MainViewModel.cs`(状态) / `BoardClient.cs`(HTTP) / `ServerProbe.cs`(探测+拉起 server) / `Models.cs`(DTO) |
| `test/` | 单元测试（`npm test`，node:test） |

## 开发约定

1. 代码开发默认走 **DSH**（先常驻「了解仓库」父会话，再 `forkFrom` 开任务）
2. 本仓须在 dsh-mcp **白名单**内
3. **不做** push/开 PR（由人审后处理）；DSH 只本地分支提交

## 环境变量

| 变量 | 必填 | 说明 |
|------|------|------|
| `GITHUB_TOKEN` | 推荐 | GitHub 只读 token，仅服务端读取 |
| `GH_TOKEN` | 备选 | 与 GITHUB_TOKEN 二选一（优先 GITHUB_TOKEN） |
| `PORT` | 否 | 服务端口，默认 3000 |
| `REPOS_YAML` | 否 | repos.yaml 的替代路径（测试用） |
| `WORKFLOW_BOARD_URL` | 否 | 壳端 board 服务地址，默认 http://localhost:3000（壳自定义 PORT 时设置） |

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

## 下一步（产品实现，非本脚手架）

- [ ] 支持更多 `repos.yaml` 配置项（如 per-repo label 别名、显示字段裁剪）
- [ ] 服务端可选启用 timeline cross-reference 关联 PR（减少 API 调用）+ 对应的 `linkedPRs` 合并
- [ ] WinUI 3 迁移：本机具备 Windows App SDK / Windows Kits 后，将 `desktop-win` 迁至 WinUI 3（贴边窗口更适合 WinUI 的自定义非客户区），复用现有数据模型与 `/api/board` 消费逻辑
- [ ] 壳端增强：贴边动画 / 拖拽吸附 / 系统托盘图标 / 点击空白收回 / 刷新按钮