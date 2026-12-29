# 通用工作流看板

独立工具仓（**不进** QE 工作台 / PQE 问题平台产品仓）。

## 目标

- **中文只读看板**：按字段驱动展示多仓 GitHub Issue
- **多仓**：通过 `repos.yaml` 配置若干仓库
- **工作流标签**：按 `wf:*` label 过滤 Issue，自动刷新
- **只读**：本仓不做 Issue 写回、不替代产品仓
- **单一桌面程序**：`.NET Framework 4.8` WPF（`desktop-win/`，`net48` x64）单托盘 + 贴边状态条；点击贴边条直接打开「工作流看板 / 端口服务」合并主窗口。运行依赖 Windows 10/11 自带的 .NET Framework 4.8 与 Edge WebView2 Runtime

## 架构

本仓是单一桌面进程，不再拉起独立后端：

1. **Core**（`Core/`）：看板聚合、花费/网关、DPAPI 密钥、本机服务引擎与 CLI 分发。目标框架 `net48;net10.0`（桌面壳走 `net48`，单测走 `net10.0`）。
2. **桌面壳**（`desktop-win/`）：`net48` WPF。1 个托盘、1 个贴边状态条、1 个合并主窗口。关主窗口隐藏到托盘；托盘退出**绝不停止**本机运行中的服务进程。重开后按端口探测自动接管。
3. **CLI**（`pc.bat` / `WorkflowBoard.exe`）：`status` / `list` / `start` / `stop` / `restart`。

旧版 `888.server` 可作为只读备份保留，与新版零冲突。本仓不再包含旧 Node 后端。

## 配置源

| 文件 / 位置 | 作用 |
|-------------|------|
| `repos.yaml` | 跟踪仓库列表、六列 `wf:*` 定义、`doneClosedDays` |
| `services.json` | 本机服务清单（个人路径，已 gitignore，**严禁提交**） |
| `services.example.json` | `services.json` 脱敏模板 |
| `.env` | 可选环境变量（已 gitignore；从 `.env.example` 复制） |
| `%LocalAppData%\WorkflowBoard\secrets.json` | 窗口内写入的 DPAPI 加密密钥 |

`services.json` 查找顺序：

1. 环境变量 `AISPACE_SERVICES_JSON`
2. 仓根 `services.json`
3. 当前工作目录 `services.json`
4. 缺失时给出提示，可在维护弹窗新建或导入

GitHub Token、Cursor 会话、网关 key 优先读 DPAPI 文件；没有该文件时回退 `.env` / 进程环境变量。明文不进日志、界面异常或 CLI 输出。

## 配套使用技能

`skills/` 下的 4 份文档是本仓库的 **配套使用技能（Companion Skills）**，供使用本看板的用户与 AI Agent 导入或参考，**不是**桌面程序的运行依赖。索引与导入方式见 [`skills/README.md`](skills/README.md)。

| 目录 | 名称 | 适用角色 | 说明 |
|------|------|----------|------|
| `skills/workflow-board-config/` | workflow-board-config | 使用本看板的用户与配置 Agent | 接入仓库、初始化标签、维护本机服务清单 |
| `skills/single-se-workflow/` | 单SE开发工作流 | 仅限单 SE 模式 | 单窗口开发、自测、验收与合入 |
| `skills/tech-expert-workflow/` | 技术专家工作流 | 仅限双窗口技术专家 | 方案、建票、派工与送审 |
| `skills/review-expert-workflow/` | 审查专家工作流 | 仅限双窗口审查专家 | 审查、打回与按规则合入 |

单 SE 模式与双窗口（技术专家 + 审查专家）模式二选一，不要混用。

## 构建与自测

依赖：本机需 **.NET SDK 10**（用于编译 `net48` 与跑 `net10.0` 单测）以及 **.NET Framework 4.8 targeting pack**（或还原 `Microsoft.NETFramework.ReferenceAssemblies`）。Windows 上一键脚本：

```bat
build.bat
build.bat --no-test
```

- 默认：`Release` 编译 `WorkflowBoard.sln`，再跑 `Core.Tests`
- `--no-test`：只编译
- 产物路径：`desktop-win\bin\Release\net48\WorkflowBoard.exe`（与 `pc.bat` 默认优先查找的路径一致）
- 本阶段只改代码与工程配置，**不生成** `dist/*.zip` 精简发布包

也可手动：

```bash
dotnet build WorkflowBoard.sln -c Release
dotnet test WorkflowBoard.sln -c Release
```

## 启动 GUI

```bat
desktop-win\bin\Release\net48\WorkflowBoard.exe
```

或无参数运行 `pc.bat`。单实例 Mutex：再次启动会唤醒已有主窗口。

