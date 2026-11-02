'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');

const { parseYaml, parseScalar } = require('../server/yaml');
const { extractSections, extractLinkedPRNumbers, clamp } = require('../server/markdown');
const {
  normalizeIssue,
  normalizeState,
  selectDoneClosed,
  mergeIssues,
  buildBoard,
  WORKFLOW_LABELS,
} = require('../server/board');
const { resolveDoneClosedDays, parseDoneClosedDays } = require('../server/config');

test('parseYaml: repos.yaml 全量结构', () => {
  const yaml = `
# 注释行
repos:
  - id: qe-workbench
    name: QE工作台
    owner: Eris-ZZX
    repo: scq-ai-workbench
    path: "D:\\\\Users\\\\vox1814\\\\Desktop\\\\AIspace\\\\workbench\\\\260608-QEworkspace主应用"
    labels:
      - wf:backlog
      - wf:doing
      - wf:blocked
  - id: pqe-platform
    name: PQE/问题平台
    owner: Eris-ZZX
    repo: PQE-platform
    labels:
      - wf:review
columns:
  - key: backlog
    title: 待办
    label: wf:backlog
`;
  const doc = parseYaml(yaml);
  assert.equal(doc.repos.length, 2);
  assert.equal(doc.repos[0].id, 'qe-workbench');
  assert.equal(doc.repos[0].name, 'QE工作台');
  assert.equal(doc.repos[0].repo, 'scq-ai-workbench');
  // Windows 双反斜杠路径
  assert.equal(doc.repos[0].path, 'D:\\Users\\vox1814\\Desktop\\AIspace\\workbench\\260608-QEworkspace主应用');
  assert.deepEqual(doc.repos[0].labels, ['wf:backlog', 'wf:doing', 'wf:blocked']);
  assert.deepEqual(doc.repos[1].labels, ['wf:review']);
  assert.deepEqual(doc.columns[0], { key: 'backlog', title: '待办', label: 'wf:backlog' });
});

test('parseYaml: 行尾注释与内联注释', () => {
  const doc = parseYaml('a: 1 # note\nb: "2" # trailing\n');
  assert.equal(doc.a, '1');
  assert.equal(doc.b, '2');
});

test('extractSections: ## 任务 / ## 结论 / ## 数据备注', () => {
  const body = `## 任务\n做 A 和 B\n\n## 结论\n已完成，等待验收\n\n## 数据备注\ndata from x`;
  const s = extractSections(body);
  assert.equal(s.task, '做 A 和 B');
  assert.equal(s.conclusion, '已完成，等待验收');
  assert.equal(s.dataNote, 'data from x');
});

test('extractSections: 无任何分节返回 null', () => {
  const s = extractSections('plain body no sections');
  assert.equal(s.task, null);
  assert.equal(s.conclusion, null);
  assert.equal(s.dataNote, null);
});

test('extractLinkedPRNumbers: pull/N 链接 + 关键字 + 关联行', () => {
  const body = `## 任务\n参考 https://github.com/Eris-ZZX/PQE-platform/pull/88\n\n## 结论\ncloses #42（PR）\nfixes #7\n关联 PR：#12、#9\n相关 #3`;
  const nums = extractLinkedPRNumbers(body);
  assert.ok(nums.includes(88), 'pull/88 应被提取');
  assert.ok(nums.includes(42), 'closes #42 应被提取');
  assert.ok(nums.includes(7), 'fixes #7 应被提取');
  assert.ok(nums.includes(12), '关联 PR：#12 应被提取');
  assert.ok(nums.includes(9), '关联 PR：#12、#9 应被提取');
  assert.ok(nums.includes(3), '相关 #3 应被提取');
  assert.equal(nums.length, 6, '应去重且恰好 6 个');
});

test('clamp: 截断超长文本', () => {
  const long = 'x'.repeat(3000);
  const out = clamp(long, 2000);
  assert.equal(out.length, 2000 + '…（已截断）'.length);
  assert.ok(out.endsWith('…（已截断）'));
  assert.equal(clamp(null), null);
});

