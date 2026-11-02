'use strict';
// 跟踪仓选配：合并写回 repos.yaml、可见仓列表标记 tracked、热重载后 health/board 换新仓。
const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const http = require('node:http');

const { loadConfig, resolveDoneClosedDays } = require('../server/config');
const {
  DEFAULT_WF_LABELS,
  parseTrackedBody,
  applyTracked,
  mergeReposYaml,
} = require('../server/repos');
const { mapVisibleRepo } = require('../server/github');
const { startServer, stopServer, hotReloadConfig } = require('../server/index');
const stub = require('./fixtures/stub-github');

const TOKEN = 'ghp_SUPER_SECRET_TOKEN_15';
const prevEnv = {
  GITHUB_TOKEN: process.env.GITHUB_TOKEN,
  GH_TOKEN: process.env.GH_TOKEN,
  GITHUB_API: process.env.GITHUB_API,
  REPOS_YAML: process.env.REPOS_YAML,
};

const INITIAL_YAML = `# 头注释保留
# 不要丢

doneClosedDays: 21

repos:
  - id: qe-workbench
    name: 保留名
    owner: Eris-ZZX
    repo: scq-ai-workbench
    path: "D:\\\\Users\\\\keep"
    # 行内说明
    labels:
      - wf:backlog
      - wf:doing
      - wf:review
      - wf:done
      - wf:blocked

# 列注释保留
columns:
  - key: backlog
    title: 待办
    label: wf:backlog
  - key: doing
    title: 进行中
    label: wf:doing
  - key: review
    title: 评审中
    label: wf:review
  - key: done
    title: 已完成
    label: wf:done
  - key: blocked
    title: 阻塞
    label: wf:blocked
`;

let tmpDir = '';
let yamlPath = '';
let port = 0;

function setToken(token) {
  if (token) process.env.GITHUB_TOKEN = token;
  else delete process.env.GITHUB_TOKEN;
  delete process.env.GH_TOKEN;
}

function restoreEnv() {
  for (const [key, value] of Object.entries(prevEnv)) {
    if (value === undefined) delete process.env[key];
    else process.env[key] = value;
  }
}

function resetYaml(text = INITIAL_YAML) {
  fs.writeFileSync(yamlPath, text);
  hotReloadConfig();
}

function request(method, reqPath, body) {
  return new Promise((resolve, reject) => {
    const payload = body == null
      ? null
      : Buffer.from(typeof body === 'string' ? body : JSON.stringify(body));
    const req = http.request({
      host: '127.0.0.1',
      port,
      method,
      path: reqPath,
      headers: payload
        ? { 'Content-Type': 'application/json; charset=utf-8', 'Content-Length': payload.length }
        : {},
    }, (res) => {
      const chunks = [];
      res.on('data', (chunk) => chunks.push(chunk));
      res.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8');
        let json = null;
        try { json = JSON.parse(text); } catch { json = null; }
        resolve({ status: res.statusCode, text, json });
      });
    });
    req.on('error', reject);
    if (payload) req.end(payload);
    else req.end();
  });
}

function assertNoSecret(text) {
  assert.equal(text.includes(TOKEN), false, '响应不得含 token 原文');
  assert.equal(text.includes('SHOULD_NOT_PASS'), false, '响应不得透传 GitHub 对象上的 token 字段');
  assert.equal(/bearer/i.test(text), false, '响应不得出现 Authorization 字样');
}

before(async () => {
  tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-repos-'));
  yamlPath = path.join(tmpDir, 'repos.yaml');
  fs.writeFileSync(yamlPath, INITIAL_YAML);
  process.env.REPOS_YAML = yamlPath;
  const stubPort = await stub.listen(0);
  process.env.GITHUB_API = `http://127.0.0.1:${stubPort}`;
  setToken(TOKEN);
  port = await startServer(0, '127.0.0.1');
});

after(async () => {
  stub.fail.repos = 0;
  await stopServer();
  await stub.close();
  restoreEnv();
  fs.rmSync(tmpDir, { recursive: true, force: true });
});

test('parseTrackedBody: 去重、拒绝空列表与非法 owner/repo', () => {
  const dup = parseTrackedBody({
    repos: [
      { owner: 'Eris-ZZX', repo: 'Widget' },
      { owner: 'eris-zzx', repo: 'widget' },
    ],
  });
  assert.equal(dup.repos.length, 1);
  assert.equal(dup.repos[0].owner, 'Eris-ZZX');
  assert.ok(parseTrackedBody(null).error);
  assert.ok(parseTrackedBody({ repos: [] }).error);
  assert.ok(parseTrackedBody({ repos: 'nope' }).error);
  assert.ok(parseTrackedBody({ repos: [{ owner: 'a b', repo: 'ok' }] }).error);
  assert.ok(parseTrackedBody({ repos: [{ owner: '..', repo: 'ok' }] }).error);
  assert.ok(parseTrackedBody({ repos: [{ repo: 'only' }] }).error);
});

