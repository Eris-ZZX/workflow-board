'use strict';
const { test, describe, before, after } = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const {
  parseKeyInfo,
  getGatewayBalances,
  clearGatewayCache,
} = require('../server/gatewayBalance');
const { clearSpendCache } = require('../server/cursorSpend');
const {
  writeSecrets,
  clearSecretCache,
  setSecretHooks,
} = require('../server/secrets');

const KEY_A = 'sk-secret-alpha-key';
const KEY_B = 'sk-secret-beta-key';

test('parseKeyInfo: spend / max_budget → 剩余、上限、已用%', () => {
  const parsed = parseKeyInfo({
    key: KEY_A,
    info: { spend: 20.004, max_budget: 100, key_alias: 'ignored' },
  });
  assert.equal(parsed.used, 20);
  assert.equal(parsed.limit, 100);
  assert.equal(parsed.remaining, 80);
  assert.equal(parsed.percent, 20);

  const over = parseKeyInfo({ info: { spend: 120, max_budget: 100 } });
  assert.equal(over.percent, 120);
  assert.equal(over.remaining, 0);

  const open = parseKeyInfo({ info: { spend: 3 } });
  assert.equal(open.used, 3);
  assert.equal(open.limit, null);
  assert.equal(open.percent, null);
});

test('getGatewayBalances: 多 key、缓存、401 不影响其它 key，响应不含 key', async () => {
  clearGatewayCache();
  let hits = 0;
  const fetchImpl = async (url, init) => {
    hits += 1;
    const auth = init.headers.Authorization || '';
    assert.equal(url.includes(KEY_A), false);
    assert.equal(url.includes(KEY_B), false);
    assert.equal(url.endsWith('/key/info'), true);
    assert.equal(init.headers['x-api-key'], auth.replace(/^Bearer /, ''));
    if (auth.endsWith(KEY_B)) {
      return {
        status: 401,
        ok: false,
        async text() { return JSON.stringify({ error: { message: `bad ${KEY_B}` } }); },
      };
    }
    if (init.method === 'GET') {
      return { status: 405, ok: false, async text() { return '{"detail":"Method Not Allowed"}'; } };
    }
    return {
      status: 200,
      ok: true,
      async text() {
        return JSON.stringify({ key: KEY_A, info: { spend: 20, max_budget: 100 } });
      },
    };
  };

  const keys = [
    { id: 'a', name: '主号', key: KEY_A },
    { id: 'b', name: '备用', key: KEY_B },
  ];
  const first = await getGatewayBalances({
    keys,
    ttlMs: 60_000,
    origin: 'http://gateway.test',
    fetchImpl,
  });
  assert.equal(first.ok, true);
  assert.equal(first.cached, false);
  assert.equal(first.items.length, 2);
  assert.equal(first.items[0].name, '主号');
  assert.equal(first.items[0].ok, true);
  assert.equal(first.items[0].used, 20);
  assert.equal(first.items[0].limit, 100);
  assert.equal(first.items[0].remaining, 80);
  assert.equal(first.items[0].percent, 20);
  assert.equal(first.items[1].ok, false);
  assert.equal(first.items[1].code, 'invalid_key');
  const body = JSON.stringify(first);
  assert.equal(body.includes(KEY_A), false);
  assert.equal(body.includes(KEY_B), false);
  assert.ok(hits >= 2);

  const seen = hits;
  const second = await getGatewayBalances({
    keys: keys.map((k) => ({ ...k, name: k.id === 'a' ? '改名' : k.name })),
    ttlMs: 60_000,
    origin: 'http://gateway.test',
    fetchImpl,
  });
  assert.equal(second.cached, true);
  assert.equal(hits, seen, '10 分钟内不重复打网关');
  assert.equal(second.items[0].name, '改名');
  assert.equal(JSON.stringify(second).includes(KEY_A), false);
  clearGatewayCache();
});

test('getGatewayBalances: 没有 key 不打上游', async () => {
  clearGatewayCache();
  let hits = 0;
  const data = await getGatewayBalances({
    keys: [],
    fetchImpl: async () => { hits += 1; throw new Error('should not fetch'); },
  });
  assert.equal(data.ok, true);
  assert.equal(data.code, 'no_keys');
  assert.deepEqual(data.items, []);
  assert.equal(hits, 0);
});

test('getGatewayBalances: 网关整体抖动时回退上次成功值，不把圆环清空', async () => {
  clearGatewayCache();
  let down = false;
  const fetchImpl = async (url, init) => {
    if (down) return { status: 500, ok: false, async text() { return '{"error":"boom"}'; } };
    assert.equal(init.headers['x-api-key'], KEY_A);
    return {
      status: 200,
      ok: true,
      async text() { return JSON.stringify({ info: { spend: 20, max_budget: 100 } }); },
    };
  };
  const keys = [{ id: 'a', name: '主号', key: KEY_A }];

  const first = await getGatewayBalances({ keys, ttlMs: 0, origin: 'http://gateway.test', fetchImpl });
  assert.equal(first.items[0].ok, true);
  assert.equal(first.items[0].remaining, 80);

  // 上游整体 5xx：这一轮应该拿上次的余额顶上，而不是全 null。
  down = true;
  const fallback = await getGatewayBalances({ keys, ttlMs: 0, origin: 'http://gateway.test', fetchImpl });
  assert.equal(fallback.items[0].ok, true, '瞬时故障回退上次成功值');
  assert.equal(fallback.items[0].remaining, 80);

  // 回退结果只缓存 60 秒，过后要重新打上游（而不是锁 10 分钟）。
  const cached = await getGatewayBalances({ keys, ttlMs: 600_000, origin: 'http://gateway.test', fetchImpl });
  assert.equal(cached.cached, true);
  clearGatewayCache();
});