test('normalizeIssue + buildBoard: 分列与排序', () => {
  const repo = { id: 'qe', name: 'QE工作台', owner: 'Eris-ZZX', repo: 'scq-ai-workbench' };
  const mkIssue = (n, wf, updatedAt, assignees = []) => ({
    number: n,
    title: `Issue ${n}`,
    body: '## 结论\nok',
    state: 'open',
    labels: [{ name: wf }],
    assignees: assignees.map((a) => ({ login: a })),
    html_url: `https://github.com/Eris-ZZX/scq-ai-workbench/issues/${n}`,
    updated_at: updatedAt,
  });
  const config = {
    columns: [
      { key: 'backlog', title: '待办', label: 'wf:backlog' },
      { key: 'doing', title: '进行中', label: 'wf:doing' },
      { key: 'review', title: '评审中', label: 'wf:review' },
      { key: 'done', title: '已完成', label: 'wf:done' },
      { key: 'blocked', title: '阻塞', label: 'wf:blocked' },
    ],
  };
  const issues = [
    normalizeIssue(repo, mkIssue(1, 'wf:doing', '2026-10-27T10:00:00Z', ['alice'])),
    normalizeIssue(repo, mkIssue(2, 'wf:done', '2026-10-27T11:00:00Z')),
    normalizeIssue(repo, mkIssue(3, 'wf:doing', '2026-10-27T09:00:00Z')),
    normalizeIssue(repo, mkIssue(4, 'wf:blocked', '2026-10-27T12:00:00Z')),
  ];
  const board = buildBoard(config, issues);
  const doing = board.columns.find((c) => c.key === 'doing');
  const done = board.columns.find((c) => c.key === 'done');
  const blocked = board.columns.find((c) => c.key === 'blocked');
  assert.equal(doing.rows.length, 2);
  assert.equal(doing.rows[0].number, 1, 'doing 列按更新时间倒序');
  assert.equal(doing.rows[0].assignees[0], 'alice');
  assert.equal(doing.rows[0].conclusion, 'ok');
  assert.equal(done.rows.length, 1);
  assert.equal(blocked.rows.length, 1);
});

test('buildBoard: 无 wf 的 issue 不进看板', () => {
  const repo = { id: 'qe', owner: 'Eris-ZZX', repo: 'scq-ai-workbench' };
  const issue = {
    number: 9,
    title: 'no wf',
    body: '',
    state: 'open',
    labels: [],
    assignees: [],
    updated_at: '2026-10-27T10:00:00Z',
  };
  const config = { columns: WORKFLOW_LABELS.map((key) => ({ key, title: key, label: key })) };
  const board = buildBoard(config, [normalizeIssue(repo, issue)]);
  const total = board.columns.reduce((acc, c) => acc + c.rows.length, 0);
  assert.equal(total, 0);
});

// ---- 已完成列：closed + wf:done 补充 ----

const DAY_MS = 24 * 60 * 60 * 1000;
const NOW = Date.parse('2026-11-02T00:00:00Z');

function isoDaysAgo(days) {
  return new Date(NOW - days * DAY_MS).toISOString();
}

const closedRepo = { id: 'pqe', name: 'PQE/问题平台', owner: 'Eris-ZZX', repo: 'PQE-platform' };

function mkRaw(n, wf, opts = {}) {
  return {
    number: n,
    title: `Issue ${n}`,
    body: '## 结论\nok',
    state: opts.state || 'open',
    labels: opts.labels || [{ name: wf }],
    assignees: [],
    html_url: `https://github.com/Eris-ZZX/PQE-platform/issues/${n}`,
    updated_at: opts.updatedAt || isoDaysAgo(4),
    created_at: isoDaysAgo(30),
    closed_at: opts.state === 'closed'
      ? ('closedAt' in opts ? opts.closedAt : isoDaysAgo(2))
      : null,
  };
}

