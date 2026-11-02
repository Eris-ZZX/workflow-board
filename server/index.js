'use strict';
// 看板 HTTP 服务（Node 原生，零运行时依赖）：
//   GET  /                  API 概览（纯文本，便于 curl 自检）
//   GET  /api/board         聚合 JSON（五列分列，详见 README）
//   GET  /api/health        健康检查（仅返回配置概要与 token 状态，不泄漏 token 本体）
//   GET  /api/repos         当前跟踪列表（读磁盘上的 repos.yaml）
//   PUT  /api/repos         合并写回 repos.yaml，并热重载内存配置
//   GET  /api/github/repos  当前 token 可见的 GitHub 仓库（分页 + q 搜索 + tracked 标记）
//   GET  /api/cursor/spend  Cursor Spending：三项 + 总花费/相对限额百分比
//   GET  /api/gateway/balances  公司网关各 key 的剩余/上限/已用%
//   POST /api/secrets/reload    本机通知重新读 DPAPI 密钥（body 被忽略，不接受明文密钥）
// 响应仅来自本服务；GitHub token、Cursor 会话与网关 key 只存在于服务端，不进入任何响应体。
// 前端消费方：desktop-win/（WPF 贴边原生壳）；本仓不再内置网页前端。
const http = require('node:http');
const { loadConfig, readToken, readCursorSessionToken, resolveConfigPath } = require('./config');
const { getCursorSpend, clearSpendCache, scrubSecrets, CursorSpendError } = require('./cursorSpend');
const { getSecrets, clearSecretCache, publicMeta, SecretStoreError } = require('./secrets');
const { getGatewayBalances, clearGatewayCache } = require('./gatewayBalance');
const { collectIssues } = require('./aggregate');
const { buildBoard } = require('./board');
const { listVisibleRepos } = require('./github');
const { normalizeDesiredRepos, saveReposYaml, writeReposYaml } = require('./repos');

let boardCache = null;
let cacheError = null;
let cacheAt = 0;
const CACHE_TTL_MS = 30 * 1000; // 聚合结果缓存 30s，短轮询打缓存不打 GitHub

// 服务端可选：经 issue timeline 事件（cross-referenced）补充关联 PR。
// 默认关闭（省 1 次/issue 的 GitHub 调用）；开启后每 issue 多一次 timeline 请求。
// 正文提取的关联 PR 始终生效，不受此开关影响。
const ENRICH_LINKED_PRS = String(process.env.ENRICH_LINKED_PRS || '').toLowerCase() === 'true';

// 「配置跟踪仓」列表默认优先展示的 owner（无 token 时也用它拉公开仓）。
const DEFAULT_REPO_OWNER = process.env.GITHUB_DEFAULT_OWNER || 'Eris-ZZX';

// 可见仓列表缓存：GitHub 的 /user/repos 分页很贵（配额），短缓存够用。
const REPO_LIST_TTL_MS = 60 * 1000;
let repoListCache = null;
let repoListAt = 0;

// 读取并校验配置（启动即失败，配置坏了就看板挂了，早暴露）。
function loadConfigChecked() {
  const cfg = loadConfig();
  if (cfg.columns.length === 0) {
    throw new Error('repos.yaml 缺少 columns 定义');
  }
  if (cfg.repos.length === 0) {
    throw new Error('repos.yaml 缺少 repos 定义');
  }
  for (const r of cfg.repos) {
    if (!r.owner || !r.repo) {
      throw new Error(`repos.yaml 仓库配置缺 owner/repo: ${r.id || '(unnamed)'}`);
    }
  }
  return cfg;
}

let config = loadConfigChecked();

// 热重载：写回 repos.yaml 后立即生效，无需重启进程。
// 同时清空聚合缓存，避免下一次 /api/board 仍返回旧仓清单。
function reloadConfig() {
  config = loadConfigChecked();
  boardCache = null;
  cacheError = null;
  cacheAt = 0;
  return config;
}

