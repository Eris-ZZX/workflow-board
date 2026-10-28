'use strict';
// 看板 HTTP 服务（Node 原生，零运行时依赖）：
//   GET /            API 概览（纯文本，便于 curl 自检）
//   GET /api/board   聚合 JSON（五列分列，详见 README）
//   GET /api/health  健康检查（仅返回配置概要与 token 状态，不泄漏 token 本体）
// 响应仅来自本服务；GitHub token 只存在于服务端环境变量，不进入任何响应体。
// 前端消费方：desktop-win/（WPF 贴边原生壳）；本仓不再内置网页前端。
const http = require('node:http');
const { loadConfig, readToken } = require('./config');
const { fetchIssuesByLabels, fetchLinkedPRs } = require('./github');
const { normalizeIssue, buildBoard } = require('./board');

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
// 多仓 × 多 label 的拉取可能打爆配额，这里做简单的并发/缓存保护。
let inFlight = false;
async function refreshBoard(force = false) {
  const now = Date.now();
  if (!force && boardCache && now - cacheAt < CACHE_TTL_MS) return boardCache;
  if (inFlight) return boardCache || [];

  inFlight = true;
  try {
    const issues = [];
    for (const repo of config.repos) {
      // 每仓拉 open issues（labels 过滤在 github.js 内按 label 分别拉取去重）。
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

function handleRoot(req, res) {
  const cfg = loadConfig();
  const lines = [
    'workflow-board API service',
    `port: ${Number(process.env.PORT) || 3000}`,
    `repos: ${cfg.repos.map((r) => r.repo).join(', ')}`,
    'endpoints: GET /api/board, GET /api/health',
    'client: desktop-win/ (WPF edge-dock shell)',
  ];
  res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
  res.end(lines.join('\n'));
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
  if (pathname === '/') return handleRoot(req, res);
  sendJson(res, 404, { ok: false, error: 'Not Found' });
});

const PORT = Number(process.env.PORT) || 3000;
server.listen(PORT, () => {
  console.log(`[workflow-board] http://localhost:${PORT}`);
  console.log(`[workflow-board] repos: ${config.repos.map((r) => r.repo).join(', ')}`);
  console.log(`[workflow-board] token: ${readToken() ? '从环境变量读取（不出浏览器/壳）' : '未设置（匿名只读，配额有限）'}`);
});

module.exports = { server, refreshBoard };