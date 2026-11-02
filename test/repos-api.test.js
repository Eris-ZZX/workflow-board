'use strict';
// 「配置跟踪仓」回归：repos.yaml 合并写回 / 可见仓列表 / GET|PUT /api/repos 与热重载。
// 全部走真实 HTTP（临时 REPOS_YAML + 本地 stub GitHub），不碰仓库里的 repos.yaml。
const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const { parseYaml } = require('../server/yaml');
const {
  normalizeDesiredRepos,
  mergeReposYaml,
  parseTrackedEntries,
  saveReposYaml,
} = require('../server/repos');
const { listVisibleRepos } = require('../server/github');
const stub = require('./fixtures/stub-github');

const REPO_ROOT = path.join(__dirname, '..');
const REAL_YAML = fs.readFileSync(path.join(REPO_ROOT, 'repos.yaml'), 'utf8');

const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repos-'));
const yamlPath = path.join(tmpDir, 'repos.yaml');
fs.writeFileSync(yamlPath, REAL_YAML, 'utf8');

let base = '';
let startServer;
let server;
let savedTokens;

function writeYaml(text) {
  fs.writeFileSync(yamlPath, text, 'utf8');
}

function resetYaml() {
  writeYaml(REAL_YAML);
}

async function api(method, pathname, body) {
  const resp = await fetch(`${base}${pathname}`, {
    method,
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await resp.text();
  let json;
  try {
    json = JSON.parse(text);
  } catch {
    json = null;
  }
  return { status: resp.status, json, text, headers: resp.headers };
}

before(async () => {
  const port = await stub.listen(0);
  process.env.GITHUB_API = `http://127.0.0.1:${port}`;
  process.env.REPOS_YAML = yamlPath;
  // 测试里不带真实 token：可见仓列表走 stub 的 /users/{owner}/repos 分支，
  // 同时验证「响应里没有 token」这条硬要求。
  savedTokens = { GITHUB_TOKEN: process.env.GITHUB_TOKEN, GH_TOKEN: process.env.GH_TOKEN };
  delete process.env.GITHUB_TOKEN;
  delete process.env.GH_TOKEN;

  // index.js 在 require 时就加载配置，端口用 0 由系统分配。
  startServer = require('../server/index').startServer;
  const actual = await startServer(0);
  base = `http://127.0.0.1:${actual}`;
  server = require('../server/index').server;
});

after(async () => {
  resetYaml();
  delete process.env.GITHUB_API;
  delete process.env.REPOS_YAML;
  if (savedTokens.GITHUB_TOKEN === undefined) delete process.env.GITHUB_TOKEN;
  else process.env.GITHUB_TOKEN = savedTokens.GITHUB_TOKEN;
  if (savedTokens.GH_TOKEN === undefined) delete process.env.GH_TOKEN;
  else process.env.GH_TOKEN = savedTokens.GH_TOKEN;
  await new Promise((resolve) => (server.listening ? server.close(resolve) : resolve()));
  await stub.close();
  fs.rmSync(tmpDir, { recursive: true, force: true });
});

// ---- 纯函数：合并写回 ----

test('mergeReposYaml: 保留 columns / doneClosedDays / 文件头注释与既有仓原文', () => {
  const desired = normalizeDesiredRepos([
    { owner: 'Eris-ZZX', repo: 'scq-ai-workbench' },
    { owner: 'Eris-ZZX', repo: 'PQE-platform' },
    { owner: 'Eris-ZZX', repo: 'workflow-board' },
    { owner: 'Eris-ZZX', repo: 'brand-new', name: '新仓' },
  ]);
  const merged = mergeReposYaml(REAL_YAML, desired);

  const doc = parseYaml(merged.text);
  assert.deepEqual(doc.repos.map((r) => r.id), [
    'qe-workbench', 'pqe-platform', 'workflow-board', 'brand-new',
  ]);
  assert.equal(doc.doneClosedDays, '14', '顶层 doneClosedDays 必须保留');
  assert.equal(doc.columns.length, 5, 'columns 必须保留');
  assert.ok(merged.text.includes('# 通用工作流看板 — 多仓配置骨架'), '文件头注释必须保留');
  assert.ok(
    merged.text.includes('D:\\\\Users\\\\vox1814\\\\Desktop\\\\PQE-platform-20260818'),
    '既有仓的 path 必须原样保留',
  );
  assert.deepEqual(merged.added, ['Eris-ZZX/brand-new']);
  assert.deepEqual(merged.removed, []);
});

test('mergeReposYaml: 新仓套默认 wf labels，path 可空', () => {
  const desired = normalizeDesiredRepos([{ owner: 'acme', repo: 'widgets' }]);
  const merged = mergeReposYaml('repos:\ncolumns:\n  - key: backlog\n    label: wf:backlog\n', desired);
  const doc = parseYaml(merged.text);
  assert.equal(doc.repos.length, 1);
  assert.equal(doc.repos[0].id, 'widgets');
  assert.equal(doc.repos[0].name, 'widgets');
  assert.equal(doc.repos[0].path, undefined, 'path 可空（不写该字段）');
  assert.deepEqual(doc.repos[0].labels, [
    'wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked',
  ]);
  assert.equal(doc.columns.length, 1, 'columns 仍保留');
});

test('mergeReposYaml: 移除仓只删它自己，其余原文不变；重复执行幂等', () => {
  const desired = normalizeDesiredRepos([
    { owner: 'Eris-ZZX', repo: 'scq-ai-workbench' },
    { owner: 'Eris-ZZX', repo: 'workflow-board' },
  ]);
  const once = mergeReposYaml(REAL_YAML, desired);
  const twice = mergeReposYaml(once.text, desired);

  assert.deepEqual(once.removed, ['Eris-ZZX/PQE-platform']);
  assert.equal(once.text, twice.text, '同一请求重复写回结果应稳定');

  const doc = parseYaml(once.text);
  assert.deepEqual(doc.repos.map((r) => r.repo), ['scq-ai-workbench', 'workflow-board']);
  assert.equal(doc.columns.length, 5);
  assert.ok(once.text.includes('D:\\\\Users\\\\vox1814\\\\Desktop\\\\AIspace\\\\workbench\\\\workflow-board'));
});

test('mergeReposYaml: 特殊字符 name 能被 YAML 读回', () => {
  const merged = mergeReposYaml(
    'repos:\ncolumns:\n  - key: backlog\n    label: wf:backlog\n',
    normalizeDesiredRepos([{ owner: 'acme', repo: 'x', name: 'A: b#c "q"' }]),
  );
  assert.equal(parseYaml(merged.text).repos[0].name, 'A: b#c "q"');
});

test('normalizeDesiredRepos: 去重键大小写不敏感，非法 body 抛 4xx', () => {
  const list = normalizeDesiredRepos([
    { owner: 'Eris-ZZX', repo: 'Workflow-Board' },
    { owner: 'eris-zzx', repo: 'workflow-board' },
  ]);
  assert.equal(list.length, 1, '大小写不同视为同一仓');
  assert.equal(list[0].owner, 'Eris-ZZX', '先出现者胜');

  const bad = [
    undefined,
    'not-an-array',
    [],
    [{ repo: 'x' }],
    [{ owner: 'a', repo: '' }],
    [{ owner: 'a b', repo: 'x' }],
    [{ owner: 'a', repo: '../etc' }],
    [{ owner: 'a', repo: 'x', name: 42 }],
    [{ owner: 'a', repo: 'x', path: {} }],
  ];
  for (const input of bad) {
    assert.throws(() => normalizeDesiredRepos(input), (err) => err.status === 400, `应拒绝: ${JSON.stringify(input)}`);
  }
});

test('saveReposYaml: 落盘后可解析，且 parseTrackedEntries 与请求一致', () => {
  const file = path.join(tmpDir, 'save-check.yaml');
  fs.writeFileSync(file, REAL_YAML, 'utf8');
  const desired = normalizeDesiredRepos([
    { owner: 'Eris-ZZX', repo: 'workflow-board' },
    { owner: 'Eris-ZZX', repo: 'added-repo', name: '新增' },
  ]);
  const saved = saveReposYaml(file, desired);
  assert.deepEqual(saved.added, ['Eris-ZZX/added-repo']);
  const text = fs.readFileSync(file, 'utf8');
  assert.deepEqual(
    parseTrackedEntries(text).map((e) => e.key),
    ['eris-zzx/workflow-board', 'eris-zzx/added-repo'],
  );
  assert.equal(parseYaml(text).doneClosedDays, '14');
});

// ---- GitHub 可见仓列表 ----

test('listVisibleRepos: 裁剪字段、分页拉全，且不含 token', async () => {
  const repos = await listVisibleRepos({ owner: 'Eris-ZZX', maxPages: 3 });
  assert.equal(repos.length, stub.visibleRepos.length, '两页应全部拉回');
  const first = repos.find((r) => r.fullName === 'Eris-ZZX/workflow-board');
  assert.ok(first, '应包含 workflow-board');
  assert.deepEqual(
    Object.keys(first).sort(),
    ['archived', 'defaultBranch', 'description', 'fork', 'fullName', 'htmlUrl', 'owner', 'private', 'pushedAt', 'repo', 'updatedAt'],
  );
  assert.ok(!JSON.stringify(repos).toLowerCase().includes('bearer'), '响应里不得出现鉴权头');
});

test('githubGet: 按 Link rel="next" 自动翻页', async () => {
  const { githubGet } = require('../server/github');
  const all = await githubGet(`${process.env.GITHUB_API}/user/repos`, { pageSize: 2, maxPages: 5 });
  assert.equal(all.length, stub.visibleRepos.length, 'pageSize=2 时应翻满全部页');
  assert.deepEqual(all.map((r) => r.full_name).sort(), stub.visibleRepos.map((r) => r.full_name).sort());
});

test('GET /api/github/repos: 标出 tracked，并支持 q 搜索与分页', async () => {
  const all = await api('GET', '/api/github/repos?perPage=100');
  assert.equal(all.status, 200);
  assert.equal(all.json.ok, true);
  assert.equal(all.json.total, stub.visibleRepos.length);

  const trackedNames = all.json.items.filter((r) => r.tracked).map((r) => r.fullName).sort();
  assert.deepEqual(trackedNames, [
    'Eris-ZZX/PQE-platform', 'Eris-ZZX/scq-ai-workbench', 'Eris-ZZX/workflow-board',
  ], 'repos.yaml 里的三仓应标 tracked');
  assert.equal(all.json.trackedCount, 3);
  assert.ok(all.json.items[0].tracked, '已跟踪仓排在最前');
  assert.ok(!('token' in all.json) && !all.text.includes('Bearer'), '响应不得含 token');

  const searched = await api('GET', '/api/github/repos?q=pqe');
  assert.equal(searched.json.total, 1);
  assert.equal(searched.json.items[0].fullName, 'Eris-ZZX/PQE-platform');

  const paged = await api('GET', '/api/github/repos?perPage=2&page=2');
  assert.equal(paged.json.items.length, 2);
  assert.equal(paged.json.page, 2);
  assert.equal(paged.json.hasMore, false);
  assert.equal(paged.json.total, 4);

  assert.equal((await api('GET', '/api/github/repos?page=0')).status, 400);
  assert.equal((await api('GET', '/api/github/repos?perPage=-1')).status, 400);
});

// ---- GET / PUT /api/repos 与热重载 ----

test('GET /api/repos: 返回当前跟踪列表（与 repos.yaml 一致）', async () => {  resetYaml();
  const res = await api('GET', '/api/repos');
  assert.equal(res.status, 200);
  assert.equal(res.json.ok, true);
  assert.equal(res.json.repos.length, 3);
  assert.deepEqual(res.json.repos.map((r) => r.fullName), [
    'Eris-ZZX/scq-ai-workbench', 'Eris-ZZX/PQE-platform', 'Eris-ZZX/workflow-board',
  ]);
  assert.equal(res.json.doneClosedDays, 14);
  assert.ok(!res.text.includes('token'), '响应不得含 token 字段');
});

test('PUT /api/repos: 合并写回 + 热重载（health/board 立刻反映新仓）', async () => {
  resetYaml();

  const healthBefore = await api('GET', '/api/health');
  assert.equal(healthBefore.json.repos.length, 3);

  const put = await api('PUT', '/api/repos', {
    repos: [
      { owner: 'Eris-ZZX', repo: 'scq-ai-workbench' },
      { owner: 'Eris-ZZX', repo: 'PQE-platform' },
      { owner: 'Eris-ZZX', repo: 'workflow-board' },
      { owner: 'other-org', repo: 'some-lib', name: '另一个仓' },
    ],
  });
  assert.equal(put.status, 200);
  assert.equal(put.json.ok, true);
  assert.equal(put.json.reloaded, true);
  assert.deepEqual(put.json.added, ['other-org/some-lib']);
  assert.deepEqual(put.json.removed, []);
  assert.equal(put.json.repos.length, 4);

  // 文件层面：新增仓在盘上，且顶层配置没丢。
  const onDisk = parseYaml(fs.readFileSync(yamlPath, 'utf8'));
  assert.equal(onDisk.repos.length, 4);
  assert.equal(onDisk.repos[3].repo, 'some-lib');
  assert.equal(onDisk.repos[3].name, '另一个仓');
  assert.deepEqual(onDisk.repos[3].labels, [
    'wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked',
  ]);
  assert.equal(onDisk.doneClosedDays, '14', 'columns/doneClosedDays 不能丢');
  assert.equal(onDisk.columns.length, 5);
  assert.ok(fs.readFileSync(yamlPath, 'utf8').includes('D:\\\\Users\\\\vox1814\\\\Desktop\\\\PQE-platform-20260818'));

  // 热重载：无需重启，health 立刻看到新仓。
  const healthAfter = await api('GET', '/api/health');
  assert.deepEqual(healthAfter.json.repos.map((r) => r.repo).sort(), [
    'Eris-ZZX/PQE-platform',
    'Eris-ZZX/scq-ai-workbench',
    'Eris-ZZX/workflow-board',
    'other-org/some-lib',
  ]);

  // board 也用新列表（stub 对 some-lib 无 issue，但仓清单已生效）。
  const board = await api('GET', '/api/board');
  assert.equal(board.status, 200);
  assert.ok(board.json.ok);

  // 再删回一个仓：热重载同样立即生效。
  const back = await api('PUT', '/api/repos', {
    repos: [
      { owner: 'Eris-ZZX', repo: 'scq-ai-workbench' },
      { owner: 'Eris-ZZX', repo: 'PQE-platform' },
      { owner: 'Eris-ZZX', repo: 'workflow-board' },
    ],
  });
  assert.equal(back.status, 200);
  assert.deepEqual(back.json.removed, ['other-org/some-lib']);
  const healthBack = await api('GET', '/api/health');
  assert.equal(healthBack.json.repos.length, 3);
  assert.ok(!healthBack.json.repos.some((r) => r.repo === 'some-lib'));
});

test('PUT /api/repos: 保留既有仓的 path / name（合并而非覆盖）', async () => {
  resetYaml();
  const put = await api('PUT', '/api/repos', {
    repos: [
      // 只给 owner/repo，模拟前端勾选（不带 path/name）
      { owner: 'Eris-ZZX', repo: 'PQE-platform' },
    ],
  });
  assert.equal(put.status, 200);
  const kept = put.json.repos.find((r) => r.repo === 'PQE-platform');
  assert.equal(kept.name, 'PQE/问题平台', '既有 name 保留');
  assert.equal(kept.path, 'D:\\Users\\vox1814\\Desktop\\PQE-platform-20260818', '既有 path 保留');
  assert.equal(put.json.removed.length, 2);
  resetYaml();
});

test('PUT /api/repos: 非法 body 返回 4xx 且不动文件', async () => {
  resetYaml();
  const before = fs.readFileSync(yamlPath, 'utf8');

  const cases = [
    { repos: [] },
    { repos: 'nope' },
    { repos: [{ owner: 'a' }] },
    {},
  ];
  for (const body of cases) {
    const res = await api('PUT', '/api/repos', body);
    assert.ok(res.status >= 400 && res.status < 500, `${JSON.stringify(body)} 应 4xx，实际 ${res.status}`);
    assert.equal(res.json.ok, false);
    assert.ok(res.json.error);
  }
  assert.equal(fs.readFileSync(yamlPath, 'utf8'), before, '非法请求不得改文件');

  // 非 JSON 体
  const resp = await fetch(`${base}/api/repos`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: '{not json',
  });
  assert.equal(resp.status, 400);
  assert.equal((await resp.json()).ok, false);
});

test('PUT /api/repos: 大小写不敏感去重后写回', async () => {
  resetYaml();
  const res = await api('PUT', '/api/repos', {
    repos: [
      { owner: 'eris-zzx', repo: 'workflow-board' },
      { owner: 'ERIS-ZZX', repo: 'Workflow-Board' },
    ],
  });
  assert.equal(res.status, 200);
  assert.equal(res.json.repos.length, 1);
  assert.equal(parseYaml(fs.readFileSync(yamlPath, 'utf8')).repos.length, 1);
  resetYaml();
});

test('PUT /api/repos: 目录不可写时报 500 且不破坏原文件', async () => {
  resetYaml();
  const before = fs.readFileSync(yamlPath, 'utf8');
  const roDir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-ro-'));
  const target = path.join(roDir, 'repos.yaml');
  fs.writeFileSync(target, before, 'utf8');
  fs.chmodSync(roDir, 0o500);
  const prev = process.env.REPOS_YAML;
  process.env.REPOS_YAML = target;
  try {
    const res = await api('PUT', '/api/repos', { repos: [{ owner: 'only', repo: 'one' }] });
    if (process.getuid && process.getuid() === 0) {
      // root 忽略目录权限，这一条不适用。
      assert.ok(res.status === 200 || res.status === 500);
    } else {
      assert.equal(res.status, 500);
      assert.equal(res.json.ok, false);
      assert.equal(fs.readFileSync(target, 'utf8'), before, '原文件保持不变');
    }
  } finally {
    process.env.REPOS_YAML = prev;
    fs.chmodSync(roDir, 0o700);
    fs.rmSync(roDir, { recursive: true, force: true });
  }
  resetYaml();
});

test('手工改动 repos.yaml 后 GET /api/repos 以磁盘为准', async () => {
  writeYaml(`repos:
  - id: only
    name: 唯一
    owner: acme
    repo: widgets
    labels:
      - wf:backlog
doneClosedDays: 7
columns:
  - key: backlog
    title: 待办
    label: wf:backlog
`);
  const res = await api('GET', '/api/repos');
  assert.equal(res.json.repos.length, 1);
  assert.equal(res.json.repos[0].fullName, 'acme/widgets');
  assert.equal(res.json.doneClosedDays, 7);
  resetYaml();
});

test('PUT /api/repos: 非本机调用默认拒绝', async () => {
  const { isLoopback } = require('../server/index');
  assert.equal(isLoopback({ socket: { remoteAddress: '127.0.0.1' } }), true);
  assert.equal(isLoopback({ socket: { remoteAddress: '::1' } }), true);
  assert.equal(isLoopback({ socket: { remoteAddress: '::ffff:127.0.0.1' } }), true);
  assert.equal(isLoopback({ socket: { remoteAddress: '192.168.1.9' } }), false);
  assert.equal(isLoopback({}), false);

  // 本机请求在 ALLOW_REMOTE_WRITE 未设时也能写。
  resetYaml();
  const res = await api('PUT', '/api/repos', { repos: [{ owner: 'local', repo: 'write' }] });
  assert.equal(res.status, 200, '本机请求始终允许写入');
  resetYaml();
});

test('PUT 后 405 / 404 行为保持不变', async () => {
  assert.equal((await api('POST', '/api/repos', {})).status, 405);
  assert.equal((await api('DELETE', '/api/repos')).status, 405);
  assert.equal((await api('PUT', '/api/nope', {})).status, 404);
});