// 并发限制：GitHub 未认证 60 req/h，认证 5000 req/h。
// 多仓 × 多 label 的拉取可能打爆配额，这里做简单的并发/缓存保护。
let inFlight = false;
async function refreshBoard(force = false) {
  const now = Date.now();
  if (!force && boardCache && now - cacheAt < CACHE_TTL_MS) return boardCache;
  if (inFlight) return boardCache || [];

  inFlight = true;
  try {
    const issues = await collectIssues(config, {
      enrichLinkedPRs: ENRICH_LINKED_PRS,
      onClosedError: (err, repo) => {
        // closed 侧失败只降级「已完成」列的补充项，open 数据照常上板。
        console.warn(`[workflow-board] closed wf:done 拉取失败（${repo.repo}）: ${err.message}`);
      },
    });
    boardCache = buildBoard(config, issues);
    cacheError = null;
    cacheAt = Date.now();
    return boardCache;
  } catch (err) {
    cacheError = err;
    // 限流/网络失败时保留旧缓存（若存在），保证看板可用。
    if (boardCache) return boardCache;
    throw err;
  } finally {
    inFlight = false;
  }
}

function sendJson(res, status, obj) {
  const body = JSON.stringify(obj);
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
  });
  res.end(body);
}

const MAX_BODY_BYTES = 128 * 1024;

// 是否本机请求（127.0.0.1 / ::1 / ::ffff:127.0.0.1）。
function isLoopback(req) {
  const addr = (req.socket && req.socket.remoteAddress) || '';
  return addr === '127.0.0.1' || addr === '::1' || addr === '::ffff:127.0.0.1';
}

// 读请求体（带大小上限）：不依赖框架，超限直接 413。
function readJsonBody(req) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > MAX_BODY_BYTES) {
        const err = new Error('请求体过大');
        err.status = 413;
        req.destroy();
        reject(err);
        return;
      }
      chunks.push(chunk);
    });
    req.on('error', (err) => {
      const e = new Error(`读取请求体失败: ${err.message}`);
      e.status = 400;
      reject(e);
    });
    req.on('end', () => {
      const text = Buffer.concat(chunks).toString('utf8').trim();
      if (!text) {
        resolve({});
        return;
      }
      try {
        resolve(JSON.parse(text));
      } catch {
        const err = new Error('请求体不是合法 JSON');
        err.status = 400;
        reject(err);
      }
    });
  });
}

// 跟踪列表视图（只含配置字段，绝不含 token）。
function trackedReposView(cfg) {
  return {
    ok: true,
    configPath: resolveConfigPath(),
    doneClosedDays: cfg.doneClosedDays,
    repos: cfg.repos.map((r) => ({
      id: r.id,
      name: r.name,
      owner: r.owner,
      repo: r.repo,
      path: r.path,
      labels: r.labels,
      fullName: `${r.owner}/${r.repo}`,
      tracked: true,
    })),
  };
}

async function handleApiBoard(req, res) {
  try {
    const board = await refreshBoard(false);
    sendJson(res, 200, { ok: true, ...board });
  } catch (err) {
    const status = err.status && err.status >= 400 && err.status <= 599 ? err.status : 500;
    sendJson(res, status, {
      ok: false,
      error: err.message,
      rateLimit: err.rateLimit || null,
      hint: '若持续失败，请检查 GITHUB_TOKEN 是否有效、repos.yaml 仓库是否存在。',
    });
  }
}

async function handleApiHealth(req, res) {
  const cfg = loadConfig(); // 轻量重读，反映磁盘最新配置
  let meta = { cursorSessionSet: false, gatewayKeyCount: 0 };
  try {
    meta = publicMeta(await getSecrets());
  } catch {
    meta = { cursorSessionSet: false, gatewayKeyCount: 0 };
  }
  sendJson(res, 200, {
    ok: true,
    repos: cfg.repos.map((r) => ({ id: r.id, repo: `${r.owner}/${r.repo}` })),
    columns: cfg.columns.length,
    doneClosedDays: cfg.doneClosedDays,
    tokenSet: Boolean(readToken()),
    tokenSource: readToken() ? 'env' : 'none',
    // 只报告「有没有配」，绝不回传 cookie / 网关 key 原值。
    cursorSessionSet: meta.cursorSessionSet,
    gatewayKeyCount: meta.gatewayKeyCount,
    cached: Boolean(boardCache),
    cacheAgeMs: boardCache ? Date.now() - cacheAt : null,
  });
}

