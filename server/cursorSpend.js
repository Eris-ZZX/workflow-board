'use strict';
// Cursor Dashboard Spending 代理。
// 会话 cookie 只从环境变量 CURSOR_SESSION_TOKEN 读取（值 = WorkosCursorSessionToken 原值），
// 只出现在发往 cursor.com 的 Cookie 头里，绝不进入返回值、日志或桌面壳。
//
// 三项口径（与 Spending 日浮层同一形态，数字是当前账期合计，允许缓存延迟）：
//   grokBotSpend  Grok Bot 自身花费
//   cursorSpend   Cursor 花费，含云端智能体（Bot 拉起的 cloud agent 也算在这里）
//   spendLimit    支出限额（不是套餐内 included 额度）
const crypto = require('node:crypto');
const { getSecrets, SecretStoreError } = require('./secrets');

const DEFAULT_TTL_MS = 10 * 60 * 1000;
const DASHBOARD_ORIGIN = 'https://cursor.com';
const EVENTS_PAGE_SIZE = 200;
const EVENTS_MAX_PAGES = 10;

class CursorSpendError extends Error {
  constructor(message, { status = 502, code = 'upstream_error' } = {}) {
    super(message);
    this.name = 'CursorSpendError';
    this.status = status;
    this.code = code;
  }
}

function readCursorSessionToken() {
  return String(process.env.CURSOR_SESSION_TOKEN || '').trim();
}

function cacheTtlMs() {
  const raw = process.env.SPEND_CACHE_TTL_MS;
  if (raw === undefined || raw === '') return DEFAULT_TTL_MS;
  const n = Number(raw);
  return Number.isFinite(n) && n >= 0 ? n : DEFAULT_TTL_MS;
}

function dashboardOrigin() {
  return String(process.env.CURSOR_DASHBOARD_ORIGIN || DASHBOARD_ORIGIN).replace(/\/$/, '');
}

function tokenKey(token) {
  return crypto.createHash('sha256').update(token).digest('hex').slice(0, 16);
}

// 把 secret 从任意 JSON 值里抹掉。用 split 而不是正则，避免 token 里的特殊字符。
function scrubSecrets(value, secrets) {
  const list = (Array.isArray(secrets) ? secrets : [secrets]).filter((s) => s && String(s).length >= 4);
  if (list.length === 0) return value;
  let text;
  try {
    text = JSON.stringify(value);
  } catch {
    return value;
  }
  let hit = false;
  for (const secret of list) {
    const raw = String(secret);
    const encoded = encodeURIComponent(raw);
    if (text.includes(raw) || (encoded !== raw && text.includes(encoded))) {
      text = text.split(raw).join('[redacted]').split(encoded).join('[redacted]');
      hit = true;
    }
  }
  if (!hit) return value;
  try {
    return JSON.parse(text);
  } catch {
    return { ok: false, error: '花费数据不可用', code: 'upstream_error' };
  }
}

function toMs(value) {
  if (value === null || value === undefined || value === '') return null;
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value < 1e12 ? value * 1000 : value;
  }
  const text = String(value).trim();
  if (!text) return null;
  if (/^\d+$/.test(text)) {
    const n = Number(text);
    return n < 1e12 ? n * 1000 : n;
  }
  const parsed = Date.parse(text);
  return Number.isFinite(parsed) ? parsed : null;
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

function dollarsFromCents(cents) {
  const n = Number(cents);
  if (!Number.isFinite(n)) return 0;
  return Math.round(n) / 100;
}

function formatUsd(dollars) {
  if (dollars === null || dollars === undefined || !Number.isFinite(Number(dollars))) return '—';
  const cents = Math.round(Number(dollars) * 100);
  const sign = cents < 0 ? '-' : '';
  const abs = Math.abs(cents);
  const whole = Math.floor(abs / 100);
  const frac = abs % 100;
  if (frac === 0) return `${sign}$${whole}`;
  return `${sign}$${whole}.${String(frac).padStart(2, '0')}`;
}

function formatSpendText(spend) {
  return `Bot ${formatUsd(spend.grokBotSpend)} · Cursor ${formatUsd(spend.cursorSpend)} · 限 ${formatUsd(spend.spendLimit)}`;
}