壳启动行为：

- 进程内调用 `BoardService` / `CursorSpendClient` / `GatewayBalanceClient` / `SecretStore` / `ServiceRuntime`
- 贴边条 5 秒刷新（防重入）；服务面板 2 秒探测；日志 1.5 秒跟踪
- 关闭主窗口只隐藏到托盘
- 托盘「退出」只结束桌面进程，**不停止**本机服务
- 重开后按端口探测自动接管
- 端口服务日志按单服务 **10 MB** 滚存（5 MB 活跃日志 + 最多 1 份 `.log.1`）。顶栏清理按钮只打开「磁盘缓存清理」预览弹窗：先扫描并展示日志与 WebView2 的路径、文件数和占用，勾选后点「确认清理」才删除磁盘缓存。不会清理看板 / Issue 内存，不会删除密钥或配置，也不会停止运行中的服务
- 内嵌服务预览可在桌面全铺与 **390×844** 移动端视口之间切换（窗口较矮或较窄时自动贴合可用区域），并同步移动端 User-Agent 与触控仿真。预览顶栏可直接启动、停止、重启当前端口服务；启动或重启就绪后刷新当前页并保留页内地址

## CLI（`pc.bat`）

```bat
pc.bat status
pc.bat list
pc.bat start <key或name>
pc.bat stop <key或name>
pc.bat restart <key或name>
```

`status` / `list` 打印端口与 PID 表后退出。`start` 会连带启动依赖；`stop` 会连带停止依赖它的服务。`pc.bat` 与 `build.bat` 均为 CRLF，不依赖 Node.js。

## 生命周期约定

- 关闭主窗口：隐藏到托盘，进程继续驻留
- 托盘退出：调用 `OnShellExit()`，**绝不停止**本机运行中的服务进程
- 再次打开：2 秒内按端口探测接管已在跑的服务

## 「已完成」列：补充近期 closed issue

关单后 issue 状态变为 `closed`，若只看 open，「已完成」列会随关单变空。因此看板在原有 **open + 各 `wf:*` label** 的拉取之外，对每个仓额外拉一次 `state=closed&labels=wf:done`：

- 只保留 `closed_at` 在最近 **N 天**内的 closed 项，并入 `done` 列，与 open+`wf:done` 混排
- `N` 默认 **14**；优先级 `环境变量 DONE_CLOSED_DAYS` > `repos.yaml` 顶层 `doneClosedDays` > 14；非正整数 / 缺失一律回落 14
- 去重：按 `id`（`<repo>#<number>`）同一 issue 只留一条，open 优先
- 排序：`done` 列内仍按 `updatedAt` 倒序
- 其它列（`wf:backlog` / `wf:doing` / `wf:review` / `wf:reviewed` / `wf:blocked`）**始终只收 open**
- 未挂 `wf:done` 的 closed issue 不会被拉取，也不会进入任何列
- closed 侧拉取失败（限流 / 权限）只降级这一补充块，open 数据照常上板

聚合结果在进程内缓存 30 秒；Cursor Spending 与网关余额各自缓存约 10 分钟。

## wf label 约定（互斥工作流状态）

每个 open issue 至多挂一个 `wf:*` label，对应看板一列：

| label | 列 | 含义 |
|-------|----|------|
| `wf:backlog` | 待开工 | 未开始 |
| `wf:doing` | 开发中 | 开发进行中 |
| `wf:review` | 待审查 | 等待代码审查 |
| `wf:reviewed` | 待验收 | 审查通过，待产品验收合入 |
| `wf:blocked` | 阻塞 | 有外部依赖 |
| `wf:done` | 已完成 | 待观察 / 归档 |

若一个 issue 挂了多个 `wf:*`（违反约定），看板按 `repos.yaml` 的 `columns` 顺序取第一个命中的列。无 `wf:*` 的 open issue 不进入看板。

### 增加 / 修改仓库

编辑 `repos.yaml` 的 `repos` 段（`id` / `name` / `owner` / `repo`，可选本机 `path`）。也可：

1. 右键托盘图标 → **配置跟踪仓…**
2. 弹窗里搜索并勾选仓库
3. 点「保存」→ `ReposYamlStore` 合并写回 `repos.yaml` 并热重载

合并写回只重写 `repos:` 段；顶层 `columns` / `doneClosedDays` / 文件头注释、以及既有仓的原文（`path`、注释）都保留。

`.env` / `.env.*` 已在 `.gitignore` 忽略（仅保留 `.env.example`）。**严禁提交真实 token**。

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

关联 PR：看板从正文提取 `pull/N` 链接，以及 `closes|fixes|resolves|关联|相关|PR` + `#编号`。点击卡片在默认浏览器打开原 GitHub Issue。