// 同一类失败只打一行日志。壳 5 秒轮询，不能把 token 或整段上游正文刷进日志。
const spendWarnings = new Set();

// Spending 失败只影响这一路：不写 board 缓存，看板照常。
async function secretValues() {
  try {
    const secrets = await getSecrets();
    return [secrets.cursorSessionToken, ...(secrets.gatewayKeys || []).map((k) => k.key)];
  } catch {
    return [readCursorSessionToken()];
  }
}

async function handleApiCursorSpend(req, res) {
  const secrets = await secretValues();
  try {
    const spend = await getCursorSpend();
    spendWarnings.clear();
    sendJson(res, 200, scrubSecrets(spend, secrets));
  } catch (err) {
    const status = err instanceof CursorSpendError && err.status ? err.status : 502;
    const code = err instanceof CursorSpendError && err.code ? err.code : 'upstream_error';
    const message = err instanceof CursorSpendError
      ? err.message
      : 'Cursor Spending 数据不可用';
    const warnKey = `${code}:${status}`;
    if (!spendWarnings.has(warnKey)) {
      spendWarnings.add(warnKey);
      console.warn(`[workflow-board] cursor spend 失败: ${code} HTTP ${status}`);
    }
    sendJson(res, status, scrubSecrets({
      ok: false,
      error: message,
      code,
      grokBotSpend: null,
      cursorSpend: null,
      totalSpend: null,
      spendLimit: null,
      percent: null,
    }, secrets));
  }
}

const gatewayWarnings = new Set();

async function handleApiGatewayBalances(req, res) {
  const secrets = await secretValues();
  try {
    const data = await getGatewayBalances();
    gatewayWarnings.clear();
    sendJson(res, 200, scrubSecrets(data, secrets));
  } catch (err) {
    const status = err instanceof SecretStoreError && err.status ? err.status : 503;
    const code = err instanceof SecretStoreError && err.code ? err.code : 'secrets_unreadable';
    if (!gatewayWarnings.has(code)) {
      gatewayWarnings.add(code);
      console.warn(`[workflow-board] gateway balances 失败: ${code} HTTP ${status}`);
    }
    sendJson(res, status, scrubSecrets({
      ok: false,
      error: err instanceof SecretStoreError ? err.message : '网关余额不可用',
      code,
      items: [],
    }, secrets));
  }
}

// 壳写完 DPAPI 文件后打这个空请求，让花费/网关缓存立刻失效。
// body 即使带了密钥也丢弃，不记日志、不写入。
async function handleApiSecretsReload(req, res) {
  if (!isLoopback(req)) {
    sendJson(res, 403, { ok: false, error: '仅允许本机重新加载密钥' });
    return;
  }
  try {
    await readJsonBody(req);
  } catch {
    // 空 body 或坏 JSON 都不当成失败：密钥不从这里进。
  }
  clearSecretCache();
  clearSpendCache();
  clearGatewayCache();
  try {
    const meta = publicMeta(await getSecrets({ force: true }));
    sendJson(res, 200, { ok: true, reloaded: true, ...meta });
  } catch (err) {
    const code = err instanceof SecretStoreError && err.code ? err.code : 'secrets_unreadable';
    console.warn(`[workflow-board] secrets reload 失败: ${code}`);
    sendJson(res, 503, { ok: false, error: '本机密钥无法读取', code });
  }
}

function handleApiReposGet(req, res) {
  try {
    // 以磁盘为准：手工改了 yaml 也能立刻看到（与 /api/health 的口径一致）。
    sendJson(res, 200, trackedReposView(loadConfigChecked()));
  } catch (err) {
    sendJson(res, 500, { ok: false, error: err.message });
  }
}