const closedConfig = {
  columns: [
    { key: 'backlog', title: '待办', label: 'wf:backlog' },
    { key: 'doing', title: '进行中', label: 'wf:doing' },
    { key: 'review', title: '评审中', label: 'wf:review' },
    { key: 'done', title: '已完成', label: 'wf:done' },
    { key: 'blocked', title: '阻塞', label: 'wf:blocked' },
  ],
};

function rowsOf(board, key) {
  return board.columns.find((c) => c.key === key).rows;
}

test('closed + wf:done 在窗口内 → 进 done 列，state 归一化为 closed', () => {
  const closed = [normalizeIssue(closedRepo, mkRaw(1, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(3) }))];
  const picked = selectDoneClosed(closed, { doneClosedDays: 14, now: NOW });
  assert.equal(picked.length, 1);
  assert.equal(picked[0].state, 'closed');

  const board = buildBoard(closedConfig, mergeIssues([], picked));
  const done = rowsOf(board, 'done');
  assert.equal(done.length, 1);
  assert.equal(done[0].number, 1);
  assert.equal(done[0].state, 'closed');
});

test('closed + wf:done 超出窗口 → 丢弃', () => {
  const closed = [normalizeIssue(closedRepo, mkRaw(2, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(15) }))];
  assert.equal(selectDoneClosed(closed, { doneClosedDays: 14, now: NOW }).length, 0);
  // 窗口外但在 14 天边界内（13.9 天）应保留
  const edge = [normalizeIssue(closedRepo, mkRaw(3, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(13.9) }))];
  assert.equal(selectDoneClosed(edge, { doneClosedDays: 14, now: NOW }).length, 1);
  // 自定义窗口：30 天时窗口内的 20 天项应保留
  const wide = [normalizeIssue(closedRepo, mkRaw(4, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(20) }))];
  assert.equal(selectDoneClosed(wide, { doneClosedDays: 30, now: NOW }).length, 1);
});

test('closed 但无 wf:done / 无 closed_at → 不进 done 列', () => {
  const noWf = normalizeIssue(closedRepo, mkRaw(5, 'x', { state: 'closed', labels: [{ name: 'bug' }] }));
  const noClosedAt = normalizeIssue(closedRepo, mkRaw(6, 'wf:done', { state: 'closed', closedAt: null }));
  assert.equal(noWf.wf, undefined);
  assert.equal(selectDoneClosed([noWf], { doneClosedDays: 14, now: NOW }).length, 0);
  assert.equal(selectDoneClosed([noClosedAt], { doneClosedDays: 14, now: NOW }).length, 0);
});

test('closed 侧按 label 准入：wf:done 即便不是 wf 首个命中项也算入', () => {
  // labels 顺序里 wf:backlog 排在前面：wf 字段会取 backlog，但 closed 准入看 label 全量。
  const odd = normalizeIssue(
    closedRepo,
    mkRaw(30, null, {
      state: 'closed',
      labels: [{ name: 'wf:backlog' }, { name: 'wf:done' }],
      closedAt: isoDaysAgo(1),
    }),
  );
  assert.equal(odd.wf, 'wf:backlog');
  assert.equal(selectDoneClosed([odd], { doneClosedDays: 14, now: NOW }).length, 1);
});

test('open + closed 同号去重（open 优先），done 列只留一条', () => {
  const openDone = normalizeIssue(closedRepo, mkRaw(7, 'wf:done'));
  const closedDone = normalizeIssue(closedRepo, mkRaw(7, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(1) }));
  const merged = mergeIssues([openDone], [closedDone]);
  assert.equal(merged.length, 1);
  assert.equal(merged[0].state, 'open', 'open 优先');

  const board = buildBoard(closedConfig, mergeIssues([openDone], [closedDone]));
  assert.equal(rowsOf(board, 'done').length, 1);
});

