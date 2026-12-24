'use strict';
// Cursor Spending 代理：三项映射、缓存、缺 token / 会话失效，以及 token 不出 JSON。
const { test, describe, before, after } = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const {
  getCursorSpend,
  clearSpendCache,
  scrubSecrets,
  classifyCategory,
  summarizeEvents,
  extractSpendLimit,
  resolvePeriodWindow,
  formatSpendText,
  formatUsd,
  CursorSpendError,
} = require('../server/cursorSpend');
const stubGithub = require('./fixtures/stub-github');

const TOKEN = 'sess-SECRET-cursor-cookie-value';
const OTHER_TOKEN = 'unit-only-token-do-not-leak';

function jsonResponse(status, obj) {
  const text = JSON.stringify(obj);
  return {
    status,
    ok: status >= 200 && status < 300,
    async text() { return text; },
  };
}

function periodPayload(extra = {}) {
  return {
    billingCycleStart: '2026-10-02T00:00:00.000Z',
    billingCycleEnd: '2026-11-02T00:00:00.000Z',
    planUsage: {
      totalSpend: 10700,
      includedSpend: 2000,
      // 套餐内额度（分）。支出限额不得误用这个字段。
      limit: 2000,
    },
    spendLimitUsage: { limitType: 'user', individualLimit: 60100 },
    echoedForTest: TOKEN,
    ...extra,
  };
}

function billingCyclePayload() {
  return {
    startDateEpochMillis: Date.parse('2026-11-01T00:00:00.000Z'),
    endDateEpochMillis: Date.parse('2026-12-01T00:00:00.000Z'),
  };
}

function productDaily() {
  return {
    categories: ['Grok Bot', 'Cursor', 'Cloud Agents'],
    // 对齐 Spending 日浮层的支出限额（分）。
    effectiveLimitCents: 60100,
    dailySpend: [
      { day: '2026-10-20', category: 'Grok Bot', spendCents: 2000 },
      { day: '2026-10-21', category: 'Grok Bot', spendCents: 1400 },
      { day: '2026-10-20', category: 'Cursor', spendCents: 5000 },
      { day: '2026-10-21', category: 'Cloud Agents', spendCents: 2300 },
      // 当前账单周期（11-01 → 12-01）内的行，供 billing-cycle 优先路径使用。
      { day: '2026-11-02', category: 'Grok Bot', spendCents: 2000 },
      { day: '2026-11-03', category: 'Grok Bot', spendCents: 1400 },
      { day: '2026-11-02', category: 'Cursor', spendCents: 5000 },
      { day: '2026-11-03', category: 'Cloud Agents', spendCents: 2300 },
    ],
  };
}

function modelDaily() {
  // 若误用模型分组，三项会变成 $1 / $1，用来证明优先采用产品拆分。
  return {
    categories: ['grok-bot-default', 'composer-2.5'],
    dailySpend: [
      { day: '2026-10-20', category: 'grok-bot-default', spendCents: 100 },
      { day: '2026-10-20', category: 'composer-2.5', spendCents: 100 },
      { day: '2026-11-02', category: 'grok-bot-default', spendCents: 100 },
      { day: '2026-11-02', category: 'composer-2.5', spendCents: 100 },
    ],
  };
}

function hardLimitPayload() {
  return { hardLimit: 50, noUsageBasedAllowed: false, note: TOKEN };
}