async function handleApiReposPut(req, res) {
  // 写接口只接受本机调用：改的是磁盘上的 repos.yaml，不能让局域网内其它机器随便改。
  // 确有需要（例如在另一台机器上跑壳）可显式设 ALLOW_REMOTE_WRITE=true。
  if (!isLoopback(req) && String(process.env.ALLOW_REMOTE_WRITE || '').toLowerCase() !== 'true') {
    sendJson(res, 403, {
      ok: false,
      error: 'PUT /api/repos 仅允许本机调用',
      hint: '需要远程写入时在服务端设 ALLOW_REMOTE_WRITE=true。',
    });
    return;
  }

  let body;
  try {
    body = await readJsonBody(req);
  } catch (err) {
    sendJson(res, err.status || 400, { ok: false, error: err.message });
    return;
  }

  // 兼容两种写法：{ repos: [...] } 或直接 [...]。
  const rawList = Array.isArray(body) ? body : body && body.repos;
  let desired;
  try {
    desired = normalizeDesiredRepos(rawList);
  } catch (err) {
    sendJson(res, err.status || 400, { ok: false, error: err.message });
    return;
  }

  const filePath = resolveConfigPath();
  let saved;
  try {
    saved = saveReposYaml(filePath, desired);
  } catch (err) {
    sendJson(res, 500, { ok: false, error: `写入 repos.yaml 失败: ${err.message}` });
    return;
  }

  try {
    reloadConfig();
  } catch (err) {
    // 回滚：写出的配置若无法加载，恢复原文，宁可本次保存失败也不让服务下次启动挂掉。
    try {
      writeReposYaml(filePath, saved.original);
      reloadConfig();
    } catch {
      // 回滚也失败时保持原错误返回，日志里留下细节。
      console.error('[workflow-board] repos.yaml 回滚失败，请手工检查该文件');
    }
    sendJson(res, 500, { ok: false, error: `新配置无法加载，已回滚: ${err.message}` });
    return;
  }

  console.log(
    `[workflow-board] repos.yaml 已更新并热重载：共 ${config.repos.length} 仓`
      + `（新增 ${saved.added.length}、移除 ${saved.removed.length}）`,
  );

  sendJson(res, 200, {
    ...trackedReposView(config),
    added: saved.added,
    removed: saved.removed,
    reloaded: true,
  });
}

async function fetchVisibleRepos(force = false) {
  const now = Date.now();
  if (!force && repoListCache && now - repoListAt < REPO_LIST_TTL_MS) return repoListCache;
  const items = await listVisibleRepos({ owner: DEFAULT_REPO_OWNER, maxPages: 3 });
  repoListCache = items;
  repoListAt = Date.now();
  return items;
}

// 排序：已跟踪优先 → 默认 owner 优先 → 最近推送倒序。
function compareRepos(a, b) {
  if (a.tracked !== b.tracked) return a.tracked ? -1 : 1;
  const da = String(a.owner).toLowerCase() === DEFAULT_REPO_OWNER.toLowerCase() ? 0 : 1;
  const db = String(b.owner).toLowerCase() === DEFAULT_REPO_OWNER.toLowerCase() ? 0 : 1;
  if (da !== db) return da - db;
  return String(b.pushedAt || '').localeCompare(String(a.pushedAt || ''));
}

function positiveInt(value, fallback, max) {
  if (value === null || value === undefined || value === '') return fallback;
  const n = Number(value);
  if (!Number.isInteger(n) || n < 1) return null;
  return Math.min(n, max);
}

async function handleApiGithubRepos(req, res, url) {
  const q = String(url.searchParams.get('q') || '').trim();
  const page = positiveInt(url.searchParams.get('page'), 1, 10000);
  const perPage = positiveInt(url.searchParams.get('perPage'), 30, 100);
  if (page === null) {
    sendJson(res, 400, { ok: false, error: 'page 必须是正整数' });
    return;
  }
  if (perPage === null) {
    sendJson(res, 400, { ok: false, error: 'perPage 必须是正整数' });
    return;
  }

  let items;
  try {
    items = await fetchVisibleRepos(Boolean(url.searchParams.get('refresh')));
  } catch (err) {
    const status = err.status === 401 ? 401 : err.status === 403 ? 403 : err.status === 404 ? 404 : 502;
    sendJson(res, status, {
      ok: false,
      error: err.message,
      rateLimit: err.rateLimit || null,
      hint: readToken()
        ? '检查 token 是否有效 / 是否被限流。'
        : '未设置 GITHUB_TOKEN，匿名配额仅 60 次/小时，且只能列默认 owner 的公开仓。',
    });
    return;
  }

  const trackedKeys = new Set(config.repos.map((r) => `${r.owner}/${r.repo}`.toLowerCase()));
  const needle = q.toLowerCase();
  const filtered = items
    .map((r) => ({ ...r, tracked: trackedKeys.has(`${r.owner}/${r.repo}`.toLowerCase()) }))
    .filter((r) => {
      if (!needle) return true;
      return (
        r.fullName.toLowerCase().includes(needle)
        || String(r.description || '').toLowerCase().includes(needle)
      );
    })
    .sort(compareRepos);

  const start = (page - 1) * perPage;
  const slice = filtered.slice(start, start + perPage);
  sendJson(res, 200, {
    ok: true,
    q,
    page,
    perPage,
    total: filtered.length,
    hasMore: start + slice.length < filtered.length,
    trackedCount: filtered.filter((r) => r.tracked).length,
    items: slice,
  });
}