test('applyTracked: Eris-ZZX 排前，owner/repo 大小写不敏感', () => {
  const out = applyTracked(
    [
      { owner: 'other-org', repo: 'misc', fullName: 'other-org/misc', description: '', private: false, htmlUrl: 'http://x' },
      { owner: 'Eris-ZZX', repo: 'scq-ai-workbench', fullName: 'Eris-ZZX/scq-ai-workbench', description: 'QE', private: true, htmlUrl: 'http://y', token: 'nope' },
    ],
    [{ owner: 'eris-zzx', repo: 'SCQ-AI-WORKBENCH' }],
  );
  assert.equal(out[0].repo, 'scq-ai-workbench');
  assert.equal(out[0].tracked, true);
  assert.equal(out[0].private, true);
  assert.equal(out[1].tracked, false);
  assert.equal(Object.hasOwn(out[0], 'token'), false);
});

test('mapVisibleRepo: 只留白名单字段', () => {
  const mapped = mapVisibleRepo({
    name: 'workflow-board',
    full_name: 'Eris-ZZX/workflow-board',
    private: false,
    description: null,
    owner: { login: 'Eris-ZZX' },
    html_url: 'https://github.com/Eris-ZZX/workflow-board',
    token: TOKEN,
    permissions: { admin: true },
  });
  assert.deepEqual(Object.keys(mapped).sort(), ['description', 'fullName', 'htmlUrl', 'owner', 'private', 'repo']);
  assert.equal(JSON.stringify(mapped).includes(TOKEN), false);
});

test('mergeReposYaml: 保留头注释、doneClosedDays、columns，旧仓原文不动', () => {
  const source = `# 头注释保留

doneClosedDays: 21

repos:
  - id: keep-me
    name: 保留名
    owner: Eris-ZZX
    repo: scq-ai-workbench
    path: "D:\\\\Users\\\\keep"
    # 行内说明
    labels:
      - wf:backlog
      - wf:doing

# 列注释保留
columns:
  - key: backlog
    title: 待办
    label: wf:backlog
`;
  const added = mergeReposYaml(source, [
    { owner: 'eris-zzx', repo: 'SCQ-AI-WORKBENCH', name: 'SHOULD_NOT_OVERRIDE', id: '', path: null },
    { owner: 'Eris-ZZX', repo: 'widget-lab', name: 'PQE/问题平台', id: '', path: null },
  ]);
  assert.ok(added.startsWith('# 头注释保留'));
  assert.ok(added.includes('doneClosedDays: 21'));
  assert.ok(added.includes('# 列注释保留'));
  assert.ok(added.includes('title: 待办'));
  assert.ok(added.includes('# 行内说明'));
  assert.ok(added.includes('name: 保留名'));
  assert.equal(added.includes('SHOULD_NOT_OVERRIDE'), false);
  assert.equal(added.split('repo: scq-ai-workbench').length - 1, 1);

  const file = path.join(tmpDir, 'merge-unit.yaml');
  fs.writeFileSync(file, added);
  const cfg = loadConfig(file);
  assert.equal(cfg.doneClosedDays, resolveDoneClosedDays('21'));
  assert.equal(cfg.columns[0].title, '待办');
  assert.equal(cfg.repos.length, 2);
  assert.equal(cfg.repos[0].name, '保留名');
  assert.equal(cfg.repos[0].path, 'D:\\Users\\keep');
  assert.deepEqual(cfg.repos[0].labels, ['wf:backlog', 'wf:doing']);
  const fresh = cfg.repos[1];
  assert.equal(fresh.repo, 'widget-lab');
  assert.equal(fresh.name, 'PQE/问题平台');
  assert.equal(fresh.path, null);
  assert.deepEqual(fresh.labels, DEFAULT_WF_LABELS);

  const removed = mergeReposYaml(source, [
    { owner: 'Eris-ZZX', repo: 'widget-lab', name: '只留新仓', id: '', path: 'D:\\tmp\\a' },
  ]);
  assert.equal(removed.includes('保留名'), false);
  assert.ok(removed.includes('# 头注释保留'));
  assert.ok(removed.includes('# 列注释保留'));
  assert.ok(removed.includes('doneClosedDays: 21'));
  const removedFile = path.join(tmpDir, 'merge-removed.yaml');
  fs.writeFileSync(removedFile, removed);
  const removedCfg = loadConfig(removedFile);
  assert.equal(removedCfg.repos.length, 1);
  assert.equal(removedCfg.repos[0].path, 'D:\\tmp\\a');
  assert.deepEqual(removedCfg.repos[0].labels, DEFAULT_WF_LABELS);
});