// 按路径返回 Dashboard 桩。calls 记录 Cookie / Origin，确认 token 只走上行。
function installFetch(state) {
  return async function fetchImpl(url, init) {
    state.calls += 1;
    state.cookies.push(init.headers.Cookie || '');
    state.origins.push(init.headers.Origin || '');
    const pathName = new URL(url).pathname;
    if (state.mode === 'unauthorized') {
      return jsonResponse(401, { error: 'not_authenticated', leak: state.leak });
    }
    if (state.mode === 'redirect') {
      return jsonResponse(307, '');
    }
    if (state.mode === 'down') {
      return jsonResponse(500, { error: `boom ${state.leak}` });
    }
    if (pathName.endsWith('/api/dashboard/get-current-period-usage')) {
      return jsonResponse(200, state.period || periodPayload());
    }
    if (pathName.endsWith('/api/dashboard/get-current-billing-cycle')) {
      if (state.billingCycle === null) return jsonResponse(404, { error: 'missing' });
      return jsonResponse(200, state.billingCycle || billingCyclePayload());
    }
    if (pathName.endsWith('/api/dashboard/get-hard-limit')) {
      return jsonResponse(200, state.hardLimit || hardLimitPayload());
    }
    if (pathName.endsWith('/api/dashboard/get-daily-spend-by-category')) {
      const body = JSON.parse(init.body || '{}');
      if (body.groupBy === 3) return jsonResponse(200, state.productDaily || productDaily());
      if (body.groupBy === 1) return jsonResponse(200, state.modelDaily || modelDaily());
      return jsonResponse(200, { dailySpend: [] });
    }
    if (pathName.endsWith('/api/dashboard/get-filtered-usage-events')) {
      return jsonResponse(200, state.events || { usageEventsDisplay: [], totalUsageEventsCount: 0 });
    }
    return jsonResponse(404, { error: 'missing', leak: state.leak });
  };
}

test('classifyCategory: Bot / Cursor / 云端智能体', () => {
  assert.equal(classifyCategory('Grok Bot'), 'grok-product');
  assert.equal(classifyCategory('grok-bot-default'), 'grok-product');
  assert.equal(classifyCategory('sand-cua'), 'grok-product');
  assert.equal(classifyCategory('Cursor'), 'cursor-product');
  assert.equal(classifyCategory('Cloud Agents'), 'cursor-product');
  assert.equal(classifyCategory('云端智能体'), 'cursor-product');
  assert.equal(classifyCategory('composer-2.5'), 'cursor-model');
  assert.equal(classifyCategory('grok-4.5'), 'cursor-model');
  assert.equal(classifyCategory('Included'), 'spend-type');
});

test('extractSpendLimit: effectiveLimitCents > spendLimitUsage > hardLimit，不用套餐 included', () => {
  const period = periodPayload();
  assert.equal(extractSpendLimit(period, hardLimitPayload()), 601);
  assert.equal(extractSpendLimit(
    { planUsage: { limit: 2000 }, spendLimitUsage: { limitType: 'user' } },
    { hardLimit: 601, noUsageBasedAllowed: false },
  ), 601);
  assert.equal(extractSpendLimit(
    { spendLimitUsage: { limitType: 'user' } },
    { noUsageBasedAllowed: true },
  ), 0);
  assert.equal(extractSpendLimit({ spendLimitUsage: {} }, {}), null);
  // daily-spend 的 effectiveLimitCents 优先于 spendLimitUsage / hardLimit。
  assert.equal(extractSpendLimit(
    { spendLimitUsage: { individualLimit: 99900 } },
    { hardLimit: 80000 },
    [{ effectiveLimitCents: 60100 }],
  ), 601);
  assert.equal(extractSpendLimit(
    { spendLimitUsage: {} },
    { hardLimit: 80000 },
    [{ effectiveLimitCents: 60100 }, { dailySpend: [] }],
  ), 601);
});

test('resolvePeriodWindow: billing-cycle 优先；period 起止无效时不退近 30 天', () => {
  const cycle = billingCyclePayload();
  const badPeriod = {
    billingCycleStart: '2026-11-01T00:00:00.000Z',
    billingCycleEnd: '2026-11-01T00:00:00.000Z',
  };
  const resolved = resolvePeriodWindow(badPeriod, cycle);
  assert.equal(resolved.start, Date.parse('2026-11-01T00:00:00.000Z'));
  assert.equal(resolved.end, Date.parse('2026-12-01T00:00:00.000Z'));

  const fromPeriod = resolvePeriodWindow(periodPayload(), null);
  assert.equal(fromPeriod.start, Date.parse('2026-10-02T00:00:00.000Z'));
  assert.equal(fromPeriod.end, Date.parse('2026-11-02T00:00:00.000Z'));
});

test('formatSpendText: 短文案', () => {
  assert.equal(formatUsd(34), '$34');
  assert.equal(formatUsd(34.5), '$34.50');
  assert.equal(formatUsd(null), '—');
  assert.equal(formatSpendText({ grokBotSpend: 34, cursorSpend: 73, spendLimit: 601 }), 'Bot $34 · Cursor $73 · 限 $601');
  assert.equal(formatSpendText({ grokBotSpend: 0, cursorSpend: 0, spendLimit: null }), 'Bot $0 · Cursor $0 · 限 —');
});