// 已用 / 限额，保留一位小数。限额缺失或为 0 时没有百分比（圆环只画轨道）。
function usedPercent(used, limit) {
  const u = Number(used);
  const l = Number(limit);
  if (!Number.isFinite(u) || !Number.isFinite(l) || l <= 0) return null;
  return Math.round((u / l) * 1000) / 10;
}

// 日序列的 category：产品标签优先（对齐 Spending 浮层），否则按模型名归类。
// cloud agent / 云端智能体归入 Cursor，即使名字里带 Grok Bot。
function classifyCategory(name) {
  const raw = String(name || '').trim();
  const lower = raw.toLowerCase();
  if (!lower || lower === 'unknown' || lower === 'n/a') return 'ignore';
  if (/^(included|on-?demand|usage[_\s-]?based|all|total|bonus|spend[_\s-]?type.*)$/i.test(lower)) {
    return 'spend-type';
  }
  const cloud = /cloud[\s_-]?agents?|background[\s_-]?agents?|云端智能体|云端代理/.test(lower);
  if (cloud) return 'cursor-product';
  if (/grok[\s_-]?bot|\bgrokbot\b|\bsand\b|机器人/.test(lower)) return 'grok-product';
  if (/^(cursor|cursor ide|ide|editor)$/i.test(lower) || /^cursor\b/.test(lower)) return 'cursor-product';
  if (/^(grok-bot|sand)([-_]|$)/i.test(lower)) return 'grok-model';
  if (/^[a-z0-9][a-z0-9._:-]*$/i.test(raw) && (/-/.test(raw) || /^(composer|claude|gpt|gemini|grok|o\d|auto|default|vega|codex|sonnet|opus|haiku)/i.test(raw))) {
    return 'cursor-model';
  }
  return 'other';
}

function rowCents(row) {
  if (!row || typeof row !== 'object') return 0;
  const n = firstNumber(row, ['spendCents', 'spend_cents', 'costCents', 'cost_cents', 'totalCostCents', 'total_cost_cents']);
  return n === null ? 0 : n;
}

function rowInPeriod(row, startMs, endMs) {
  const ms = toMs(row?.day ?? row?.date ?? row?.timestamp);
  if (ms === null) return true;
  if (startMs !== null && ms < startMs) return false;
  if (endMs !== null && ms >= endMs) return false;
  return true;
}

function emptySummary() {
  return {
    grokCents: 0,
    cursorCents: 0,
    productRows: 0,
    modelRows: 0,
    productCents: 0,
    totalCents: 0,
    rows: 0,
  };
}

function summarizeDailyPayload(payload, window) {
  const summary = emptySummary();
  if (!payload || typeof payload !== 'object') return summary;
  const rows = payload.dailySpend || payload.daily_spend || [];
  if (!Array.isArray(rows)) return summary;
  const startMs = window?.start ?? null;
  const endMs = window?.end ?? null;
  for (const row of rows) {
    if (!rowInPeriod(row, startMs, endMs)) continue;
    const kind = classifyCategory(row.category ?? row.group ?? row.name);
    const cents = rowCents(row);
    if (kind === 'ignore' || kind === 'spend-type') continue;
    summary.rows += 1;
    summary.totalCents += cents;
    if (kind === 'grok-product' || kind === 'grok-model') summary.grokCents += cents;
    else summary.cursorCents += cents;
    if (kind === 'grok-product' || kind === 'cursor-product') {
      summary.productRows += 1;
      summary.productCents += cents;
    } else if (kind === 'grok-model' || kind === 'cursor-model') {
      summary.modelRows += 1;
    }
  }
  return summary;
}

// 多个 groupBy 里优先采用「产品标签」拆分（Bot / Cursor / Cloud Agents），
// 那才是 Spending 日浮层的形态；只有模型名时再按模型归类。
function chooseDailySummary(payloads, window) {
  const parsed = (payloads || []).map((p) => summarizeDailyPayload(p, window)).filter((s) => s.rows > 0);
  const product = parsed.filter((s) => s.productRows > 0);
  const pool = product.length ? product : parsed.filter((s) => s.modelRows > 0 || s.totalCents > 0);
  if (pool.length === 0) return null;
  pool.sort((a, b) => (b.productRows - a.productRows) || (b.totalCents - a.totalCents));
  return pool[0];
}