function handleRoot(req, res) {
  const cfg = loadConfig();
  const lines = [
    'workflow-board API service',
    `port: ${Number(process.env.PORT) || 3000}`,
    `repos: ${cfg.repos.map((r) => r.repo).join(', ')}`,
    'endpoints: GET /api/board, GET /api/health, GET|PUT /api/repos, GET /api/github/repos, GET /api/cursor/spend, GET /api/gateway/balances, POST /api/secrets/reload',
    'client: desktop-win/ (WPF edge-dock shell)',
  ];
  res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
  res.end(lines.join('\n'));
}

const ROUTES = {
  '/api/board': { GET: handleApiBoard },
  '/api/health': { GET: handleApiHealth },
  '/api/repos': { GET: handleApiReposGet, PUT: handleApiReposPut },
  '/api/github/repos': { GET: handleApiGithubRepos },
  '/api/cursor/spend': { GET: handleApiCursorSpend },
  '/api/gateway/balances': { GET: handleApiGatewayBalances },
  '/api/secrets/reload': { POST: handleApiSecretsReload },
  '/': { GET: handleRoot },
};

function handleRequest(req, res) {
  const u = new URL(req.url, 'http://localhost');
  const route = ROUTES[u.pathname];

  if (!route) {
    sendJson(res, 404, { ok: false, error: 'Not Found' });
    return;
  }

  const handler = route[req.method];
  if (!handler) {
    res.writeHead(405, {
      'Content-Type': 'text/plain; charset=utf-8',
      Allow: Object.keys(route).join(', '),
    });
    res.end('Method Not Allowed');
    return;
  }

  Promise.resolve()
    .then(() => handler(req, res, u))
    .catch((err) => {
      // 兜底：任何未捕获异常都要变成 JSON 错误，不让连接悬着。
      if (res.headersSent) return;
      sendJson(res, 500, { ok: false, error: err.message || '内部错误' });
    });
}

const server = http.createServer(handleRequest);

function startServer(port = Number(process.env.PORT) || 3000) {
  return new Promise((resolve) => {
    server.listen(port, async () => {
      const actual = server.address().port;
      console.log(`[workflow-board] http://localhost:${actual}`);
      console.log(`[workflow-board] repos: ${config.repos.map((r) => r.repo).join(', ')}`);
      console.log(`[workflow-board] done 列 closed 窗口: ${config.doneClosedDays} 天`);
      console.log(`[workflow-board] token: ${readToken() ? '从环境变量读取（不出浏览器/壳）' : '未设置（匿名只读，配额有限）'}`);
      let sessionLabel = '未设置（花费圆环显示未配置）';
      let gatewayLabel = '0';
      try {
        const meta = publicMeta(await getSecrets());
        sessionLabel = meta.cursorSessionSet ? '已配置（不出响应/壳）' : '未设置（花费圆环显示未配置）';
        gatewayLabel = String(meta.gatewayKeyCount);
      } catch {
        sessionLabel = '读取失败（看板仍可用）';
        gatewayLabel = '读取失败';
      }
      console.log(`[workflow-board] cursor session: ${sessionLabel}`);
      console.log(`[workflow-board] gateway keys: ${gatewayLabel}`);
      resolve(actual);
    });
  });
}

if (require.main === module) {
  startServer();
}

module.exports = {
  server,
  startServer,
  refreshBoard,
  reloadConfig,
  isLoopback,
  getConfig: () => config,
  clearSpendCache,
  clearGatewayCache,
  clearSecretCache,
  handleRequest,
};

