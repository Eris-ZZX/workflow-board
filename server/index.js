'use strict';
// 看板 HTTP 服务（Node 原生，零运行时依赖）：
//   GET  /                  API 概览（纯文本，便于 curl 自检）
//   GET  /api/board         聚合 JSON（五列分列，详见 README）
//   GET  /api/health        健康检查（仅返回配置概要与 token 状态，不泄漏 token 本体）
//   GET  /api/repos         当前跟踪仓（与内存中的 repos.yaml 一致）
//   PUT  /api/repos         合并写回跟踪列表并热重载（不必重启进程）
//   GET  /api/github/repos  当前 token 可见的 GitHub 仓，标 tracked
// 响应仅来自本服务；GitHub token 只存在于服务端环境变量，不进入任何响应体。
// 前端消费方：desktop-win/（WPF 贴边原生壳）；本仓不再内置网页前端。
const http = require('node:http');
const fs = require('node:fs');
const { loadConfig, readToken, resolveConfigPath } = require('./config');
const { collectIssues } = require('./aggregate');
const { buildBoard } = require('./board');
const { fetchVisibleRepos } = require('./github');
const {
  parseTrackedBody,
  parsePage,
  parseQuery,
  applyTracked,
  mergeReposYaml,
  toPublicRepo,
} = require('./repos');

let boardCache = null;
let cacheError = null;
let cacheAt = 0;
let cacheEpoch = -1;
let configEpoch = 0;
let flight = null;
let flightEpoch = -1;
let activeConfig = null;
const CACHE_TTL_MS = 30 * 1000; // 聚合结果缓存 30s，短轮询打缓存不打 GitHub

// 服务端可选：经 issue timeline 事件（cross-referenced）补充关联 PR。
// 默认关闭（省 1 次/issue 的 GitHub 调用）；开启后每 issue 多一次 timeline 请求。
// 正文提取的关联 PR 始终生效，不受此开关影响。
const ENRICH_LINKED_PRS = String(process.env.ENRICH_LINKED_PRS || '').toLowerCase() === 'true';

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

function currentConfig() {
  if (!activeConfig) activeConfig = loadConfigChecked();
  return activeConfig;
}

// PUT /api/repos 写盘后调用：换内存配置并丢掉看板缓存，下一次 /api/board 用新列表。
function hotReloadConfig() {
  activeConfig = loadConfigChecked();
  configEpoch += 1;
  boardCache = null;
  cacheEpoch = -1;
  cacheAt = 0;
  cacheError = null;
  return activeConfig;
}

// 并发限制：GitHub 未认证 60 req/h，认证 5000 req/h。
// 同一代配置共享一次 in-flight；热重载会抬高 configEpoch，下一次请求重新拉取。
async function refreshBoard(force = false) {
  const epoch = configEpoch;
  const now = Date.now();
  if (!force && boardCache && cacheEpoch === epoch && now - cacheAt < CACHE_TTL_MS) {
    return boardCache;
  }
  if (!force && flight && flightEpoch === epoch) return flight;

  const run = (async () => {
    try {
      const cfg = currentConfig();
      const issues = await collectIssues(cfg, {
        enrichLinkedPRs: ENRICH_LINKED_PRS,
        onClosedError: (err, repo) => {
          // closed 侧失败只降级「已完成」列的补充项，open 数据照常上板。
          console.warn(`[workflow-board] closed wf:done 拉取失败（${repo.repo}）: ${err.message}`);
        },
      });
      const board = buildBoard(cfg, issues);
      if (epoch === configEpoch) {
        boardCache = board;
        cacheEpoch = epoch;
        cacheError = null;
        cacheAt = Date.now();
      }
      return board;
    } catch (err) {
      cacheError = err;
      // 限流/网络失败时保留旧缓存（若仍是同一代配置），保证看板可用。
      if (boardCache && epoch === configEpoch) return boardCache;
      throw err;
    }
  })();

  flight = run;
  flightEpoch = epoch;
  try {
    return await run;
  } finally {
    if (flight === run) flight = null;
  }
}

// token 只活在环境变量里。即便上游或字段意外夹带了原文，响应里也要抹掉。
function sendJson(res, status, obj) {
  let body = JSON.stringify(obj);
  const token = readToken();
  if (token && body.includes(token)) body = body.split(token).join('[redacted]');
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
  });
  res.end(body);
}

function readBody(req, limit = 1_000_000) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    let settled = false;
    const fail = (err) => {
      if (settled) return;
      settled = true;
      reject(err);
    };
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > limit) {
        fail(Object.assign(new Error('请求体过大'), { status: 413 }));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      if (settled) return;
      settled = true;
      resolve(Buffer.concat(chunks).toString('utf8'));
    });
    req.on('error', fail);
  });
}

