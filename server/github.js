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

// token 与 config.js 同源（GITHUB_TOKEN 优先，其次 GH_TOKEN），仅服务端使用。
function readToken() {
  const { readToken: read } = require('./config');
  return read();
}

function userAgent() {
  return `workflow-board/1.0 (${process.platform}; node ${process.version})`;
}

function tokenAuth() {
  const token = readToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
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
      headers: {
        'User-Agent': userAgent(),
        Accept: 'application/vnd.github+json',
        'X-GitHub-Api-Version': '2022-11-28',
        ...tokenAuth(),
      },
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

// 把 GitHub 仓库对象裁剪成前端需要的字段（不含任何鉴权信息）。
function toRepoSummary(r) {
  if (!r || !r.full_name) return null;
  const [owner, ...rest] = String(r.full_name).split('/');
  const name = r.name || rest.join('/');
  if (!owner || !name) return null;
  return {
    owner,
    repo: name,
    fullName: `${owner}/${name}`,
    description: r.description ? String(r.description) : '',
    private: Boolean(r.private),
    fork: Boolean(r.fork),
    archived: Boolean(r.archived),
    htmlUrl: r.html_url || `https://github.com/${owner}/${name}`,
    defaultBranch: r.default_branch || null,
    pushedAt: r.pushed_at || null,
    updatedAt: r.updated_at || null,
  };
}

// 列出当前 token 可见的仓库（无 token 时退回指定 owner 的公开仓）。
// 该接口只读、不做写操作；token 仅用于请求头，不进入返回值。
// opts: { owner?, maxPages?, timeoutMs? }
async function listVisibleRepos(opts = {}) {
  const token = readToken();
  const owner = opts.owner ? String(opts.owner).trim() : '';
  let url;
  if (token) {
    // affiliation 覆盖「自己的 / 协作的 / 组织成员可见的」三类，避免漏掉常用仓。
    url = `${githubApiBase()}/user/repos?affiliation=owner,collaborator,organization_member`
      + '&sort=pushed&direction=desc';
  } else if (owner) {
    url = `${githubApiBase()}/users/${encodeURIComponent(owner)}/repos?type=owner&sort=pushed&direction=desc`;
  } else {
    const err = new Error('未设置 token 且无可用的默认 owner，无法列出仓库');
    err.status = 400;
    throw err;
  }

  const raw = await githubGet(url, {
    maxPages: opts.maxPages || 3,
    pageSize: 100,
    timeoutMs: opts.timeoutMs,
  });
  return raw.map(toRepoSummary).filter(Boolean);
}

module.exports = {
  githubGet,
  fetchIssuesByLabels,
  fetchLinkedPRs,
  fetchIssue,
  listVisibleRepos,
  toRepoSummary,
};