test('mergeReposYaml: 成员不变时原文逐字保留（含仓库根 repos.yaml）', () => {
  const realPath = path.join(__dirname, '..', 'repos.yaml');
  const raw = fs.readFileSync(realPath, 'utf8');
  const cfg = loadConfig(realPath);
  const same = cfg.repos.map((repo) => ({
    owner: repo.owner,
    repo: repo.repo,
    name: 'ignored',
    id: '',
    path: null,
  }));
  assert.equal(mergeReposYaml(raw, same), raw);

  const crlf = INITIAL_YAML.replace(/\n/g, '\r\n');
  const sameInitial = [{ owner: 'Eris-ZZX', repo: 'scq-ai-workbench', name: '', id: '', path: null }];
  assert.equal(mergeReposYaml(crlf, sameInitial), crlf);
});

test('GET /api/github/repos: 标 tracked、Eris-ZZX 在前、分页，且响应无 token', async () => {
  resetYaml();
  const res = await request('GET', '/api/github/repos?q=&page=1');
  assert.equal(res.status, 200);
  assertNoSecret(res.text);
  assert.equal(res.json.ok, true);
  assert.equal(res.json.page, 1);
  assert.equal(res.json.perPage, 30);
  assert.equal(res.json.hasMore, true);
  assert.equal(res.json.repos.length, 30);
  let seenOther = false;
  for (const repo of res.json.repos) {
    const preferred = String(repo.owner).toLowerCase() === 'eris-zzx';
    if (!preferred) seenOther = true;
    else assert.equal(seenOther, false, 'Eris-ZZX 应排在其它 owner 之前');
    assert.deepEqual(
      Object.keys(repo).sort(),
      ['description', 'fullName', 'htmlUrl', 'owner', 'private', 'repo', 'tracked'],
    );
  }
  const tracked = res.json.repos.filter((repo) => repo.tracked);
  assert.deepEqual(tracked.map((repo) => repo.repo), ['scq-ai-workbench']);
  const board = res.json.repos.find((repo) => repo.repo === 'workflow-board');
  assert.equal(board.private, true);
  assert.equal(board.description, 'board [redacted]');

  const page2 = await request('GET', '/api/github/repos?page=2');
  assert.equal(page2.status, 200);
  assertNoSecret(page2.text);
  assert.equal(page2.json.hasMore, false);
  assert.equal(page2.json.repos.length, 1);

  const search = await request('GET', '/api/github/repos?q=widget&page=1');
  assert.equal(search.status, 200);
  assertNoSecret(search.text);
  assert.equal(search.json.repos.length, 1);
  assert.equal(search.json.repos[0].repo, 'widget-lab');
  assert.equal(search.json.repos[0].tracked, false);

  const searchTracked = await request('GET', '/api/github/repos?q=scq');
  assert.equal(searchTracked.json.repos[0].tracked, true);
});

test('GET /api/github/repos: 非法 page / 超长 q / 无 token / 上游 401', async () => {
  resetYaml();
  const badPage = await request('GET', '/api/github/repos?page=foo');
  assert.equal(badPage.status, 400);
  assert.match(badPage.json.error, /page/);
  assert.equal((await request('GET', '/api/github/repos?page=0')).status, 400);
  assert.equal((await request('GET', `/api/github/repos?q=${'a'.repeat(201)}`)).status, 400);

  setToken('');
  try {
    const missing = await request('GET', '/api/github/repos');
    assert.equal(missing.status, 401);
    assert.match(missing.json.error, /GITHUB_TOKEN/);
    assert.equal(missing.text.includes('ghp_'), false);
  } finally {
    setToken(TOKEN);
  }

  stub.fail.repos = 401;
  try {
    const denied = await request('GET', '/api/github/repos?q=widget');
    assert.equal(denied.status, 401);
    assert.match(denied.json.error, /401/);
    assertNoSecret(denied.text);
  } finally {
    stub.fail.repos = 0;
  }
});

test('GET /api/repos 与 repos.yaml 一致', async () => {
  resetYaml();
  const res = await request('GET', '/api/repos');
  assert.equal(res.status, 200);
  assertNoSecret(res.text);
  assert.equal(res.json.repos.length, 1);
  assert.equal(res.json.repos[0].id, 'qe-workbench');
  assert.equal(res.json.repos[0].name, '保留名');
  assert.equal(res.json.repos[0].fullName, 'Eris-ZZX/scq-ai-workbench');
  assert.equal(res.json.repos[0].path, 'D:\\Users\\keep');
  assert.equal(res.json.repos[0].labels.length, 5);
});