test('summarizeEvents: cloud agent 计入 Cursor，即使模型名是 grok-bot', () => {
  const summary = summarizeEvents([
    { model: 'grok-bot-default', chargedCents: 3400 },
    { model: 'grok-bot-cua', chargedCents: 1000, cloudAgentId: 'ca_bot' },
    { model: 'composer-2.5', chargedCents: 6300, cloudAgentId: 'ca_ide' },
  ]);
  assert.equal(summary.grokCents, 3400);
  assert.equal(summary.cursorCents, 7300);
});

test('scrubSecrets: 原文与 encode 后的 token 都抹掉', () => {
  const leaked = { error: `see ${TOKEN}`, url: `https://x/?t=${encodeURIComponent(TOKEN)}` };
  const clean = scrubSecrets(leaked, TOKEN);
  const text = JSON.stringify(clean);
  assert.equal(text.includes(TOKEN), false);
  assert.equal(text.includes(encodeURIComponent(TOKEN)), false);
  assert.match(text, /redacted/);
});

test('getCursorSpend: 产品拆分优先，限额 601，返回值不含 token', async () => {
  clearSpendCache();
  const state = { calls: 0, cookies: [], origins: [], mode: 'ok', leak: OTHER_TOKEN };
  const spend = await getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 60_000,
    fetchImpl: installFetch(state),
    origin: 'http://dashboard.test',
  });
  assert.equal(spend.ok, true);
  assert.equal(spend.grokBotSpend, 34);
  assert.equal(spend.cursorSpend, 73);
  assert.equal(spend.totalSpend, 107);
  assert.equal(spend.spendLimit, 601);
  assert.equal(spend.percent, 17.8);
  assert.equal(spend.text, 'Bot $34 · Cursor $73 · 限 $601');
  assert.equal(spend.source, 'daily-spend');
  assert.equal(spend.cached, false);
  assert.equal(spend.period.start, '2026-11-01T00:00:00.000Z');
  assert.equal(spend.period.end, '2026-12-01T00:00:00.000Z');
  const body = JSON.stringify(spend);
  assert.equal(body.includes(OTHER_TOKEN), false);
  assert.equal(body.includes('WorkosCursorSessionToken'), false);
  assert.ok(state.cookies.every((c) => c === `WorkosCursorSessionToken=${OTHER_TOKEN}`));
  assert.ok(state.origins.every((o) => o === 'https://cursor.com'));

  const again = await getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 60_000,
    fetchImpl: installFetch(state),
    origin: 'http://dashboard.test',
  });
  assert.equal(again.cached, true);
  assert.equal(again.text, spend.text);
  const callsAfterFirst = state.calls;
  assert.ok(callsAfterFirst >= 1);
  const third = await getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 60_000,
    fetchImpl: installFetch(state),
    origin: 'http://dashboard.test',
  });
  assert.equal(third.cached, true);
  assert.equal(state.calls, callsAfterFirst, '缓存窗口内不再打上游');
  clearSpendCache();
});

test('getCursorSpend: 日序列没有产品拆分时回退到 usage events', async () => {
  clearSpendCache();
  const state = {
    calls: 0,
    cookies: [],
    origins: [],
    mode: 'ok',
    leak: OTHER_TOKEN,
    events: {
      totalUsageEventsCount: 2,
      usageEventsDisplay: [
        { model: 'grok-bot-default', chargedCents: 3400 },
        { model: 'composer-2.5', tokenUsage: { totalCents: 7000 }, cursorTokenFee: 300, cloudAgentId: 'ca' },
      ],
    },
  };
  const fetchImpl = async (url, init) => {
    const pathName = new URL(url).pathname;
    if (pathName.endsWith('/api/dashboard/get-daily-spend-by-category')) {
      return jsonResponse(200, { dailySpend: [], categories: [] });
    }
    return installFetch(state)(url, init);
  };
  const spend = await getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 0,
    fetchImpl,
    origin: 'http://dashboard.test',
  });
  assert.equal(spend.source, 'usage-events');
  assert.equal(spend.grokBotSpend, 34);
  assert.equal(spend.cursorSpend, 73);
  assert.equal(spend.spendLimit, 601);
  assert.equal(JSON.stringify(spend).includes(OTHER_TOKEN), false);
  clearSpendCache();
});

