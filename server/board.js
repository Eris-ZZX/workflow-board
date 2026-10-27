'use strict';
// 看板聚合：读 repos.yaml → 拉各仓 open issues（带 wf:* label）→
// 归一化成看板行 → 按 columns 顺序分列。
const { loadConfig } = require('./config');
const { extractSections, extractLinkedPRNumbers, clamp } = require('./markdown');

const WORKFLOW_LABELS = ['wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked'];

function labelName(issue) {
  return (issue.labels || []).map((l) => l.name || l).filter(Boolean);
}

// 归一化单条 issue。
function normalizeIssue(repoCfg, issue) {
  const labels = labelName(issue);
  const wf = WORKFLOW_LABELS.find((l) => labels.includes(l));
  const sections = extractSections(issue.body);
  const numbers = extractLinkedPRNumbers(issue.body);
  return {
    id: `${repoCfg.id}#${issue.number}`,
    repo: repoCfg.id,
    repoName: repoCfg.name || repoCfg.id,
    owner: repoCfg.owner,
    repoSlug: repoCfg.repo,
    number: issue.number,
    title: (issue.title || '').trim(),
    url: issue.html_url || `https://github.com/${repoCfg.owner}/${repoCfg.repo}/issues/${issue.number}`,
    state: issue.state || 'open',
    labels,
    wf,
    assignees: (issue.assignees || []).map((a) => (a && a.login) || '').filter(Boolean),
    updatedAt: issue.updated_at || null,
    createdAt: issue.created_at || null,
    // 正文约定：## 任务 / ## 结论 / 可选数据备注
    task: clamp(sections.task, 4000),
    conclusion: clamp(sections.conclusion, 8000),
    dataNote: clamp(sections.dataNote, 8000),
    // 关联 PR：优先正文提取的编号；若为空再做去重合并（号码串）
    linkedPRs: numbers,
  };
}

// 组装看板列（按 repos.yaml 的 columns 定义）。
function buildBoard(config, issues) {
  const columns = config.columns && config.columns.length
    ? config.columns.map((c) => ({ ...c, rows: [] }))
    : WORKFLOW_LABELS.map((key) => ({ key, title: key, label: key, rows: [] }));

  const colByLabel = {};
  for (const c of columns) if (c.label) colByLabel[c.label] = c;

  for (const issue of issues) {
    // 约定：一 issue 至多一个 wf:*；若多个则按 columns 顺序取第一个命中的列。
    let target = null;
    if (issue.wf) target = colByLabel[issue.wf];
    if (!target) {
      target = columns.find((c) => c.label && (issue.labels || []).includes(c.label)) || null;
    }
    if (target) target.rows.push(issue);
    // 无 wf:* 的 issue 不进入看板（带其他 label 的 open issue 不做写入/显示）。
  }

  // 每列内按更新时间倒序（最新在前）。
  for (const c of columns) {
    c.rows.sort((a, b) => (a.updatedAt < b.updatedAt ? 1 : -1));
  }
  return { columns, fetchedAt: new Date().toISOString(), total: issues.length };
}

module.exports = { normalizeIssue, buildBoard, WORKFLOW_LABELS };