function eventCents(event) {
  if (!event || typeof event !== 'object') return 0;
  const kind = event.kind ?? event.type ?? '';
  const kindText = String(kind);
  const kindNum = Number(kind);
  if (kindNum === 5 || kindNum === 6 || kindNum === 10) return 0;
  if (/ERRORED|ABORTED|FREE_CREDIT|NO_CHARGE/i.test(kindText)) return 0;
  if (event.isChargeable === false || event.is_chargeable === false) return 0;
  const usage = event.tokenUsage || event.token_usage || {};
  const charged = firstNumber(event, ['chargedCents', 'charged_cents']);
  if (charged !== null && charged > 0) return charged;
  const token = firstNumber(usage, ['totalCents', 'total_cents']) || 0;
  const fee = firstNumber(event, ['cursorTokenFee', 'cursor_token_fee']) || 0;
  if (token > 0 || fee > 0) return token + fee;
  const labeled = event.usageBasedCosts ?? event.usage_based_costs ?? event.cost;
  if (typeof labeled === 'number' && Number.isFinite(labeled)) {
    return labeled > 0 && labeled < 1000 ? Math.round(labeled * 100) : labeled;
  }
  if (typeof labeled === 'string') {
    const match = labeled.replace(/[,\s]/g, '').match(/-?\$?(\d+(?:\.\d+)?)/);
    if (match) return Math.round(Number(match[1]) * 100);
  }
  return 0;
}

function isCloudAgentEvent(event) {
  if (!event || typeof event !== 'object') return false;
  if (event.cloudAgentId || event.cloud_agent_id) return true;
  const surface = String(event.product || event.clientType || event.client_type || event.surface || event.service || '').toLowerCase();
  return /cloud[\s_-]?agent|background[\s_-]?agent|云端智能体/.test(surface);
}

function isGrokBotEvent(event) {
  if (isCloudAgentEvent(event)) return false;
  const model = String(event.model || event.modelIntent || event.model_intent || '');
  if (/^(grok-bot|sand)([-_]|$)/i.test(model)) return true;
  const surface = String(event.product || event.clientType || event.client_type || event.surface || event.service || '').toLowerCase();
  if (!surface) return false;
  if (/cloud|云端/.test(surface)) return false;
  return /grok[\s_-]?bot|\bsand\b|机器人/.test(surface);
}

function summarizeEvents(events) {
  const summary = emptySummary();
  const list = Array.isArray(events) ? events : [];
  for (const event of list) {
    const cents = eventCents(event);
    summary.rows += 1;
    summary.totalCents += cents;
    summary.modelRows += 1;
    if (isGrokBotEvent(event)) summary.grokCents += cents;
    else summary.cursorCents += cents;
  }
  return summary;
}

// 支出限额优先级：
//   1) get-daily-spend-by-category 的 effectiveLimitCents（分）——对齐 Spending 日浮层
//   2) spendLimitUsage.*Limit（分）
//   3) get-hard-limit 的 hardLimit（美元；常远大于日限额，最后才用）
// planUsage.limit 是套餐内额度，不是支出限额，这里故意不读。
function extractSpendLimit(period, hardLimit, dailyPayloads) {
  const payloads = Array.isArray(dailyPayloads)
    ? dailyPayloads
    : (dailyPayloads ? [dailyPayloads] : []);
  for (const payload of payloads) {
    if (!payload || typeof payload !== 'object') continue;
    const cents = firstNumber(payload, ['effectiveLimitCents', 'effective_limit_cents']);
    if (cents !== null) return dollarsFromCents(cents);
  }
  const slu = period?.spendLimitUsage || period?.spend_limit_usage || {};
  const individual = firstNumber(slu, ['individualLimit', 'individual_limit']);
  if (individual !== null) return dollarsFromCents(individual);
  const pooled = firstNumber(slu, ['pooledLimit', 'pooled_limit']);
  if (pooled !== null) return dollarsFromCents(pooled);
  if (hardLimit && typeof hardLimit === 'object') {
    if (hardLimit.noUsageBasedAllowed === true && firstNumber(hardLimit, ['hardLimit', 'hard_limit', 'hardLimitDollars']) === null) {
      return 0;
    }
    const dollars = firstNumber(hardLimit, ['hardLimit', 'hard_limit', 'hardLimitDollars', 'hard_limit_dollars']);
    if (dollars !== null) return Math.round(dollars * 100) / 100;
  }
  return null;
}