test('getCursorSpend: period 起止相同 → 用 billing-cycle；限额用 effectiveLimitCents', async () => {
  clearSpendCache();
  const state = {
    calls: 0,
    cookies: [],
    origins: [],
    mode: 'ok',
    leak: OTHER_TOKEN,
    period: {
      billingCycleStart: '2026-11-01T00:00:00.000Z',
      billingCycleEnd: '2026-11-01T00:00:00.000Z',
      planUsage: { limit: 2000 },
      // 故意给错限额，证明 effectiveLimitCents 优先。
      spendLimitUsage: { individualLimit: 99900 },
    },
    hardLimit: { hardLimit: 80000, noUsageBasedAllowed: false },
    billingCycle: billingCyclePayload(),
  };
  const spend = await getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 0,
    fetchImpl: installFetch(state),
    origin: 'http://dashboard.test',
  });
  assert.equal(spend.ok, true);
  assert.equal(spend.period.start, '2026-11-01T00:00:00.000Z');
  assert.equal(spend.period.end, '2026-12-01T00:00:00.000Z');
  assert.equal(spend.grokBotSpend, 34);
  assert.equal(spend.cursorSpend, 73);
  assert.equal(spend.spendLimit, 601);
  assert.equal(JSON.stringify(spend).includes(OTHER_TOKEN), false);
  clearSpendCache();
});

test('getCursorSpend: 缺 token / 格式无效 / 401', async () => {
  clearSpendCache();
  const prev = process.env.CURSOR_SESSION_TOKEN;
  // 本机若真有 DPAPI 密钥文件，getSecrets() 会读出来，这个用例就测不到「缺 token」。
  // 指到一个不存在的路径，让用例不依赖跑测试这台机器。
  const prevSecretsPath = process.env.WORKFLOW_BOARD_SECRETS_PATH;
  process.env.WORKFLOW_BOARD_SECRETS_PATH = require('node:path').join(os.tmpdir(), 'wb-no-such-secrets.json');
  require('../server/secrets').clearSecretCache();
  delete process.env.CURSOR_SESSION_TOKEN;
  await assert.rejects(() => getCursorSpend({ ttlMs: 0 }), (err) => {
    assert.ok(err instanceof CursorSpendError);
    assert.equal(err.status, 503);
    assert.equal(err.code, 'missing_token');
    assert.match(err.message, /未配置 CURSOR_SESSION_TOKEN/);
    return true;
  });
  await assert.rejects(() => getCursorSpend({ token: `bad\n${OTHER_TOKEN}`, ttlMs: 0 }), (err) => {
    assert.equal(err.status, 503);
    assert.equal(err.code, 'invalid_token');
    assert.equal(String(err.message).includes(OTHER_TOKEN), false);
    return true;
  });

  const state = { calls: 0, cookies: [], origins: [], mode: 'unauthorized', leak: OTHER_TOKEN };
  await assert.rejects(() => getCursorSpend({
    token: OTHER_TOKEN,
    ttlMs: 0,
    fetchImpl: installFetch(state),
    origin: 'http://dashboard.test',
  }), (err) => {
    assert.equal(err.status, 401);
    assert.equal(err.code, 'session_expired');
    assert.match(err.message, /会话已失效/);
    assert.equal(String(err.message).includes(OTHER_TOKEN), false);
    return true;
  });
  if (prev === undefined) delete process.env.CURSOR_SESSION_TOKEN;
  else process.env.CURSOR_SESSION_TOKEN = prev;
  if (prevSecretsPath === undefined) delete process.env.WORKFLOW_BOARD_SECRETS_PATH;
  else process.env.WORKFLOW_BOARD_SECRETS_PATH = prevSecretsPath;
  require('../server/secrets').clearSecretCache();
  clearSpendCache();
});

