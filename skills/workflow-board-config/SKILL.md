---
name: "workflow-board-config"
description: "workflow-board 配套使用技能：维护本机「工作流看板 + 端口服务面板」的仓库接入（repos.yaml）、GitHub 6 态工作流标签与类型标签初始化（wf:* + bug/feat/chore）、本地端口服务清单（services.json），以及 CLI（pc.bat）验证。供使用本看板的用户与 AI Agent 导入，非桌面应用运行依赖。"
---
# workflow-board 接入配置

> **配套使用技能**：本技能为 `workflow-board` 工作流看板的配套使用技能，供使用本看板的用户与 AI Agent 导入或参考（非桌面程序运行依赖）。
> 本技能替代旧版 `aispace-service-panel`，用于接入仓库、初始化标签、维护本机端口服务清单并做只读核验。

## 1. 定位与核心约束

- **面板是遥控器，服务是独立进程。** 桌面看板 / 端口服务面板只负责展示、探测和发启停命令；真正跑起来的数据库、Node、脚本等是独立进程。
- **唯一配置源**
  - `repos.yaml`：看板跟踪哪些 GitHub 仓库，以及 6 列 `wf:*` 定义、`doneClosedDays`。
  - `services.json`：本机端口服务清单。查找顺序见第 3 节。
  - `%LocalAppData%\WorkflowBoard\secrets.json`：窗口内写入的 DPAPI 加密密钥。
- **严禁提交** 真实 `services.json`、`.env`、密钥文件或任何 Token。文档与示例一律使用 `<项目目录>`、`D:\path\to\project` 这类占位符。
- **生命周期**
  - 关闭主窗口：隐藏到托盘，进程继续驻留。
  - 托盘退出应用：**绝不停止**本机正在运行的服务进程。
  - 再次打开：按端口探测自动接管已在跑的服务。
- 改配置、写文档、做只读核验时，不要顺手启停无关服务。

## 2. 接入新仓库到工作流看板

### 2.1 `repos.yaml` 条目

在仓根 `repos.yaml` 的 `repos` 段增加一项：

```yaml
  - id: example-app
    name: 示例应用
    owner: <owner>
    repo: <repo>
    path: "D:\\path\\to\\project"   # 可选，本机目录，供本地脚本使用
    labels:
      - wf:backlog
      - wf:doing
      - wf:review
      - wf:reviewed
      - wf:blocked
      - wf:done
```

字段说明：

| 字段 | 必填 | 说明 |
|------|------|------|
| `id` | 是 | 看板内部稳定标识，勿随意改名 |
| `name` | 是 | 界面显示名 |
| `owner` | 是 | GitHub owner |
| `repo` | 是 | GitHub 仓库名 |
| `path` | 否 | 本机目录；只用占位符或用户当场提供的路径，不要把个人绝对路径写进技能或提交说明 |
| `labels` | 建议 | 该仓使用的 `wf:*` 列表，通常与顶层 `columns` 一致 |

热重载：

- 托盘或界面「配置跟踪仓」保存后立即热重载。
- 手改 `repos.yaml` 后，点主窗口「立即刷新」，或等下一次聚合时重读。

### 2.2 标准两层标签

类型标签（建票必贴，通常不变；若仓内已有 `enhancement`，优先沿用，不重复建两套）：

- `bug`：缺陷、报错、行为不符合预期
- `feat`（或 `enhancement`）：新功能、需求优化
- `chore`：重构、文档、依赖、工程杂项

6 态互斥状态标签（一张票同一时间只留 1 个）：

| label | 列 | 含义 |
|-------|----|------|
| `wf:backlog` | 待开工 | 已登记，尚未开工 |
| `wf:doing` | 开发中 | 已批准并开发中 |
| `wf:review` | 待审查 | 开发与自测完成，等待审查 |
| `wf:reviewed` | 待验收 | 审查通过，待产品验收 |
| `wf:blocked` | 阻塞 | 有外部依赖 |
| `wf:done` | 已完成 | 合入并收口 |

### 2.3 一次性初始化标签

在目标仓库执行（`--force` 会创建或更新同名标签）：