test('其它列不受 closed 影响：closed 非 wf:done 不进任何列', () => {
  const openDoing = normalizeIssue(closedRepo, mkRaw(8, 'wf:doing'));
  const closedDoing = normalizeIssue(closedRepo, mkRaw(9, 'wf:doing', { state: 'closed', closedAt: isoDaysAgo(1) }));
  const closedBacklog = normalizeIssue(closedRepo, mkRaw(10, 'wf:backlog', { state: 'closed', closedAt: isoDaysAgo(1) }));
  const closedPicked = selectDoneClosed([closedDoing, closedBacklog], { doneClosedDays: 14, now: NOW });
  assert.equal(closedPicked.length, 0, 'closed 只能从 wf:done 侧进入 done 列');

  const board = buildBoard(closedConfig, mergeIssues([openDoing], closedPicked));
  assert.equal(rowsOf(board, 'doing').length, 1);
  assert.equal(rowsOf(board, 'backlog').length, 0);
  assert.equal(rowsOf(board, 'review').length, 0);
  assert.equal(rowsOf(board, 'blocked').length, 0);
});

test('buildBoard 兜底：绕过 selectDoneClosed 的 closed 非 done 项也不上任何列', () => {
  const closedDoing = normalizeIssue(closedRepo, mkRaw(20, 'wf:doing', { state: 'closed', closedAt: isoDaysAgo(1) }));
  const closedDone = normalizeIssue(closedRepo, mkRaw(21, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(1) }));
  const board = buildBoard(closedConfig, [closedDoing, closedDone]);
  assert.equal(rowsOf(board, 'doing').length, 0, 'closed 不能进 doing');
  assert.equal(rowsOf(board, 'done').length, 1, 'closed + wf:done 仍进 done');
  assert.equal(rowsOf(board, 'done')[0].number, 21);
});

test('done 列 open 与 closed 混排，按 updatedAt 倒序', () => {
  const openDone = normalizeIssue(closedRepo, mkRaw(11, 'wf:done', { updatedAt: isoDaysAgo(5) }));
  const closedDone = normalizeIssue(
    closedRepo,
    mkRaw(12, 'wf:done', { state: 'closed', closedAt: isoDaysAgo(2), updatedAt: isoDaysAgo(2) }),
  );
  const picked = selectDoneClosed([closedDone], { doneClosedDays: 14, now: NOW });
  const board = buildBoard(closedConfig, mergeIssues([openDone], picked));
  const done = rowsOf(board, 'done');
  assert.deepEqual(done.map((r) => r.number), [12, 11], '最新更新在前，open/closed 混排');
  assert.deepEqual(done.map((r) => r.state), ['closed', 'open']);
});

test('normalizeState: 只认 open / closed', () => {
  assert.equal(normalizeState('closed'), 'closed');
  assert.equal(normalizeState('CLOSED'), 'closed');
  assert.equal(normalizeState('open'), 'open');
  assert.equal(normalizeState(undefined), 'open');
  assert.equal(normalizeState('weird'), 'open');
});

test('config: doneClosedDays 优先级（env > yaml > 14）与非法回落', () => {
  assert.equal(resolveDoneClosedDays('30', undefined), 30);
  assert.equal(resolveDoneClosedDays(undefined, '7'), 7);
  assert.equal(resolveDoneClosedDays('30', '5'), 5, 'env 优先');
  assert.equal(resolveDoneClosedDays(undefined, undefined), 14);
  assert.equal(resolveDoneClosedDays('abc', 'xyz'), 14, '非法回落 14');
  assert.equal(resolveDoneClosedDays('0', '-3'), 14, '非正整数回落 14');
  assert.equal(resolveDoneClosedDays('3.5', undefined), 14, '小数回落 14');
  assert.equal(parseDoneClosedDays('21'), 21);
  assert.equal(parseDoneClosedDays(''), null);
});