function replaceFile(tmp, dest) {
  if (process.platform === 'win32') {
    const bak = `${dest}.bak`;
    if (fs.existsSync(bak)) fs.unlinkSync(bak);
    if (fs.existsSync(dest)) fs.renameSync(dest, bak);
    try {
      fs.renameSync(tmp, dest);
      if (fs.existsSync(bak)) fs.unlinkSync(bak);
    } catch (err) {
      if (fs.existsSync(bak)) fs.renameSync(bak, dest);
      throw err;
    }
    return;
  }
  fs.renameSync(tmp, dest);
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

function handleApiHealth(req, res) {
  const cfg = loadConfig(); // 轻量重读，反映磁盘最新配置
  sendJson(res, 200, {
    ok: true,
    repos: cfg.repos.map((r) => ({ id: r.id, repo: `${r.owner}/${r.repo}` })),
    columns: cfg.columns.length,
    doneClosedDays: cfg.doneClosedDays,
    tokenSet: Boolean(readToken()),
    tokenSource: readToken() ? 'env' : 'none',
    cached: Boolean(boardCache),
    cacheAgeMs: boardCache ? Date.now() - cacheAt : null,
  });
}

function handleGetRepos(req, res) {
  const cfg = currentConfig();
  sendJson(res, 200, { ok: true, repos: cfg.repos.map(toPublicRepo) });
}

async function handlePutRepos(req, res) {
  let raw;
  try {
    raw = await readBody(req);
  } catch (err) {
    sendJson(res, err.status || 400, { ok: false, error: err.message || '读取请求体失败' });
    return;
  }
  let json;
  try {
    json = raw.trim() ? JSON.parse(raw) : null;
  } catch {
    sendJson(res, 400, { ok: false, error: '请求体不是合法 JSON' });
    return;
  }
  const parsed = parseTrackedBody(json);
  if (parsed.error) {
    sendJson(res, 400, { ok: false, error: parsed.error });
    return;
  }

  const filePath = resolveConfigPath();
  let nextYaml;
  try {
    nextYaml = mergeReposYaml(fs.readFileSync(filePath, 'utf8'), parsed.repos);
  } catch (err) {
    sendJson(res, err.status || 500, { ok: false, error: err.message || '合并 repos.yaml 失败' });
    return;
  }

  const tmp = `${filePath}.tmp`;
  try {
    fs.writeFileSync(tmp, nextYaml, 'utf8');
    const cfg = loadConfig(tmp);
    if (!cfg.columns.length) throw new Error('columns 丢失');
    if (!cfg.repos.length) throw new Error('跟踪列表不能为空');
    for (const repo of cfg.repos) {
      if (!repo.owner || !repo.repo) throw new Error(`写回结果缺 owner/repo: ${repo.id || '(unnamed)'}`);
    }
    replaceFile(tmp, filePath);
  } catch (err) {
    if (fs.existsSync(tmp)) {
      try { fs.unlinkSync(tmp); } catch { /* 临时文件清不掉也不掩盖原错误 */ }
    }
    sendJson(res, 500, { ok: false, error: `写回校验失败：${err.message}` });
    return;
  }

  let cfg;
  try {
    cfg = hotReloadConfig();
  } catch (err) {
    sendJson(res, 500, { ok: false, error: `已写入但热重载失败：${err.message}` });
    return;
  }
  console.log(`[workflow-board] 跟踪仓已更新: ${cfg.repos.map((r) => r.repo).join(', ')}`);
  sendJson(res, 200, { ok: true, repos: cfg.repos.map(toPublicRepo) });
}

function githubErrorStatus(err) {
  if (err.status === 401 || err.status === 403) return err.status;
  return 502;
}

function githubErrorMessage(err) {
  if (err.status === 401) return 'GitHub 认证失败（401），请检查 GITHUB_TOKEN / GH_TOKEN';
  if (err.status === 403) return 'GitHub 拒绝访问（403），可能是权限不足或触发限流';
  if (err.status) return `GitHub 请求失败（${err.status}）`;
  return 'GitHub 请求失败（网络）';
}

async function handleGithubRepos(req, res, url) {
  if (!readToken()) {
    sendJson(res, 401, { ok: false, error: '未配置 GITHUB_TOKEN 或 GH_TOKEN' });
    return;
  }
  const page = parsePage(url.searchParams.get('page'));
  if (page.error) {
    sendJson(res, 400, { ok: false, error: page.error });
    return;
  }
  const query = parseQuery(url.searchParams.get('q'));
  if (query.error) {
    sendJson(res, 400, { ok: false, error: query.error });
    return;
  }
  try {
    const listed = await fetchVisibleRepos({ q: query.q, page: page.page });
    const repos = applyTracked(listed.repos, currentConfig().repos);
    sendJson(res, 200, {
      ok: true,
      q: query.q,
      page: page.page,
      perPage: listed.perPage,
      hasMore: listed.hasMore,
      repos,
    });
  } catch (err) {
    sendJson(res, githubErrorStatus(err), { ok: false, error: githubErrorMessage(err) });
  }
}

function handleRoot(req, res) {
  const cfg = currentConfig();
  const lines = [
    'workflow-board API service',
    `port: ${Number(process.env.PORT) || 3000}`,
    `repos: ${cfg.repos.map((r) => r.repo).join(', ')}`,
    'endpoints: GET /api/board, GET /api/health, GET /api/repos, PUT /api/repos, GET /api/github/repos',
    'client: desktop-win/ (WPF edge-dock shell)',
  ];
  res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
  res.end(lines.join('\n'));
}

function requestHandler(req, res) {
  let url;
  try {
    url = new URL(req.url, 'http://localhost');
  } catch {
    sendJson(res, 400, { ok: false, error: '无法解析请求路径' });
    return;
  }
  const { pathname } = url;

  if (pathname === '/api/repos' && req.method === 'PUT') {
    handlePutRepos(req, res).catch((err) => {
      if (!res.headersSent) sendJson(res, 500, { ok: false, error: '内部错误' });
      else console.error(`[workflow-board] PUT /api/repos: ${err.message}`);
    });
    return;
  }
  if (pathname === '/api/repos' && req.method === 'GET') {
    handleGetRepos(req, res);
    return;
  }
  if (pathname === '/api/github/repos' && req.method === 'GET') {
    handleGithubRepos(req, res, url).catch((err) => {
      if (!res.headersSent) sendJson(res, 500, { ok: false, error: '内部错误' });
      else console.error(`[workflow-board] GET /api/github/repos: ${err.message}`);
    });
    return;
  }

  if (req.method !== 'GET') {
    const allow = pathname === '/api/repos' ? 'GET, PUT' : 'GET';
    res.writeHead(405, { 'Content-Type': 'text/plain; charset=utf-8', Allow: allow });
    res.end('Method Not Allowed');
    return;
  }

  if (pathname === '/api/board') {
    handleApiBoard(req, res).catch((err) => {
      if (!res.headersSent) sendJson(res, 500, { ok: false, error: '内部错误' });
      else console.error(`[workflow-board] GET /api/board: ${err.message}`);
    });
    return;
  }
  if (pathname === '/api/health') {
    handleApiHealth(req, res);
    return;
  }
  if (pathname === '/') {
    handleRoot(req, res);
    return;
  }
  sendJson(res, 404, { ok: false, error: 'Not Found' });
}

let httpServer = null;

function logStartup(port) {
  const cfg = currentConfig();
  console.log(`[workflow-board] http://localhost:${port}`);
  console.log(`[workflow-board] repos: ${cfg.repos.map((r) => r.repo).join(', ')}`);
  console.log(`[workflow-board] done 列 closed 窗口: ${cfg.doneClosedDays} 天`);
  console.log(`[workflow-board] token: ${readToken() ? '从环境变量读取（不出浏览器/壳）' : '未设置（匿名只读，配额有限）'}`);
}

function startServer(port = Number(process.env.PORT) || 3000, host) {
  if (!activeConfig) activeConfig = loadConfigChecked();
  if (httpServer && httpServer.listening) return Promise.resolve(httpServer.address().port);
  httpServer = http.createServer(requestHandler);
  return new Promise((resolve) => {
    const onListen = () => {
      const actual = httpServer.address().port;
      logStartup(actual);
      resolve(actual);
    };
    if (host) httpServer.listen(port, host, onListen);
    else httpServer.listen(port, onListen);
  });
}

function stopServer() {
  return new Promise((resolve) => {
    if (!httpServer || !httpServer.listening) {
      httpServer = null;
      resolve();
      return;
    }
    httpServer.close(() => {
      httpServer = null;
      resolve();
    });
  });
}

if (require.main === module) {
  try {
    activeConfig = loadConfigChecked();
  } catch (err) {
    console.error(`[workflow-board] 配置无效: ${err.message}`);
    process.exit(1);
  }
  const port = Number(process.env.PORT) || 3000;
  startServer(port).catch((err) => {
    console.error(`[workflow-board] 启动失败: ${err.message}`);
    process.exit(1);
  });
}

module.exports = {
  startServer,
  stopServer,
  refreshBoard,
  hotReloadConfig,
  requestHandler,
};