test('getCursorSpend: 上游瞬时失败时回退上一次成功值，且不缓存失败 10 分钟', async () => {
  clearSpendCache();
  let mode = 'ok';
  const state = { calls: 0, cookies: [], origins: [], mode: 'ok', leak: OTHER_TOKEN };
  const base = installFetch(state);
  const fetchImpl = async (url, init) => {
    if (mode === 'down') return jsonResponse(500, { error: 'boom' });
    return base(url, init);
  };
  const opts = { token: OTHER_TOKEN, ttlMs: 0, fetchImpl, origin: 'http://dashboard.test' };

  const first = await getCursorSpend(opts);
  assert.equal(first.ok, true);
  assert.equal(first.text, 'Bot $34 · Cursor $73 · 限 $601');

  // 上游闪断：不该把圆环清空，而是拿上一次成功值顶上并标 stale。
  mode = 'down';
  const fallback = await getCursorSpend({ ...opts, ttlMs: 0 });
  assert.equal(fallback.ok, true, '瞬时失败应回退到上次成功值');
  assert.equal(fallback.stale, true);
  assert.equal(fallback.text, first.text);

  // 回退值只缓存 60 秒（而不是 10 分钟），过后会重新打上游。
  const cachedFallback = await getCursorSpend({ ...opts, ttlMs: 600_000 });
  assert.equal(cachedFallback.cached, true);
  clearSpendCache();
});

test('getCursorSpend: 会话失效不拿旧数据糊弄，照实报错', async () => {
  clearSpendCache();
  let mode = 'ok';
  const state = { calls: 0, cookies: [], origins: [], mode: 'ok', leak: OTHER_TOKEN };
  const base = installFetch(state);
  const fetchImpl = async (url, init) => {
    if (mode === 'unauthorized') return jsonResponse(401, { error: 'not_authenticated' });
    return base(url, init);
  };
  const opts = { token: OTHER_TOKEN, ttlMs: 0, fetchImpl, origin: 'http://dashboard.test' };
  await getCursorSpend(opts);

  mode = 'unauthorized';
  await assert.rejects(() => getCursorSpend(opts), (err) => {
    assert.equal(err.code, 'session_expired', '会话真失效时必须报错，不能被旧数字盖住');
    return true;
  });
  clearSpendCache();
});

// ---- HTTP 路由：状态码、缓存、token 不进响应，且花费失败不拖垮 board ----

const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-spend-'));
const yamlPath = path.join(tmpDir, 'repos.yaml');
fs.writeFileSync(yamlPath, `
doneClosedDays: 14
repos:
  - id: qe
    name: QE工作台
    owner: Eris-ZZX
    repo: scq-ai-workbench
    labels:
      - wf:backlog
      - wf:doing
      - wf:review
      - wf:done
      - wf:blocked
  - id: pqe
    name: PQE/问题平台
    owner: Eris-ZZX
    repo: PQE-platform
    labels:
      - wf:backlog
      - wf:doing
      - wf:review
      - wf:done
      - wf:blocked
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
`, 'utf8');

const upstream = {
  mode: 'ok',
  hits: 0,
  cookies: [],
  origins: [],
};

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('error', reject);
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
  });
}

const upstreamServer = http.createServer(async (req, res) => {
  const bodyText = await readBody(req);
  upstream.hits += 1;
  upstream.cookies.push(req.headers.cookie || '');
  upstream.origins.push(req.headers.origin || '');
  const send = (status, obj) => {
    res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify(obj));
  };
  if (upstream.mode === 'unauthorized') {
    send(401, { error: 'not_authenticated', leak: TOKEN });
    return;
  }
  if (upstream.mode === 'down') {
    send(500, { error: `boom ${TOKEN}` });
    return;
  }
  if (req.url.includes('get-current-period-usage')) {
    send(200, periodPayload());
    return;
  }
  if (req.url.includes('get-current-billing-cycle')) {
    send(200, billingCyclePayload());
    return;
  }
  if (req.url.includes('get-hard-limit')) {
    send(200, hardLimitPayload());
    return;
  }
  if (req.url.includes('get-daily-spend-by-category')) {
    let body = {};
    try { body = JSON.parse(bodyText || '{}'); } catch { body = {}; }
    if (body.groupBy === 3) send(200, productDaily());
    else if (body.groupBy === 1) send(200, modelDaily());
    else send(200, { dailySpend: [] });
    return;
  }
  send(404, { error: 'nope', leak: TOKEN });
});

