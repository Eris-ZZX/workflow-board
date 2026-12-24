'use strict';
// 公司网关（LiteLLM / shokzai）余额代理。
// GET {origin}/key/info ，Header: Authorization: Bearer <key> 与 x-api-key: <key>。
// 不把 key 放进 URL（访问日志会记下 query）。上游若回显 key 字段，对外响应一律抹掉。
// 口径：used = info.spend，limit = info.max_budget，remaining = limit - used，percent = used/limit。
const crypto = require('node:crypto');
const { getSecrets, SecretStoreError } = require('./secrets');
const { scrubSecrets } = require('./cursorSpend');

const DEFAULT_ORIGIN = 'https://www.shokzai.com';
const DEFAULT_TTL_MS = 10 * 60 * 1000;

function gatewayOrigin() {
  return String(process.env.SHOKZAI_ORIGIN || process.env.GATEWAY_ORIGIN || DEFAULT_ORIGIN).replace(/\/$/, '');
}

function cacheTtlMs() {
  const raw = process.env.GATEWAY_CACHE_TTL_MS;
  if (raw === undefined || raw === '') return DEFAULT_TTL_MS;
  const n = Number(raw);
  return Number.isFinite(n) && n >= 0 ? n : DEFAULT_TTL_MS;
}

function roundMoney(n) {
  return Math.round(Number(n) * 100) / 100;
}

function usedPercent(used, limit) {
  const u = Number(used);
  const l = Number(limit);
  if (!Number.isFinite(u) || !Number.isFinite(l) || l <= 0) return null;
  return Math.round((u / l) * 1000) / 10;
}

function firstNumber(obj, keys) {
  if (!obj || typeof obj !== 'object') return null;
  for (const key of keys) {
    const raw = obj[key];
    if (raw === undefined || raw === null || raw === '') continue;
    const n = typeof raw === 'number' ? raw : Number(String(raw).trim());
    if (Number.isFinite(n)) return n;
  }
  return null;
}

function parseKeyInfo(payload) {
  const root = payload && typeof payload === 'object' ? payload : {};
  const info = root.info && typeof root.info === 'object' ? root.info : root;
  const usedRaw = firstNumber(info, ['spend', 'used', 'total_spend', 'totalSpend']);
  const limitRaw = firstNumber(info, ['max_budget', 'maxBudget', 'limit']);
  let remainingRaw = firstNumber(info, ['remaining', 'remaining_budget', 'remain_budget']);
  let used = usedRaw === null ? null : roundMoney(usedRaw);
  let limit = limitRaw === null ? null : roundMoney(limitRaw);
  let remaining = remainingRaw === null ? null : roundMoney(remainingRaw);
  if (limit !== null && used !== null && remaining === null) remaining = roundMoney(limit - used);
  if (limit !== null && remaining !== null && used === null) used = roundMoney(limit - remaining);
  if (limit === null && used !== null && remaining !== null) limit = roundMoney(used + remaining);
  if (remaining !== null && remaining < 0) remaining = 0;
  const percent = used !== null && limit !== null ? usedPercent(used, limit) : null;
  return { used, limit, remaining, percent };
}

function failItem(entry, error, code) {
  return {
    id: entry.id,
    name: entry.name,
    ok: false,
    remaining: null,
    limit: null,
    used: null,
    percent: null,
    error,
    code,
  };
}

async function requestOnce(url, method, entry, fetchImpl) {
  return fetchImpl(url, {
    method,
    redirect: 'manual',
    headers: {
      Accept: 'application/json',
      Authorization: `Bearer ${entry.key}`,
      'x-api-key': entry.key,
      'User-Agent': 'workflow-board/1.0',
    },
    body: method === 'POST' ? '{}' : undefined,
    signal: AbortSignal.timeout(20000),
  });
}

async function fetchKeyInfo(entry, ctx) {
  const url = `${ctx.origin}/key/info`;
  let res;
  // 网关偶发 5xx / 连接重置很常见；先重试一次再判定失败，别让一个圆环黑 10 分钟。
  for (let attempt = 0; attempt < 2; attempt += 1) {
    try {
      // eslint-disable-next-line no-await-in-loop
      res = await requestOnce(url, 'GET', entry, ctx.fetchImpl);
      if (res && res.status === 405) res = await requestOnce(url, 'POST', entry, ctx.fetchImpl);
      if (res && res.status >= 500 && attempt === 0) {
        // eslint-disable-next-line no-await-in-loop
        await new Promise((r) => setTimeout(r, 200));
        continue;
      }
      break;
    } catch {
      if (attempt === 1) return failItem(entry, '网关暂时不可用', 'upstream_error');
      // eslint-disable-next-line no-await-in-loop
      await new Promise((r) => setTimeout(r, 200));
    }
  }
  if (!res) return failItem(entry, '网关暂时不可用', 'upstream_error');
  if (res.status >= 300 && res.status < 400) return failItem(entry, '网关密钥无效', 'invalid_key');
  let text = '';
  try {
    text = await res.text();
  } catch {
    return failItem(entry, '网关余额不可用', 'upstream_error');
  }
  let json = null;
  if (text) {
    try {
      json = JSON.parse(text);
    } catch {
      json = null;
    }
  }
  if (res.status === 401 || res.status === 403) return failItem(entry, '网关密钥无效', 'invalid_key');
  if (!res.ok || !json || typeof json !== 'object') return failItem(entry, '网关余额不可用', 'upstream_error');
  const parsed = parseKeyInfo(json);
  return {
    id: entry.id,
    name: entry.name,
    ok: true,
    remaining: parsed.remaining,
    limit: parsed.limit,
    used: parsed.used,
    percent: parsed.percent,
    error: null,
    code: null,
  };
}

