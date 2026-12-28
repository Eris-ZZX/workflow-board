# 配套使用技能

本目录存放 `workflow-board` 的 **配套使用技能（Companion Skills）**。它们供使用本看板的用户与 AI Agent 导入或参考，**不是**桌面程序的运行依赖。桌面看板不读取这些文件也能正常启动。

## 技能一览

| 目录 | 名称 | 适用角色 | 说明 |
|------|------|----------|------|
| [`workflow-board-config/`](workflow-board-config/SKILL.md) | workflow-board-config | 使用本看板的用户与配置 Agent | 接入 `repos.yaml`、初始化 `wf:*` 与类型标签、维护 `services.json`、用 `pc.bat` 做只读核验 |
| [`single-se-workflow/`](single-se-workflow/SKILL.md) | 单SE开发工作流 | 仅限单 SE 模式的项目 SE | 单窗口统筹摸现状、建票、派工、自测、验收与合入 |
| [`tech-expert-workflow/`](tech-expert-workflow/SKILL.md) | 技术专家工作流 | 仅限双窗口中的技术专家 | 方案、建票、派工与先 Issue 后 PR 送审 |
| [`review-expert-workflow/`](review-expert-workflow/SKILL.md) | 审查专家工作流 | 仅限双窗口中的审查专家 | 按 PR 事件领单、审查、打回、按规则合入 |

## 模式二选一

- **单 SE 模式**：只导入「单SE开发工作流」。不要同时启用技术专家 / 审查专家技能。
- **双窗口模式**：技术专家导入「技术专家工作流」，审查专家导入「审查专家工作流」。不要再给同一项目启用「单SE开发工作流」。

「workflow-board-config」可与上述任一模式一起使用，负责看板接入与本机服务清单，不替代开发角色技能。

## 如何导入

把对应目录复制到本机技能目录后，在对话里按角色启用：

- **Cursor**：复制到项目或用户的 skills 目录（例如 `.cursor/skills/<技能目录>/SKILL.md`），或在 Cursor 设置中导入该 `SKILL.md`。
- **Grok Bot**：把对应 `SKILL.md` 作为技能导入当前 Bot / Agent。
- **Claude Code**：复制到 Claude Code 的 skills 目录（例如 `.claude/skills/<技能目录>/SKILL.md`）。

导入后先确认技能开头已标注 **配套使用技能**。配置类操作仍须遵守：不提交真实 `services.json` / `.env` / 密钥，不把个人绝对路径写进文档。
