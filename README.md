# 通用工作流看板

独立工具仓（**不进** QE 工作台 / PQE 问题平台产品仓）。

## 目标

- **中文只读看板**：按字段驱动展示多仓 GitHub Issue
- **多仓**：通过 `repos.yaml` 配置若干仓库
- **工作流标签**：按 `wf:*` label 过滤 Issue，自动刷新
- **只读**：本仓不做 Issue 写回、不替代产品仓；改码经 DSH 派全栈

## 启动

```bash
# 1) 配置 token（二选一，推荐 GITHUB_TOKEN）
cp .env.example .env
# 编辑 .env 填入 GITHUB_TOKEN；或直接在 shell 导出：
#   export GITHUB_TOKEN=ghp_xxx   (Windows 用 $env:GITHUB_TOKEN="ghp_xxx")

# 2) 启动（零依赖，无需 npm install）
npm start            # 或 pnpm start / node --env-file-if-exists=.env server/index.js
# 开发热重载：
npm run dev          # node --watch ...

# 3) 打开
# http://localhost:3000
```

> 未设 token 也能跑（匿名只读），但 GitHub 未认证配额仅 60 次/小时，多仓很快耗尽。
> GITHUB_TOKEN / GH_TOKEN 只被服务端环境变量读取（`server/config.js`），**绝不进入前端 / 浏览器 / 公开静态资源**。实名 token 生成：GitHub → Settings → Developer settings → Personal access tokens (classic)，勾 `repo`（私有仓）或 `public_repo`（公开仓）只读权限即可。

## API

| 路径 | 说明 |
|------|------|
| `GET /` | 看板静态页 |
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

- 前端每 5 秒请求一次 `/api/board`（`public/app.js` 的 `POLL_MS`，改后刷新页面生效）。
- 服务端聚合结果缓存 30 秒（`server/index.js` 的 `CACHE_TTL_MS`）——5s 轮询打的是缓存，不重复打 GitHub API。
- 点击「刷新」立即重新拉取。

## 目录

| 路径 | 说明 |
|------|------|
| `repos.yaml` | 多仓配置：QE / PQE 仓库 + `columns` 列定义 + wf label 约定 |
| `server/` | 服务端：`index.js`(HTTP+聚合) / `github.js`(GitHub API) / `config.js`(配置+token) / `board.js`(分列) / `markdown.js`(正文解析) / `yaml.js`(解析 repos.yaml) |
| `public/` | 静态看板页：`index.html` / `style.css` / `app.js` |
| `src/` | 预留（本 P0 实现落入 `server/`；若后续改走前端构建栈，入口可迁回 `src/`） |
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

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

## 下一步（产品实现，非本脚手架）

- [ ] 支持更多 `repos.yaml` 配置项（如 per-repo label 别名、显示字段裁剪）
- [ ] 服务端可选启用 timeline cross-reference 关联 PR（减少 API 调用）+ 对应的 `linkedPRs` 合并
- [ ] 看板列字段裁剪 / 拖拽 / 别名配置（不改变本仓只读边界）
## 桌面端（Electron 薄壳）

先配置 `.env`（同 Web），再：

```bash
npm install
npm run desktop
```

会拉起本机看板服务并开窗口；关窗即停服务。卡片点进 GitHub 仍用系统浏览器。
