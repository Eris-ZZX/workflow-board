'use strict';
// GitHub REST API 只读客户端。
// 全部请求都带 Authorization: Bearer <token>（token 仅服务端 env 读取，不出浏览器）。
// 仅 GET：拉取仓库 open issues、issue 的 timeline（取关联 PR 事件）、
// issue 的 linked pull requests（GitHub 社区版未公开该 GraphQL 字段，用 timeline 事件替代）。

// GITHUB_API 可用环境变量覆盖（GitHub Enterprise / 本地 stub 自测）。
// 调用时解析而非模块加载时解析，便于测试内切到本地 stub。
function githubApiBase() {
  return process.env.GITHUB_API || 'https://api.github.com';
}

function userAgent() {
  return `workflow-board/1.0 (${process.platform}; node ${process.version})`;
}

function tokenAuth() {
  const { readToken } = require('./config');
  const token = readToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
}

function githubHeaders() {
  return {
    'User-Agent': userAgent(),
    Accept: 'application/vnd.github+json',
    'X-GitHub-Api-Version': '2022-11-28',
    ...tokenAuth(),
  };
}

// 通用 GET：自动处理分页（最多 maxPages 页）与 403 限流提示。
// opts: { url, token?, maxPages?, timeoutMs? }
async function githubGet(url, opts = {}) {
  const maxPages = opts.maxPages || 5;
  const pageSize = opts.pageSize || 100;
  const timeoutMs = opts.timeoutMs || 30000;

  const out = [];
  for (let page = 1; page <= maxPages; page += 1) {
    const sep = url.includes('?') ? '&' : '?';
    const target = `${url}${sep}per_page=${pageSize}&page=${page}`;
    // eslint-disable-next-line no-await-in-loop
    const res = await fetch(target, {
      headers: githubHeaders(),
      signal: AbortSignal.timeout(timeoutMs),
    });

    if (!res.ok) {
      const body = await res.text().catch(() => '');
      const err = new Error(`GitHub API ${res.status} ${res.statusText}: ${url}`);
      err.status = res.status;
      err.rateLimit = res.headers.get('x-ratelimit-remaining');
      err.body = body.slice(0, 500);
      throw err;
    }

    const json = await res.json();
    if (Array.isArray(json)) out.push(...json);
    else out.push(json);

    const link = res.headers.get('link') || '';
    if (!/rel="next"/.test(link)) break;
    if (json.length < pageSize) break;
  }
  return out;
}

// 拉取某个仓库的 issues（按 label + state 过滤）。返回原始 issue 数组。
// opts.state: 'open'（默认）| 'closed' | 'all'；opts.maxPages 控制分页上限。
async function fetchIssuesByLabels(owner, repo, labels, opts = {}) {
  // 按 label 分别拉 /repos/.../issues（比 search 更稳）。多 label 按 number 去重合并。
  const labelList = Array.isArray(labels) && labels.length ? labels : [''];
  const state = opts.state || 'open';
  const byNumber = new Map();
  for (const label of labelList) {
    const qs = label
      ? `state=${encodeURIComponent(state)}&labels=${encodeURIComponent(label)}`
      : `state=${encodeURIComponent(state)}`;
    const url = `${githubApiBase()}/repos/${owner}/${repo}/issues?${qs}`;
    // eslint-disable-next-line no-await-in-loop
    const arr = await githubGet(url, { ...opts, maxPages: opts.maxPages || 2 });
    for (const it of arr) {
      if (it && !it.pull_request && !byNumber.has(it.number)) {
        byNumber.set(it.number, it);
      }
    }
  }
  return [...byNumber.values()];
}

// 从 issue 的 timeline 事件提取关联 PR 行：CrossReferenced 事件里的 source.issue
// 若是 PR（含 pull_request 字段）即视为关联。返回 PR 对象数组（去重）。
async function fetchLinkedPRs(owner, repo, issueNumber, opts = {}) {
  const url = `${githubApiBase()}/repos/${owner}/${repo}/issues/${issueNumber}/timeline`;
  const events = await githubGet(url, { ...opts, maxPages: 1 });
  const prs = [];
  const seen = new Set();
  for (const ev of events) {
    if (ev.event === 'cross-referenced' && ev.source && ev.source.issue) {
      const src = ev.source.issue;
      if (src.pull_request && !seen.has(src.number)) {
        seen.add(src.number);
        prs.push({
          number: src.number,
          title: src.title || '',
          state: src.state || '',
          html_url: src.html_url || `https://github.com/${owner}/${repo}/pull/${src.number}`,
        });
      }
    }
  }
  return prs;
}