let base = '';
let boardServer;
const savedEnv = {};

function rememberEnv(name) {
  savedEnv[name] = process.env[name];
}

async function api(pathname) {
  const resp = await fetch(`${base}${pathname}`);
  const text = await resp.text();
  let json = null;
  try { json = JSON.parse(text); } catch { json = null; }
  return { status: resp.status, json, text };
}

// 套件级钩子：npm test 用 isolation:none，文件顶层 before 会变成全局钩子，
// 不能再去 listen 那个单例 server（repos-api 测试已经占用）。这里自建一个 listener。
describe('GET /api/cursor/spend', () => {
before(async () => {
  rememberEnv('CURSOR_SESSION_TOKEN');
  rememberEnv('CURSOR_DASHBOARD_ORIGIN');
  rememberEnv('SPEND_CACHE_TTL_MS');
  rememberEnv('GITHUB_API');
  rememberEnv('REPOS_YAML');
  rememberEnv('GITHUB_TOKEN');
  rememberEnv('GH_TOKEN');
  rememberEnv('WORKFLOW_BOARD_SECRETS_PATH');
  rememberEnv('SHOKZAI_KEYS');
  rememberEnv('GATEWAY_KEYS');

  const ghPort = await stubGithub.listen(0);
  const upPort = await new Promise((resolve) => {
    upstreamServer.listen(0, '127.0.0.1', () => resolve(upstreamServer.address().port));
  });
  process.env.GITHUB_API = `http://127.0.0.1:${ghPort}`;
  process.env.REPOS_YAML = yamlPath;
  process.env.CURSOR_DASHBOARD_ORIGIN = `http://127.0.0.1:${upPort}`;
  process.env.SPEND_CACHE_TTL_MS = '600000';
  delete process.env.GITHUB_TOKEN;
  delete process.env.GH_TOKEN;
  delete process.env.CURSOR_SESSION_TOKEN;
  delete process.env.SHOKZAI_KEYS;
  delete process.env.GATEWAY_KEYS;
  process.env.WORKFLOW_BOARD_SECRETS_PATH = path.join(tmpDir, 'no-such-secrets.json');
  clearSpendCache();
  require('../server/secrets').clearSecretCache();

  const { handleRequest, reloadConfig } = require('../server/index');
  reloadConfig();
  boardServer = http.createServer(handleRequest);
  const port = await new Promise((resolve) => {
    boardServer.listen(0, '127.0.0.1', () => resolve(boardServer.address().port));
  });
  base = `http://127.0.0.1:${port}`;
});

after(async () => {
  clearSpendCache();
  for (const [name, value] of Object.entries(savedEnv)) {
    if (value === undefined) delete process.env[name];
    else process.env[name] = value;
  }
  try {
    require('../server/index').reloadConfig();
  } catch {
    // 恢复环境后配置仍应能加载；失败也不要挡住 server 关闭。
  }
  await new Promise((resolve) => (boardServer && boardServer.listening ? boardServer.close(resolve) : resolve()));
  await new Promise((resolve) => (upstreamServer.listening ? upstreamServer.close(resolve) : resolve()));
  // 这个 stub 起在 listen(0) 的独立端口上；不关掉会一直挂住事件循环，让 npm test 跑完不退出。
  await stubGithub.close();
  fs.rmSync(tmpDir, { recursive: true, force: true });
});

test('GET /api/cursor/spend: 未配置 → 503，health 仍可用且不含 token', async () => {
  clearSpendCache();
  delete process.env.CURSOR_SESSION_TOKEN;
  const spend = await api('/api/cursor/spend');
  assert.equal(spend.status, 503);
  assert.equal(spend.json.ok, false);
  assert.equal(spend.json.code, 'missing_token');
  assert.match(spend.json.error, /未配置 CURSOR_SESSION_TOKEN/);
  assert.equal(spend.text.includes('已同步'), false);
  assert.equal(spend.text.includes(TOKEN), false);

  const health = await api('/api/health');
  assert.equal(health.status, 200);
  assert.equal(health.json.ok, true);
  assert.equal(health.json.cursorSessionSet, false);
  assert.equal(health.text.includes(TOKEN), false);
});

test('GET /api/cursor/spend: 三项映射 + 缓存 + token 只在上行 Cookie', async () => {
  clearSpendCache();
  upstream.mode = 'ok';
  upstream.hits = 0;
  upstream.cookies = [];
  upstream.origins = [];
  process.env.CURSOR_SESSION_TOKEN = TOKEN;

  const first = await api('/api/cursor/spend');
  assert.equal(first.status, 200);
  assert.equal(first.json.ok, true);
  assert.equal(first.json.grokBotSpend, 34);
  assert.equal(first.json.cursorSpend, 73);
  assert.equal(first.json.totalSpend, 107);
  assert.equal(first.json.spendLimit, 601);
  assert.equal(first.json.percent, 17.8);
  assert.equal(first.json.text, 'Bot $34 · Cursor $73 · 限 $601');
  assert.equal(first.json.cached, false);
  assert.equal(first.text.includes(TOKEN), false);
  assert.equal(first.text.includes('WorkosCursorSessionToken'), false);
  assert.ok(upstream.hits >= 1);
  assert.ok(upstream.cookies.every((c) => c === `WorkosCursorSessionToken=${TOKEN}`));
  assert.ok(upstream.origins.every((o) => o === 'https://cursor.com'));

  const hits = upstream.hits;
  const second = await api('/api/cursor/spend');
  assert.equal(second.status, 200);
  assert.equal(second.json.cached, true);
  assert.equal(second.json.text, first.json.text);
  assert.equal(upstream.hits, hits, '10 分钟缓存内不重复打 Dashboard');
  assert.equal(second.text.includes(TOKEN), false);

  const health = await api('/api/health');
  assert.equal(health.json.cursorSessionSet, true);
  assert.equal(health.text.includes(TOKEN), false);
});

test('GET /api/cursor/spend: 上游 401 → 会话失效，响应不回显 token', async () => {
  clearSpendCache();
  upstream.mode = 'unauthorized';
  process.env.CURSOR_SESSION_TOKEN = TOKEN;
  const spend = await api('/api/cursor/spend');
  assert.equal(spend.status, 401);
  assert.equal(spend.json.ok, false);
  assert.equal(spend.json.code, 'session_expired');
  assert.match(spend.json.error, /会话已失效/);
  assert.equal(spend.json.grokBotSpend, null);
  assert.equal(spend.text.includes(TOKEN), false);
  assert.equal(spend.text.includes('已同步'), false);

  const hits = upstream.hits;
  const again = await api('/api/cursor/spend');
  assert.equal(again.status, 401);
  assert.equal(again.text.includes(TOKEN), false);
  assert.equal(upstream.hits, hits, '会话失效也走缓存，避免 5 秒轮询打爆上游');
});

test('GET /api/cursor/spend: 上游把 token 写进错误体时，响应与日志路径仍不含 token', async () => {
  clearSpendCache();
  upstream.mode = 'down';
  process.env.CURSOR_SESSION_TOKEN = TOKEN;
  const spend = await api('/api/cursor/spend');
  assert.equal(spend.status, 502);
  assert.equal(spend.json.ok, false);
  assert.equal(spend.json.code, 'upstream_error');
  assert.equal(spend.text.includes(TOKEN), false);
  assert.equal(spend.text.includes('已同步'), false);
});

test('花费上游失败时 /api/board 与 /api/health 仍可用', async () => {
  clearSpendCache();
  upstream.mode = 'down';
  process.env.CURSOR_SESSION_TOKEN = TOKEN;
  const spend = await api('/api/cursor/spend');
  assert.equal(spend.status, 502);

  const board = await api('/api/board');
  assert.equal(board.status, 200, board.text.slice(0, 300));
  assert.equal(board.json.ok, true);
  assert.ok(board.json.total > 0);
  assert.equal(board.text.includes(TOKEN), false);

  const again = await api('/api/board');
  assert.equal(again.status, 200);
  assert.equal(again.json.ok, true);

  const health = await api('/api/health');
  assert.equal(health.status, 200);
  assert.equal(health.json.ok, true);
});
});