```bash
gh label create "wf:backlog"  --color "64748B" --description "待开工" --force --repo <owner>/<repo>
gh label create "wf:doing"    --color "1A73E8" --description "开发中" --force --repo <owner>/<repo>
gh label create "wf:review"   --color "F59E0B" --description "待审查" --force --repo <owner>/<repo>
gh label create "wf:reviewed" --color "8B5CF6" --description "待验收" --force --repo <owner>/<repo>
gh label create "wf:blocked"  --color "EF4444" --description "阻塞" --force --repo <owner>/<repo>
gh label create "wf:done"     --color "10B981" --description "已完成" --force --repo <owner>/<repo>
gh label create "bug"         --color "D73A4A" --description "缺陷、报错、行为不符合预期" --force --repo <owner>/<repo>
gh label create "feat"        --color "1D76DB" --description "新功能与需求优化" --force --repo <owner>/<repo>
gh label create "chore"       --color "6E7781" --description "重构、文档、依赖与工程杂项" --force --repo <owner>/<repo>
```

若该仓已使用 `enhancement`，可跳过新建 `feat`，建票时沿用仓内既有类型标签。

### 2.4 「已完成」列与 `doneClosedDays`

- 关单后 Issue 变为 `closed`。看板对每个仓额外拉取 `state=closed&labels=wf:done`。
- 「已完成」列同时包含：`open + wf:done`，以及 `closed_at` 落在最近 **N** 天内的 `closed + wf:done`。
- `N` 默认 **14**。优先级：环境变量 `DONE_CLOSED_DAYS` > `repos.yaml` 顶层 `doneClosedDays` > 14。非正整数或缺失一律回落 14。
- 其它列（`wf:backlog` / `wf:doing` / `wf:review` / `wf:reviewed` / `wf:blocked`）始终只收 open。

## 3. 维护本机端口服务入口（`services.json`）

### 3.1 查找顺序

1. 环境变量 `AISPACE_SERVICES_JSON`
2. 仓根 `services.json`
3. 当前工作目录 `services.json`
4. 缺失时给出提示，可在维护弹窗新建或导入

脱敏模板见仓根 `services.example.json`。真实 `services.json` 已 gitignore，**严禁提交**。

### 3.2 条目字段与规则

字段顺序保持稳定：

```json
{
  "key": "sample-web",
  "name": "Sample Web App",
  "description": "Example Node service with env and deps",
  "group": "apps",
  "port": 3005,
  "dir": "D:\\path\\to\\project",
  "cmd": "npm.cmd run dev",
  "stopCmd": "",
  "env": {
    "PORT": "3005"
  },
  "deps": ["pg17"]
}
```

规则：

- `key`：稳定标识。已有 `key` 不要乱改，否则日志文件 `logs/<key>.log` 会断链。单服务日志已启用 **10 MB** 滚存上限（5 MB 活跃日志 + 最多 1 份 `.log.1`）。
- `name` / `description` / `group`：界面展示用。
- `port`：状态探测的唯一依据，**不可为 0**。
- `dir`：工作目录，使用 `<项目目录>` 或 `D:\path\to\project` 这类占位写法；落盘时写用户确认过的真实路径，但不要把个人路径写进技能正文或提交说明。
- `cmd`：使用 `cmd.exe` 语法。Node / Next / Vite 用 `npm.cmd` / `pnpm.cmd`，不要写裸 `npm` / `pnpm`。
- `stopCmd`：可选停止命令；没有则留空字符串或按现有条目风格省略。
- `env`：可选环境变量对象。
- `deps`：只影响「全部启动 / 全部停止」的顺序，不改变单服务探测。

### 3.3 写入规范

1. 先写 `services.json.tmp`，校验 JSON 合法。
2. 若已有 `services.json`，先备份为 `services.json.bak`。
3. 再原子替换为 `services.json`。
4. 保留 UTF-8 中文，不要转成 `\uXXXX`。
5. **保存配置后不擅自启停服务。** 需要变更进程时先征得用户确认。

## 4. 验证命令与禁止事项

只读核验：

```bat
pc.bat status
pc.bat list
```

`status` / `list` 打印端口与 PID 表后退出，不改变服务进程。

会变更单服务进程的命令必须先经用户确认：

```bat
pc.bat start <key或name>
pc.bat stop <key或name>
pc.bat restart <key或name>
```

`start` 会连带启动依赖；`stop` 会连带停止依赖它的服务。

禁止事项：

- 不要因为改配置就停掉其他正在运行的服务。
- 不要删除仍被引用的启动脚本。
- 不要把退出行为改回“退出即杀子进程”。
- 不要提交真实 `services.json`、`.env` 或密钥。
- 不要在技能、Issue、日志或示例里写入真实 Token、Cookie 或个人绝对路径。