function windowFromFields(startRaw, endRaw) {
  const start = toMs(startRaw);
  const end = toMs(endRaw);
  if (start !== null && end !== null && end > start) return { start, end };
  return null;
}

// get-current-period-usage 有时会返回 billingCycleStart === billingCycleEnd，不可用。
function periodWindowFromUsage(period) {
  if (!period || typeof period !== 'object') return null;
  return windowFromFields(
    period.billingCycleStart ?? period.billing_cycle_start,
    period.billingCycleEnd ?? period.billing_cycle_end,
  );
}

// 账单周期：优先 get-current-billing-cycle 的 epoch 毫秒字段。
function periodWindowFromBillingCycle(cycle) {
  if (!cycle || typeof cycle !== 'object') return null;
  return windowFromFields(
    cycle.startDateEpochMillis ?? cycle.start_date_epoch_millis ?? cycle.startDate ?? cycle.start,
    cycle.endDateEpochMillis ?? cycle.end_date_epoch_millis ?? cycle.endDate ?? cycle.end,
  );
}

function fallbackRollingWindow(now = Date.now()) {
  return { start: now - 30 * 24 * 60 * 60 * 1000, end: now };
}

// 周期优先 billing-cycle；period-usage 窗口仅在有效（end>start）时作为次选；再不行才近 30 天。
function resolvePeriodWindow(period, billingCycle, now = Date.now()) {
  return periodWindowFromBillingCycle(billingCycle)
    || periodWindowFromUsage(period)
    || fallbackRollingWindow(now);
}

// 兼容旧调用：只看 period-usage；无效时退近 30 天。
function periodWindow(period) {
  return periodWindowFromUsage(period) || fallbackRollingWindow();
}

function buildSnapshot({ summary, period, hardLimit, dailyPayloads, window, source, complete }) {
  const resolved = window || resolvePeriodWindow(period, null);
  const grokBotSpend = dollarsFromCents(summary.grokCents);
  const cursorSpend = dollarsFromCents(summary.cursorCents);
  const spendLimit = extractSpendLimit(period, hardLimit, dailyPayloads);
  const totalSpend = Math.round((grokBotSpend + cursorSpend) * 100) / 100;
  const percent = usedPercent(totalSpend, spendLimit);
  const spend = { grokBotSpend, cursorSpend, spendLimit };
  return {
    ok: true,
    grokBotSpend,
    cursorSpend,
    totalSpend,
    spendLimit,
    percent,
    text: formatSpendText(spend),
    asOf: new Date().toISOString(),
    period: {
      start: new Date(resolved.start).toISOString(),
      end: new Date(resolved.end).toISOString(),
    },
    source,
    complete: complete !== false,
    cached: false,
  };
}