// 取单个 issue 详情（含 assignees、labels 的完整结构）。
async function fetchIssue(owner, repo, issueNumber, opts = {}) {
  const url = `${githubApiBase()}/repos/${owner}/${repo}/issues/${issueNumber}`;
  const data = await githubGet(url, { ...opts, maxPages: 1 });
  return Array.isArray(data) ? data[0] : data;
}

// 单次 GET（不自动翻页）。token 只放在 Authorization 头，调用方不得把响应原样外抛。
async function githubFetch(url, opts = {}) {
  const timeoutMs = opts.timeoutMs || 30000;
  const res = await fetch(url, {
    headers: githubHeaders(),
    signal: AbortSignal.timeout(timeoutMs),
  });
  const text = await res.text();
  let json = null;
  if (text) {
    try {
      json = JSON.parse(text);
    } catch {
      json = null;
    }
  }
  if (!res.ok) {
    const err = new Error(`GitHub API ${res.status}`);
    err.status = res.status;
    err.rateLimit = res.headers.get('x-ratelimit-remaining');
    throw err;
  }
  const link = res.headers.get('link') || '';
  return { json, hasNext: /rel="next"/.test(link) };
}

// 只拷贝看板需要的字段，丢掉 permissions / token 等其余属性。
function mapVisibleRepo(item) {
  if (!item || typeof item !== 'object') return null;
  const owner = item.owner && item.owner.login ? String(item.owner.login) : '';
  const repo = item.name ? String(item.name) : '';
  if (!owner || !repo) return null;
  return {
    owner,
    repo,
    fullName: item.full_name ? String(item.full_name) : `${owner}/${repo}`,
    description: item.description ? String(item.description) : '',
    private: Boolean(item.private),
    htmlUrl: item.html_url ? String(item.html_url) : `https://github.com/${owner}/${repo}`,
  };
}

// 拉一页「当前 token 可见」的仓库。
// q 为空：GET /user/repos（认证用户能看到的仓）。
// q 非空：GET /search/repositories（认证搜索含 token 可见的私有仓）。
// 分页由调用方传 page；是否还有下一页看 Link 头，搜索接口再补 total_count。
async function fetchVisibleRepos({ q = '', page = 1, perPage = 30 } = {}) {
  const query = String(q || '').trim();
  const params = new URLSearchParams();
  params.set('per_page', String(perPage));
  params.set('page', String(page));

  let url;
  if (!query) {
    params.set('visibility', 'all');
    params.set('affiliation', 'owner,collaborator,organization_member');
    params.set('sort', 'updated');
    params.set('direction', 'desc');
    url = `${githubApiBase()}/user/repos?${params}`;
  } else {
    params.set('q', query);
    params.set('sort', 'updated');
    params.set('order', 'desc');
    url = `${githubApiBase()}/search/repositories?${params}`;
  }

  const { json, hasNext } = await githubFetch(url);
  let rawItems;
  let hasMore = hasNext;
  if (!query) {
    if (!Array.isArray(json)) {
      const err = new Error('GitHub 仓库列表格式异常');
      err.status = 502;
      throw err;
    }
    rawItems = json;
  } else {
    if (!json || !Array.isArray(json.items)) {
      const err = new Error('GitHub 搜索结果格式异常');
      err.status = 502;
      throw err;
    }
    rawItems = json.items;
    if (!hasMore && typeof json.total_count === 'number') {
      hasMore = page * perPage < json.total_count;
    }
  }

  return {
    repos: rawItems.map(mapVisibleRepo).filter(Boolean),
    hasMore,
    perPage,
  };
}

module.exports = {
  githubGet,
  fetchIssuesByLabels,
  fetchLinkedPRs,
  fetchIssue,
  fetchVisibleRepos,
  mapVisibleRepo,
};
