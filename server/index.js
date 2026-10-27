'use strict';
// 看板 HTTP 服务：
//   GET /            中文只读看板静态页（public/）
//   GET /api/board   聚合 JSON（五列分列，详见 README）
//   GET /api/health  健康检查（仅返回配置概要与 token 状态，不泄漏 token 本体）
// 全部响应仅来自本服务；GitHub token 仅存在于服务端环境变量，不进入任何前端可访问的响应体。
const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');
const { loadConfig, readToken } = require('./config');
const { fetchIssuesByLabels, fetchLinkedPRs } = require('./github');
const { normalizeIssue, buildBoard } = require('./board');

const ROOT = path.join(__dirname, '..');
const PUBLIC_DIR = path.join(ROOT, 'public');
const STATIC_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
  '.map': 'application/json; charset=utf-8',
};

let boardCache = null;
let cacheError = null;
let cacheAt = 0;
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

const config = loadConfigChecked();

// 并发限制：GitHub 未认证 60 req/h，认证 5000 req/h。
// 多仓 × 多 label 的 search 调用可能打爆配额，这里做简单的并发/缓存保护。
let inFlight = false;
async function refreshBoard(force = false) {
  const now = Date.now();
  if (!force && boardCache && now - cacheAt < CACHE_TTL_MS) return boardCache;
  if (inFlight) return boardCache || [];

  inFlight = true;
  try {
    const issues = [];
    for (const repo of config.repos) {
      // 每仓只查一次 search（labels 用 OR 查询），名单内的 wf:* 都命中。
      const raw = await fetchIssuesByLabels(repo.owner, repo.repo, config.columns.map((c) => c.label), {
        maxPages: 2,
      });
      for (const it of raw) {
        const issue = normalizeIssue(repo, it);
        // 可选 enrich：把 timeline 抓到的关联 PR 补进 linkedPRs（已去重）。
        if (ENRICH_LINKED_PRS) {
          try {
            const prs = await fetchLinkedPRs(repo.owner, repo.repo, it.number, { maxPages: 1 });
            const nums = prs.map((p) => p.number);
            issue.linkedPRs = [...new Set([...(issue.linkedPRs || []), ...nums])];
          } catch {
            // timeline 失败（限流/权限）时静默降级，正文提取的 PR 仍在。
          }
        }
        issues.push(issue);
      }
    }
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
    tokenSet: Boolean(readToken()),
    tokenSource: readToken() ? 'env' : 'none',
    cached: Boolean(boardCache),
    cacheAgeMs: boardCache ? Date.now() - cacheAt : null,
  });
}

function serveStatic(req, res, urlPath) {
  let rel = decodeURIComponent(urlPath);
  if (rel.endsWith('/')) rel += 'index.html';
  if (rel === '/') rel = 'index.html';
  rel = rel.replace(/^\/+/, ''); // 去掉前导 /，避免跨平台 path.join 丢根
  // 防目录穿越
  const filePath = path.normalize(path.join(PUBLIC_DIR, rel));
  if (!filePath.startsWith(PUBLIC_DIR + path.sep) && filePath !== PUBLIC_DIR) {
    res.writeHead(403, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Forbidden');
    return;
  }
  fs.stat(filePath, (err, st) => {
    if (err || !st.isFile()) {
      res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' });
      res.end('Not Found');
      return;
    }
    const ext = path.extname(filePath).toLowerCase();
    const type = STATIC_TYPES[ext] || 'application/octet-stream';
    const stream = fs.createReadStream(filePath);
    res.writeHead(200, {
      'Content-Type': type,
      'Cache-Control': ext === '.html' ? 'no-cache' : 'public, max-age=3600',
    });
    stream.pipe(res);
  });
}

const server = http.createServer((req, res) => {
  const u = new URL(req.url, 'http://localhost');
  const pathname = u.pathname;

  if (req.method !== 'GET') {
    res.writeHead(405, { 'Content-Type': 'text/plain; charset=utf-8', Allow: 'GET' });
    res.end('Method Not Allowed');
    return;
  }

  if (pathname === '/api/board') return handleApiBoard(req, res);
  if (pathname === '/api/health') return handleApiHealth(req, res);
  if (pathname.startsWith('/api/')) {
    sendJson(res, 404, { ok: false, error: 'Not Found' });
    return;
  }
  return serveStatic(req, res, pathname);
});

const PORT = Number(process.env.PORT) || 3000;
server.listen(PORT, () => {
  console.log(`[workflow-board] http://localhost:${PORT}`);
  console.log(`[workflow-board] repos: ${config.repos.map((r) => r.repo).join(', ')}`);
  console.log(`[workflow-board] token: ${readToken() ? '从环境变量读取（不出浏览器）' : '未设置（匿名只读，配额有限）'}`);
});

module.exports = { server, refreshBoard };