async function dashboardPost(pathname, body, { token, origin, fetchImpl }) {
  const url = `${origin}${pathname}`;
  let res;
  try {
    res = await fetchImpl(url, {
      method: 'POST',
      redirect: 'manual',
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json',
        Origin: DASHBOARD_ORIGIN,
        Referer: `${DASHBOARD_ORIGIN}/dashboard?tab=usage`,
        Cookie: `WorkosCursorSessionToken=${token}`,
        'User-Agent': 'workflow-board/1.0',
      },
      body: JSON.stringify(body ?? {}),
      signal: AbortSignal.timeout(20000),
    });
  } catch (err) {
    const code = err && err.name === 'TimeoutError' ? 'timeout' : 'upstream_error';
    throw new CursorSpendError('Cursor Dashboard 请求失败', { status: 502, code });
  }

  if (res.status >= 300 && res.status < 400) {
    throw new CursorSpendError('Cursor 会话已失效，请更新 CURSOR_SESSION_TOKEN', {
      status: 401,
      code: 'session_expired',
    });
  }

  const text = await res.text();
  let json = null;
  if (text) {
    try {
      json = JSON.parse(text);
    } catch {
      json = null;
    }
  }

  const upstreamError = json && typeof json === 'object' ? json.error : null;
  if (res.status === 401 || upstreamError === 'not_authenticated' || upstreamError === 'unauthorized') {
    throw new CursorSpendError('Cursor 会话已失效，请更新 CURSOR_SESSION_TOKEN', {
      status: 401,
      code: 'session_expired',
    });
  }
  if (!res.ok) {
    throw new CursorSpendError(`Cursor Dashboard 返回 HTTP ${res.status}`, {
      status: 502,
      code: 'upstream_error',
    });
  }
  if (!json || typeof json !== 'object') {
    throw new CursorSpendError('Cursor Dashboard 响应无法解析', { status: 502, code: 'upstream_error' });
  }
  return json;
}

async function tryPost(pathname, body, ctx) {
  try {
    return await dashboardPost(pathname, body, ctx);
  } catch (err) {
    if (err instanceof CursorSpendError && err.code === 'session_expired') throw err;
    return null;
  }
}

async function loadDailySummaries(ctx, window) {
  // groupBy：1 模型、2/3/4 留给 Spending 页的产品 / 用途拆分（未公开，多试一次）。
  // spendType 3 = ALL（included + on-demand），与浮层合计一致。
  const groupBys = [1, 2, 3, 4];
  const payloads = await Promise.all(groupBys.map((groupBy) => tryPost(
    '/api/dashboard/get-daily-spend-by-category',
    {
      periodStartMs: window.start,
      periodEndMs: window.end,
      groupBy,
      spendType: 3,
    },
    ctx,
  )));
  const present = payloads.filter(Boolean);
  return {
    summary: chooseDailySummary(present, window),
    payloads: present,
  };
}

function eventRows(payload) {
  if (!payload || typeof payload !== 'object') return [];
  const rows = payload.usageEventsDisplay
    || payload.usage_events_display
    || payload.usageEvents
    || payload.usage_events
    || [];
  return Array.isArray(rows) ? rows : [];
}

async function loadEventSummary(ctx, window) {
  const all = [];
  let complete = true;
  let total = Infinity;
  for (let page = 1; page <= EVENTS_MAX_PAGES && all.length < total; page += 1) {
    // eslint-disable-next-line no-await-in-loop
    const payload = await tryPost('/api/dashboard/get-filtered-usage-events', {
      startDate: String(window.start),
      endDate: String(window.end),
      page,
      pageSize: EVENTS_PAGE_SIZE,
    }, ctx);
    if (!payload) {
      if (page === 1) return null;
      complete = false;
      break;
    }
    const rows = eventRows(payload);
    const reported = firstNumber(payload, ['totalUsageEventsCount', 'total_usage_events_count']);
    if (reported !== null) total = reported;
    all.push(...rows);
    if (rows.length < EVENTS_PAGE_SIZE) break;
    if (page === EVENTS_MAX_PAGES && all.length < total) complete = false;
  }
  return { summary: summarizeEvents(all), complete };
}

async function loadFresh(token, opts) {
  const ctx = {
    token,
    origin: opts.origin || dashboardOrigin(),
    fetchImpl: opts.fetchImpl || fetch,
  };
  const period = await dashboardPost('/api/dashboard/get-current-period-usage', {}, ctx);
  const billingCycle = await tryPost('/api/dashboard/get-current-billing-cycle', {}, ctx);
  const hardLimit = await tryPost('/api/dashboard/get-hard-limit', {}, ctx);
  const window = resolvePeriodWindow(period, billingCycle);
  const daily = await loadDailySummaries(ctx, window);
  let summary = daily.summary;
  let dailyPayloads = daily.payloads;
  let source = 'daily-spend';
  let complete = true;
  if (!summary) {
    const events = await loadEventSummary(ctx, window);
    if (!events) {
      throw new CursorSpendError('Cursor Spending 数据不可用', { status: 502, code: 'upstream_error' });
    }
    summary = events.summary;
    source = 'usage-events';
    complete = events.complete;
  }
  return buildSnapshot({ summary, period, hardLimit, dailyPayloads, window, source, complete });
}

