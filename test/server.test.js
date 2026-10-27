'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');

const { parseYaml, parseScalar } = require('../server/yaml');
const { extractSections, extractLinkedPRNumbers, clamp } = require('../server/markdown');
const { normalizeIssue, buildBoard, WORKFLOW_LABELS } = require('../server/board');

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
