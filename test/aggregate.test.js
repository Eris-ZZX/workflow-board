'use strict';
// 端到端聚合回归：起本地 stub GitHub（随机端口）→ 走 collectIssues + buildBoard 全链路，
// 验证「已完成」列的 closed+wf:done 补充、窗口过滤、去重，以及其它列只收 open。
const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const { loadConfig } = require('../server/config');
const { collectIssues } = require('../server/aggregate');
const { buildBoard } = require('../server/board');
const stub = require('./fixtures/stub-github');

let baseUrl = '';

before(async () => {
  const port = await stub.listen(0);
  baseUrl = `http://127.0.0.1:${port}`;
  process.env.GITHUB_API = baseUrl;
});

after(async () => {
  delete process.env.GITHUB_API;
  await stub.close();
});

function testConfig() {
  const cfg = loadConfig(path.join(__dirname, 'fixtures', 'repos.test.yaml'));
  return { ...cfg, doneClosedDays: 14 };
}

function rowsOf(board, key) {
  return board.columns.find((c) => c.key === key).rows;
}

test('e2e: done 列含窗口内 closed+wf:done，窗口外与无 wf:done 的 closed 不上板', async () => {
  const config = testConfig();
  const issues = await collectIssues(config);
  const board = buildBoard(config, issues);
  const done = rowsOf(board, 'done');
  const doneNums = done.map((r) => r.number).sort((a, b) => a - b);

  // 106 = open+wf:done（scq-ai-workbench）、201 = open+wf:done（PQE）
  // 107/206 = 窗口内 closed+wf:done
  assert.deepEqual(doneNums, [106, 107, 201, 206], 'done 列 = open+wf:done + 窗口内 closed+wf:done');
  // 108 超出 14 天窗口、207 是 closed 但未挂 wf:done
  assert.ok(!doneNums.includes(108), '窗口外 closed 不上板');
  assert.ok(!doneNums.includes(207), 'closed 非 wf:done 不上板');

  const closedRows = done.filter((r) => r.state === 'closed');
  assert.deepEqual(closedRows.map((r) => r.number).sort((a, b) => a - b), [107, 206]);
  assert.ok(closedRows.every((r) => r.closedAt), 'closed 行带 closedAt');

  // 排序：updatedAt 倒序
  for (let i = 1; i < done.length; i += 1) {
    assert.ok(done[i - 1].updatedAt >= done[i].updatedAt, 'done 列按 updatedAt 倒序');
  }
});

test('e2e: 其它列只收 open issue', async () => {
  const config = testConfig();
  const board = buildBoard(config, await collectIssues(config));
  for (const key of ['backlog', 'doing', 'review', 'blocked']) {
    assert.ok(
      rowsOf(board, key).every((r) => r.state === 'open'),
      `${key} 列必须只含 open`,
    );
  }
  assert.equal(rowsOf(board, 'doing').length, 3);
  assert.equal(rowsOf(board, 'backlog').length, 2);
  assert.equal(rowsOf(board, 'review').length, 2);
  assert.equal(rowsOf(board, 'blocked').length, 2);
});

test('e2e: 无同号重复（open/closed 混合去重）', async () => {
  const config = testConfig();
  const board = buildBoard(config, await collectIssues(config));
  const ids = board.columns.flatMap((c) => c.rows.map((r) => r.id));
  assert.equal(new Set(ids).size, ids.length, '全板 id 唯一');
  assert.equal(board.total, ids.length, 'total 与实际上板行数一致');
});

test('e2e: DONE_CLOSED_DAYS 收紧窗口后，窗口外 closed 进一步被丢弃', async () => {
  const config = { ...testConfig(), doneClosedDays: 2 };
  const done = rowsOf(buildBoard(config, await collectIssues(config)), 'done');
  const nums = done.map((r) => r.number);
  assert.ok(nums.includes(206), '1 天前关闭的仍在 2 天窗口内');
  assert.ok(!nums.includes(107), '3 天前关闭的超出 2 天窗口');
});

test('e2e: closed 侧拉取失败时降级，open 数据仍上板', async () => {
  const config = testConfig();
  const errors = [];
  stub.fail.closed = true;
  try {
    const issues = await collectIssues(config, { onClosedError: (err) => errors.push(err) });
    assert.equal(errors.length, 2, '两个仓各降级一次');
    const board = buildBoard(config, issues);
    // closed 补充块整体缺失，但 open+wf:done 仍在
    const doneNums = rowsOf(board, 'done').map((r) => r.number).sort((a, b) => a - b);
    assert.deepEqual(doneNums, [106, 201], 'closed 拉取失败时只剩 open+wf:done');
    assert.ok(rowsOf(board, 'doing').length === 3, '其它列完全不受影响');
  } finally {
    stub.fail.closed = false;
  }
});