let cache = null;
let lastGood = null;
let inflight = null;
let inflightKey = null;

// 失败只缓存一小段：够挡住壳的 5 秒轮询，又不至于一次抖动/超时把用量黑掉 10 分钟。
const ERROR_TTL_MS = 60 * 1000;

function clearSpendCache() {
  cache = null;
  lastGood = null;
  inflight = null;
  inflightKey = null;
}

// 上游瞬时故障：值得用上一次成功值顶上、并很快重试。
// session_expired 不算——会话真的失效时必须如实报错，不能被旧数字盖住。
const TRANSIENT_CODES = new Set(['upstream_error', 'timeout']);

async function resolveSpendToken(opts) {
  if (opts.token !== undefined) return String(opts.token).trim();
  try {
    const secrets = await getSecrets();
    return String(secrets.cursorSessionToken || '').trim();
  } catch (err) {
    if (err instanceof SecretStoreError) {
      throw new CursorSpendError('本机密钥无法读取', { status: 503, code: 'secrets_unreadable' });
    }
    throw new CursorSpendError('本机密钥无法读取', { status: 503, code: 'secrets_unreadable' });
  }
}

async function getCursorSpend(opts = {}) {
  const token = await resolveSpendToken(opts);
  if (!token) {
    throw new CursorSpendError('未配置 CURSOR_SESSION_TOKEN', { status: 503, code: 'missing_token' });
  }
  if (/[\r\n;]/.test(token)) {
    throw new CursorSpendError('CURSOR_SESSION_TOKEN 格式无效', { status: 503, code: 'invalid_token' });
  }

  const key = tokenKey(token);
  const now = opts.now ? opts.now() : Date.now();
  const ttl = opts.ttlMs !== undefined ? opts.ttlMs : cacheTtlMs();
  if (!opts.force && cache && cache.key === key && now - cache.at < (cache.ttlMs || ttl)) {
    if (cache.error) throw cache.error;
    return scrubSecrets({ ...cache.value, cached: true }, token);
  }
  if (!opts.force && inflight && inflightKey === key) return inflight;

  const run = loadFresh(token, opts)
    .then((value) => {
      const clean = scrubSecrets(value, token);
      cache = { key, at: Date.now(), value: clean };
      lastGood = { key, value: clean };
      return scrubSecrets({ ...clean, cached: false }, token);
    })
    .catch((err) => {
      const transient = err instanceof CursorSpendError && TRANSIENT_CODES.has(err.code);
      const canFallback = transient && lastGood && lastGood.key === key;
      // 上游闪断时用上一次成功值顶上（明确标 stale），别让圆环凭空变空。
      // 缓存这个 stale 值一小段：期间轮询照常显示旧数字，60 秒后再试上游。
      if (canFallback) {
        const stale = scrubSecrets({ ...lastGood.value, cached: true, stale: true }, token);
        cache = { key, at: Date.now(), value: stale, ttlMs: ERROR_TTL_MS };
        return stale;
      }
      // 失败也缓存：壳每 5 秒轮询，避免会话失效时每轮都打 Dashboard。
      // 缺 token 是本地配置问题，不占缓存（改环境变量并重启即生效）。
      if (err instanceof CursorSpendError && err.code !== 'missing_token' && err.code !== 'invalid_token') {
        cache = { key, at: Date.now(), error: err, ttlMs: ERROR_TTL_MS };
      }
      throw err;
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
  CursorSpendError,
  readCursorSessionToken,
  getCursorSpend,
  clearSpendCache,
  scrubSecrets,
  classifyCategory,
  summarizeDailyPayload,
  chooseDailySummary,
  summarizeEvents,
  extractSpendLimit,
  resolvePeriodWindow,
  periodWindowFromBillingCycle,
  periodWindowFromUsage,
  periodWindow,
  formatUsd,
  formatSpendText,
  usedPercent,
  buildSnapshot,
  dollarsFromCents,
  eventCents,
  isGrokBotEvent,
  DEFAULT_TTL_MS,
};