## 桌面壳行为

- **单一托盘**：打开主窗口、显示/隐藏贴边条、贴左/贴右、立即刷新、切换浅色/深色主题、配置跟踪仓、密钥配置、开机自启、退出
- **贴边状态条**：40px 窄条，常驻左/右边缘，无任务栏图标；可拖拽，距左右边缘 ≤12px 自动吸附。上半部六态计数轨道，下半部花费圆环。点击某一状态打开主窗口并选中对应列
- **合并主窗口**：1020×560，Google Material 3 浅色 / 深色可实时切换并写入 `%LocalAppData%\WorkflowBoard\ui-settings.json`。顶栏为分段 Tab、同步状态、微型花费与细线图标（含磁盘缓存清理预览）。工作流看板为左侧六态轨道 + 右侧卡片列表；端口服务保持三栏面板。服务预览页支持桌面 / 移动端视图切换，以及当前端口服务的启动、停止与重启
- 密钥写入 `%LocalAppData%\WorkflowBoard\secrets.json`（DPAPI）
- 开机自启写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WorkflowBoard`

### 状态配色（固定）

| 状态 | 标签 | 颜色 |
|------|------|------|
| backlog | 待开工 | `#2E3036` / `#E1E2EC` |
| doing | 开发中 | `#041E49` / `#D3E3FD` |
| review | 待审查 | `#452B00` / `#FFDDB3` |
| reviewed | 待验收 | `#381E72` / `#E8DEF8` |
| blocked | 阻塞 | `#8C1D18` / `#F9DEDC` |
| done | 已完成 | `#0A3818` / `#C4EED0` |

## 目录

| 路径 | 说明 |
|------|------|
| `repos.yaml` | 多仓配置：QE / PQE / 看板本仓 + `columns` 列定义 + wf label 约定 + `doneClosedDays` |
| `Core/` | 核心类库（`net48;net10.0`）：看板、花费/网关、密钥、服务引擎、CLI |
| `Core.Tests/` | `dotnet test` 单元测试（`net10.0`） |
| `desktop-win/` | 统一 WPF 桌面端（`net48`）：托盘、贴边条、合并主窗口、服务维护弹窗 |
| `WorkflowBoard.sln` | 解决方案 |
| `build.bat` | Windows 一键 Release 编译 + 单测 |
| `pc.bat` | CLI 兼容入口，透传 `status / list / start / stop / restart` |
| `services.example.json` | `services.json` 脱敏示例 |
| `.env.example` | 环境变量模板 |
| `skills/` | 配套使用技能（非桌面程序运行依赖） |

## 环境变量

| 变量 | 必填 | 说明 |
|------|------|------|
| `GITHUB_TOKEN` | 推荐 | GitHub 只读 token |
| `GH_TOKEN` | 备选 | 与 GITHUB_TOKEN 二选一（优先 GITHUB_TOKEN） |
| `GITHUB_API` | 否 | GitHub API 基址，默认 https://api.github.com |
| `GITHUB_DEFAULT_OWNER` | 否 | 「配置跟踪仓」默认优先展示的 owner，默认 `Eris-ZZX` |
| `DONE_CLOSED_DAYS` | 否 | 「已完成」列额外保留 closed issue 的天数，默认 14；优先于 `repos.yaml` 的 `doneClosedDays` |
| `CURSOR_SESSION_TOKEN` | 否 | Cursor 网页会话 cookie（`WorkosCursorSessionToken` 原值）。没有本机 DPAPI 文件时用来拉 Spending |
| `SHOKZAI_KEYS` | 否 | 首次迁移用的网关 key，格式 `名称=sk-…`，逗号分隔。托盘保存后以 DPAPI 文件为准 |
| `SHOKZAI_ORIGIN` | 否 | 网关根地址，默认 `https://www.shokzai.com`（请求 `GET /key/info`） |
| `WORKFLOW_BOARD_SECRETS_PATH` | 否 | 密钥文件路径，默认 `%LocalAppData%\WorkflowBoard\secrets.json` |
| `AISPACE_SERVICES_JSON` | 否 | 本机 `services.json` 路径；未设则查仓根 / 工作目录 |
| `WORKFLOW_BOARD_ROOT` | 否 | 仓根目录覆盖 |

## 开发约定

1. 开发执行面默认 **本机 Claude Code**（cc-switch→shokzai）
2. **CloudAgent** 仅故障 / 隔离备用
3. **DSH** 仅明示时使用
4. 开发中：改完开 **PR**（一 Issue 一 PR、双向关联），自测写回 Issue，过 `wf:review`