function fingerprint(keys) {
  return crypto.createHash('sha256')
    .update(keys.map((k) => `${k.id}\0${k.key}`).join('\n'))
    .digest('hex');
}

function applyNames(snapshot, keys) {
  const byId = new Map(keys.map((k) => [k.id, k.name]));
  return {
    ...snapshot,
    items: snapshot.items.map((item) => (
      byId.has(item.id) ? { ...item, name: byId.get(item.id) } : item
    )),
  };
}

let cache = null;
let lastGood = null;
let inflight = null;
let inflightKey = null;

// 「整段网关都失败」只缓存一小段，避免一次抖动把圆环黑 10 分钟。
const ERROR_TTL_MS = 60 * 1000;

function clearGatewayCache() {
  cache = null;
  lastGood = null;
  inflight = null;
  inflightKey = null;
}

async function loadFresh(keys, opts) {
  const ctx = {
    origin: opts.origin || gatewayOrigin(),
    fetchImpl: opts.fetchImpl || fetch,
  };
  const items = await Promise.all(keys.map((entry) => fetchKeyInfo(entry, ctx)));
  return {
    ok: true,
    items,
    asOf: new Date().toISOString(),
    cached: false,
    code: null,
  };
}

async function getGatewayBalances(opts = {}) {
  let secrets;
  if (opts.keys) {
    secrets = { gatewayKeys: opts.keys };
  } else {
    try {
      secrets = await getSecrets();
    } catch (err) {
      if (err instanceof SecretStoreError) throw err;
      throw new SecretStoreError('本机密钥无法读取');
    }
  }
  const keys = (secrets.gatewayKeys || [])
    .filter((k) => k && k.key && !/[\r\n]/.test(k.key))
    .map((k) => ({ id: String(k.id), name: String(k.name || '网关'), key: String(k.key) }));
  const secretValues = keys.map((k) => k.key);
  if (keys.length === 0) {
    return scrubSecrets({
      ok: true,
      items: [],
      asOf: new Date().toISOString(),
      cached: false,
      code: 'no_keys',
    }, secretValues);
  }

  const key = fingerprint(keys);
  const now = opts.now ? opts.now() : Date.now();
  const ttl = opts.ttlMs !== undefined ? opts.ttlMs : cacheTtlMs();
  if (!opts.force && cache && cache.key === key && now - cache.at < (cache.ttlMs || ttl)) {
    return scrubSecrets({ ...applyNames(cache.value, keys), cached: true }, secretValues);
  }
  if (!opts.force && inflight && inflightKey === key) return inflight;

  const run = loadFresh(keys, opts)
    .then((value) => {
      // 全部 key 都失败（网关整体抖动）时，不要把这个空结果当成功缓存 10 分钟：
      // 用短 TTL + 上一次成功值回退，避免圆环集体变 “—”。
      const allFailed = value.items.length > 0 && value.items.every((i) => !i.ok);
      if (allFailed && lastGood && lastGood.key === key) {
        const stale = scrubSecrets({ ...applyNames(lastGood.value, keys), cached: true, stale: true }, secretValues);
        cache = { key, at: Date.now(), value: stale, ttlMs: ERROR_TTL_MS };
        return stale;
      }
      const clean = scrubSecrets(value, secretValues);
      cache = { key, at: Date.now(), value: clean, ttlMs: allFailed ? ERROR_TTL_MS : ttl };
      if (!allFailed) lastGood = { key, value: clean };
      return scrubSecrets({ ...clean, cached: false }, secretValues);
    })
    .finally(() => {
      if (inflightKey === key) {
        inflight = null;
        inflightKey = null;
      }
    });
  inflight = run;
  inflightKey = key;
  return run;
}

module.exports = {
  getGatewayBalances,
  clearGatewayCache,
  parseKeyInfo,
  usedPercent,
  gatewayOrigin,
  DEFAULT_TTL_MS,
};