describe('GET /api/gateway/balances', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wb-gw-'));
  const file = path.join(dir, 'secrets.json');
  const saved = {};
  let upstream;
  let board;
  let base;
  let hits = 0;

  function remember(name) {
    saved[name] = process.env[name];
  }

  before(async () => {
    for (const name of [
      'WORKFLOW_BOARD_SECRETS_PATH',
      'CURSOR_SESSION_TOKEN',
      'SHOKZAI_KEYS',
      'GATEWAY_KEYS',
      'SHOKZAI_ORIGIN',
      'GATEWAY_CACHE_TTL_MS',
      'WORKFLOW_BOARD_SECRETS_ALLOW_PLAIN',
    ]) remember(name);

    upstream = http.createServer((req, res) => {
      hits += 1;
      const auth = req.headers.authorization || '';
      const apiKey = req.headers['x-api-key'] || '';
      if (auth.includes(KEY_A) || apiKey === KEY_A) {
        const leaked = JSON.stringify({ key: KEY_A, info: { spend: 25, max_budget: 50 } });
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(leaked);
        return;
      }
      res.writeHead(500, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ error: `boom ${KEY_A}` }));
    });
    const upPort = await new Promise((resolve) => {
      upstream.listen(0, '127.0.0.1', () => resolve(upstream.address().port));
    });

    setSecretHooks({ unprotect: (buf) => buf, protect: (buf) => buf });
    await writeSecrets({
      cursorSessionToken: 'cursor-sess-hidden',
      gatewayKeys: [{ id: 'a', name: '主号', key: KEY_A }],
    }, { filePath: file, protect: (buf) => buf });
    process.env.WORKFLOW_BOARD_SECRETS_PATH = file;
    process.env.SHOKZAI_ORIGIN = `http://127.0.0.1:${upPort}`;
    process.env.GATEWAY_CACHE_TTL_MS = '600000';
    process.env.CURSOR_SESSION_TOKEN = 'env-should-not-win';
    delete process.env.SHOKZAI_KEYS;
    clearSecretCache();
    clearGatewayCache();
    clearSpendCache();

    const { handleRequest } = require('../server/index');
    board = http.createServer(handleRequest);
    const port = await new Promise((resolve) => {
      board.listen(0, '127.0.0.1', () => resolve(board.address().port));
    });
    base = `http://127.0.0.1:${port}`;
  });

  after(async () => {
    clearSecretCache();
    clearGatewayCache();
    clearSpendCache();
    setSecretHooks(null);
    for (const [name, value] of Object.entries(saved)) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
    await new Promise((resolve) => (board && board.listening ? board.close(resolve) : resolve()));
    await new Promise((resolve) => (upstream && upstream.listening ? upstream.close(resolve) : resolve()));
    fs.rmSync(dir, { recursive: true, force: true });
  });

  async function api(pathname, method = 'GET', body) {
    const resp = await fetch(`${base}${pathname}`, {
      method,
      headers: body ? { 'Content-Type': 'application/json' } : undefined,
      body,
    });
    const text = await resp.text();
    let json = null;
    try { json = JSON.parse(text); } catch { json = null; }
    return { status: resp.status, json, text };
  }

  test('余额来自 key/info，缓存，且密钥不出现在 JSON', async () => {
    hits = 0;
    clearGatewayCache();
    const first = await api('/api/gateway/balances');
    assert.equal(first.status, 200);
    assert.equal(first.json.ok, true);
    assert.equal(first.json.items.length, 1);
    assert.equal(first.json.items[0].name, '主号');
    assert.equal(first.json.items[0].used, 25);
    assert.equal(first.json.items[0].limit, 50);
    assert.equal(first.json.items[0].remaining, 25);
    assert.equal(first.json.items[0].percent, 50);
    assert.equal(first.json.cached, false);
    assert.equal(first.text.includes(KEY_A), false);
    assert.equal(first.text.includes('cursor-sess-hidden'), false);
    assert.equal(hits, 1);

    const second = await api('/api/gateway/balances');
    assert.equal(second.json.cached, true);
    assert.equal(hits, 1);
    assert.equal(second.text.includes(KEY_A), false);

    const health = await api('/api/health');
    assert.equal(health.status, 200);
    assert.equal(health.json.cursorSessionSet, true);
    assert.equal(health.json.gatewayKeyCount, 1);
    assert.equal(health.text.includes(KEY_A), false);
    assert.equal(health.text.includes('cursor-sess-hidden'), false);
  });

  test('reload 忽略 body 里的密钥，只重读磁盘', async () => {
    const leaked = 'sk-posted-in-body-must-not-echo';
    const reloaded = await api('/api/secrets/reload', 'POST', JSON.stringify({
      cursorSessionToken: leaked,
      gatewayKeys: [{ name: '注入', key: leaked }],
    }));
    assert.equal(reloaded.status, 200);
    assert.equal(reloaded.json.ok, true);
    assert.equal(reloaded.json.reloaded, true);
    assert.equal(reloaded.json.gatewayKeyCount, 1);
    assert.equal(reloaded.json.cursorSessionSet, true);
    assert.equal(reloaded.text.includes(leaked), false);
    assert.equal(reloaded.text.includes(KEY_A), false);

    clearGatewayCache();
    hits = 0;
    const again = await api('/api/gateway/balances');
    assert.equal(again.json.items[0].name, '主号');
    assert.equal(again.text.includes(leaked), false);
    assert.equal(hits, 1);
  });
});
