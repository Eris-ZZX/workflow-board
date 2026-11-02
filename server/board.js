'use strict';
// 看板聚合：读 repos.yaml → 拉各仓 open issues（带 wf:* label）→
// 额外拉一段时间内 closed 的 wf:done issue → 归一化成看板行 → 按 columns 顺序分列。
const { extractSections, extractLinkedPRNumbers, clamp } = require('./markdown');

const WORKFLOW_LABELS = ['wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked'];
const DONE_LABEL = 'wf:done';
// 缺省时间窗口（天）；实际取值由 config.js 按 env / repos.yaml 解析后传入。
const DEFAULT_DONE_CLOSED_DAYS = 14;
const DAY_MS = 24 * 60 * 60 * 1000;

function labelName(issue) {
  return (issue.labels || []).map((l) => l.name || l).filter(Boolean);
}

// state 如实归一化为 open | closed（GitHub 只返回这两个值；异常值回落 open）。
function normalizeState(state) {
  return String(state || '').toLowerCase() === 'closed' ? 'closed' : 'open';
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
    state: normalizeState(issue.state),
    labels,
    wf,
    assignees: (issue.assignees || []).map((a) => (a && a.login) || '').filter(Boolean),
    updatedAt: issue.updated_at || null,
    createdAt: issue.created_at || null,
    closedAt: issue.closed_at || null,
    // 正文约定：## 任务 / ## 结论 / 可选数据备注
    task: clamp(sections.task, 4000),
    conclusion: clamp(sections.conclusion, 8000),
    dataNote: clamp(sections.dataNote, 8000),
    // 关联 PR：优先正文提取的编号；若为空再做去重合并（号码串）
    linkedPRs: numbers,
  };
}

// 解析天数为毫秒窗口；非法值回落缺省。
function windowMs(days) {
  const n = Number(days);
  return (Number.isFinite(n) && n > 0 ? n : DEFAULT_DONE_CLOSED_DAYS) * DAY_MS;
}

// closed 项是否仍在「已完成」列的时间窗口内（closed_at 必须是可解析时间且在窗口内）。
function isClosedWithinWindow(issue, days, now = Date.now()) {
  if (!issue || !issue.closedAt) return false;
  const closedMs = Date.parse(issue.closedAt);
  if (!Number.isFinite(closedMs)) return false;
  return closedMs >= now - windowMs(days);
}

// closed 侧准入：只留 closed + 挂 wf:done + 窗口内。其它 closed 一律不上板。
// 用 label 判定（而非 wf 字段），避免多 wf:* 顺序把 wf:done 挤到后面时漏收。
function selectDoneClosed(closedIssues, opts = {}) {
  const days = opts.doneClosedDays;
  const now = opts.now === undefined ? Date.now() : opts.now;
  return (closedIssues || []).filter((it) => {
    if (!it || it.state !== 'closed' || !it.closedAt) return false;
    const hasDoneLabel = (it.labels || []).includes(DONE_LABEL) || it.wf === DONE_LABEL;
    return hasDoneLabel && isClosedWithinWindow(it, days, now);
  });
}

// 合并 open 与 closed（已准入）行：按 id / 仓库+编号去重，open 优先。
function mergeIssues(openIssues, doneClosedIssues) {
  const seen = new Set();
  const out = [];
  for (const it of [...(openIssues || []), ...(doneClosedIssues || [])]) {
    if (!it) continue;
    const key = it.id || `${it.repo}#${it.number}`;
    if (seen.has(key)) continue;
    seen.add(key);
    out.push(it);
  }
  return out;
}

// 组装看板列（按 repos.yaml 的 columns 定义）。传入的 issues 已在合并前去重。
function buildBoard(config, issues) {
  const columns = config.columns && config.columns.length
    ? config.columns.map((c) => ({ ...c, rows: [] }))
    : WORKFLOW_LABELS.map((key) => ({ key, title: key, label: key, rows: [] }));

  const colByLabel = {};
  for (const c of columns) if (c.label) colByLabel[c.label] = c;
  // 「已完成」列：label 为 wf:done 或 key 为 done（columns 自定义时仍能识别）。
  const isDoneColumn = (c) => c && (c.label === DONE_LABEL || c.key === 'done');

  // 兜底去重：同一 id 只保留首次出现的一条（防止同号 open/closed 重复上板）。
  const seen = new Set();

  for (const issue of issues) {
    const isClosed = issue.state === 'closed';
    // closed 项只允许落在 done 列（wf:done）；其它列始终 open-only。
    if (isClosed && !(issue.labels || []).includes(DONE_LABEL)) continue;

    const key = issue.id || `${issue.repo}#${issue.number}`;
    if (seen.has(key)) continue;
    seen.add(key);

    let target = null;
    if (isClosed) {
      // closed 项即便多 wf:* 顺序把 wf:done 挤后，也只进 done 列。
      target = columns.find(isDoneColumn) || null;
    } else {
      // 约定：一 issue 至多一个 wf:*；若多个则按 columns 顺序取第一个命中的列。
      if (issue.wf) target = colByLabel[issue.wf];
      if (!target) {
        target = columns.find((c) => c.label && (issue.labels || []).includes(c.label)) || null;
      }
    }
    if (target) target.rows.push(issue);
    // 无 wf:* 的 issue 不进入看板（带其他 label 的 open issue 不做写入/显示）。
  }

  // 每列内按更新时间倒序（最新在前）。
  for (const c of columns) {
    c.rows.sort((a, b) => (a.updatedAt < b.updatedAt ? 1 : -1));
  }
  return { columns, fetchedAt: new Date().toISOString(), total: seen.size };
}

module.exports = {
  normalizeIssue,
  normalizeState,
  isClosedWithinWindow,
  selectDoneClosed,
  mergeIssues,
  buildBoard,
  WORKFLOW_LABELS,
  DONE_LABEL,
  DEFAULT_DONE_CLOSED_DAYS,
};