test('PUT 合并写回并热重载：board 缓存失效，columns / doneClosedDays 仍在', async () => {
  resetYaml();
  const beforeBoard = await request('GET', '/api/board');
  assert.equal(beforeBoard.status, 200);
  assertNoSecret(beforeBoard.text);
  const beforeRepos = new Set(beforeBoard.json.columns.flatMap((col) => col.rows.map((row) => row.repo)));
  assert.ok(beforeRepos.has('qe-workbench'));
  assert.equal(beforeRepos.has('pqe-platform'), false);

  const put = await request('PUT', '/api/repos', {
    repos: [
      { owner: 'Eris-ZZX', repo: 'scq-ai-workbench', name: 'SHOULD_NOT_OVERRIDE' },
      { owner: 'eris-zzx', repo: 'SCQ-AI-WORKBENCH', name: 'dup' },
      { owner: 'Eris-ZZX', repo: 'PQE-platform', name: 'PQE/问题平台' },
    ],
  });
  assert.equal(put.status, 200, put.text);
  assertNoSecret(put.text);
  assert.deepEqual(put.json.repos.map((repo) => repo.repo), ['scq-ai-workbench', 'PQE-platform']);
  const created = put.json.repos[1];
  assert.equal(created.id, 'pqe-platform');
  assert.equal(created.name, 'PQE/问题平台');
  assert.equal(created.path, null);
  assert.deepEqual(created.labels, DEFAULT_WF_LABELS);
  assert.equal(put.json.repos[0].name, '保留名');
  assert.equal(put.json.repos[0].path, 'D:\\Users\\keep');

  const yaml = fs.readFileSync(yamlPath, 'utf8');
  assert.ok(yaml.includes('# 头注释保留'));
  assert.ok(yaml.includes('# 列注释保留'));
  assert.ok(yaml.includes('# 行内说明'));
  assert.ok(yaml.includes('doneClosedDays: 21'));
  assert.ok(yaml.includes('title: 待办'));
  assert.ok(yaml.includes('name: 保留名'));
  assert.equal(yaml.includes('SHOULD_NOT_OVERRIDE'), false);
  assert.equal(yaml.split('id: qe-workbench').length - 1, 1);

  const health = await request('GET', '/api/health');
  assert.equal(health.status, 200);
  assertNoSecret(health.text);
  assert.deepEqual(health.json.repos.map((repo) => repo.id), ['qe-workbench', 'pqe-platform']);
  assert.equal(health.json.columns, 5);
  assert.equal(health.json.doneClosedDays, resolveDoneClosedDays('21'));
  assert.equal(health.json.tokenSource, 'env');
  assert.equal(health.text.includes(TOKEN), false);

  const afterBoard = await request('GET', '/api/board');
  assert.equal(afterBoard.status, 200);
  assertNoSecret(afterBoard.text);
  const afterRows = afterBoard.json.columns.flatMap((col) => col.rows);
  assert.ok(afterRows.some((row) => row.repo === 'pqe-platform' && row.number === 201));
  assert.ok(afterRows.some((row) => row.repo === 'qe-workbench'));
});

test('PUT 非法 body 不改文件；去掉旧仓后 board 不再拉它', async () => {
  resetYaml();
  const before = fs.readFileSync(yamlPath, 'utf8');
  for (const body of ['{', '{"repos":[]}', '{"repos":[{"owner":"a/b","repo":"x"}]}', '{"nope":true}']) {
    const res = await request('PUT', '/api/repos', body);
    assert.equal(res.status, 400, body);
    assert.ok(res.json.error);
    assertNoSecret(res.text);
  }
  assert.equal(fs.readFileSync(yamlPath, 'utf8'), before);

  const put = await request('PUT', '/api/repos', {
    repos: [{ owner: 'Eris-ZZX', repo: 'PQE-platform', name: 'PQE/问题平台' }],
  });
  assert.equal(put.status, 200, put.text);
  const yaml = fs.readFileSync(yamlPath, 'utf8');
  assert.equal(yaml.includes('保留名'), false);
  assert.equal(yaml.includes('D:\\\\Users\\\\keep'), false);
  assert.ok(yaml.includes('doneClosedDays: 21'));
  assert.ok(yaml.includes('# 列注释保留'));

  const board = await request('GET', '/api/board');
  const rows = board.json.columns.flatMap((col) => col.rows);
  assert.equal(rows.some((row) => row.repo === 'qe-workbench'), false);
  assert.ok(rows.some((row) => row.repo === 'pqe-platform'));

  setToken('');
  try {
    const again = await request('PUT', '/api/repos', {
      repos: [{ owner: 'Eris-ZZX', repo: 'scq-ai-workbench', name: 'QE' }],
    });
    assert.equal(again.status, 200, again.text);
    assert.equal(again.text.includes('ghp_'), false);
  } finally {
    setToken(TOKEN);
  }
});
