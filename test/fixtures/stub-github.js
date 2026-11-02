// 本地 stub 自测：模拟 GitHub REST API。
// 用 GITHUB_API 指向本 stub，即可离线验证 server 聚合管线。
// 支持：GET /repos/{o}/{r}/issues?state=&labels= （与 server/github.js 实际调用的接口一致）
//       GET /repos/{o}/{r}/issues/{n}/timeline
// 其它路径一律 404（防止误打真实 GitHub）。
'use strict';
const http = require('node:http');

const board = {
  repos: [
    {
      id: 'qe-workbench',
      name: 'QE工作台',
      owner: 'Eris-ZZX',
      repo: 'scq-ai-workbench',
      labels: ['wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked'],
    },
    {
      id: 'pqe-platform',
      name: 'PQE/问题平台',
      owner: 'Eris-ZZX',
      repo: 'PQE-platform',
      labels: ['wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked'],
    },
  ],
  columns: [
    { key: 'backlog', title: '待办', label: 'wf:backlog' },
    { key: 'doing', title: '进行中', label: 'wf:doing' },
    { key: 'review', title: '评审中', label: 'wf:review' },
    { key: 'done', title: '已完成', label: 'wf:done' },
    { key: 'blocked', title: '阻塞', label: 'wf:blocked' },
  ],
};

// 相对今天的天数偏移（stub 数据不写死绝对日期，避免随真实时间过期）。
function daysAgo(n) {
  return new Date(Date.now() - n * 24 * 60 * 60 * 1000).toISOString();
}

function mkIssue(repo, n, wf, opts = {}) {
  return {
    id: n,
    number: n,
    title: `${repo} Issue ${n}（${wf}）`,
    state: opts.state || 'open',
    html_url: `https://github.com/Eris-ZZX/${repo}/issues/${n}`,
    pull_request: undefined,
    user: { login: 'eris-zzx' },
    labels: opts.labels || [{ name: wf }],
    assignees: opts.assignees ? opts.assignees.map((login) => ({ login })) : [],
    body: opts.body || `## 任务\n任务 ${n}\n## 结论\n结论 ${n}`,
    updated_at: opts.updatedAt || daysAgo(6),
    created_at: opts.createdAt || daysAgo(10),
    closed_at: (opts.state === 'closed' ? opts.closedAt || daysAgo(2) : null),
  };
}

const issues = [
  mkIssue('scq-ai-workbench', 101, 'wf:doing', { assignees: ['alice', 'bob'], updatedAt: daysAgo(5) }),
  mkIssue('scq-ai-workbench', 102, 'wf:doing', { updatedAt: daysAgo(7) }),
  mkIssue('scq-ai-workbench', 103, 'wf:backlog'),
  mkIssue('scq-ai-workbench', 104, 'wf:blocked', { assignees: ['carol'] }),
  mkIssue('scq-ai-workbench', 105, 'wf:review', { assignees: ['dave'] }),
  // done 列：open + wf:done
  mkIssue('scq-ai-workbench', 106, 'wf:done', { updatedAt: daysAgo(4) }),
  // done 列：closed + wf:done，仍在 14 天窗口内
  mkIssue('scq-ai-workbench', 107, 'wf:done', { state: 'closed', closedAt: daysAgo(3), updatedAt: daysAgo(3) }),
  // closed + wf:done，但已超出 14 天窗口 → 不应上板
  mkIssue('scq-ai-workbench', 108, 'wf:done', { state: 'closed', closedAt: daysAgo(40), updatedAt: daysAgo(40) }),

  mkIssue('PQE-platform', 201, 'wf:done', { updatedAt: daysAgo(8) }),
  mkIssue('PQE-platform', 202, 'wf:doing', { assignees: ['eve'] }),
  mkIssue('PQE-platform', 203, 'wf:backlog'),
  mkIssue('PQE-platform', 204, 'wf:blocked'),
  mkIssue('PQE-platform', 205, 'wf:review'),
  // closed + wf:done，仍在窗口内
  mkIssue('PQE-platform', 206, 'wf:done', { state: 'closed', closedAt: daysAgo(1), updatedAt: daysAgo(1) }),
  // closed 但未挂 wf:done → 不应被拉取 / 上板
  mkIssue('PQE-platform', 207, 'closed-no-wf', { state: 'closed', labels: [{ name: 'bug' }], closedAt: daysAgo(2) }),
];

// 可切换的故障注入：failClosed=true 时 state=closed 的列表请求返回 500，
// 用于验证「closed 侧失败只降级、open 数据照常上板」。
const fail = { closed: false };

function labelNames(it) {
  return (it.labels || []).map((l) => l.name || l);
}

function filterIssues(u, repo) {
  const state = u.searchParams.get('state') || 'open';
  const labels = u.searchParams.getAll('labels');
  return issues.filter((it) => {
    if (it.html_url.indexOf(`/${repo}/issues/`) === -1) return false;
    if (it.pull_request) return false;
    if (state !== 'all' && it.state !== state) return false;
    if (labels.length && !labels.every((l) => labelNames(it).includes(l))) return false;
    return true;
  });
}

const server = http.createServer((req, res) => {
  const u = new URL(req.url, 'http://localhost');
  res.setHeader('Content-Type', 'application/json; charset=utf-8');

  const send = (obj) => {
    res.writeHead(200);
    res.end(JSON.stringify(obj));
  };

  const list = u.pathname.match(/^\/repos\/([^/]+)\/([^/]+)\/issues$/);
  if (req.method === 'GET' && list) {
    if (fail.closed && (u.searchParams.get('state') || 'open') === 'closed') {
      res.writeHead(500, { 'Content-Type': 'application/json; charset=utf-8' });
      res.end(JSON.stringify({ message: 'stub: closed list failure' }));
      return undefined;
    }
    return send(filterIssues(u, list[2]));
  }

  const tm = req.method === 'GET' && u.pathname.match(/^\/repos\/[^/]+\/[^/]+\/issues\/(\d+)\/timeline$/);
  if (tm) {
    // timeline：给 #101 一个关联 PR 事件
    const n = Number(tm[1]);
    if (n === 101) {
      return send([
        { event: 'cross-referenced', source: { issue: { number: 1001, title: 'PR 1001', state: 'open', html_url: 'https://github.com/Eris-ZZX/scq-ai-workbench/pull/1001', pull_request: {} } } },
      ]);
    }
    return send([]);
  }

  // 其他真实调用：404（防止误打真实 GitHub）
  res.writeHead(404);
  res.end(JSON.stringify({ message: 'stub not found' }));
});

// 端口 0 = 由系统分配空闲端口，返回实际端口供测试指向。
function listen(port = Number(process.env.STUB_PORT) || 0) {
  return new Promise((resolve) => {
    if (server.listening) {
      resolve(server.address().port);
      return;
    }
    server.listen(port, '127.0.0.1', () => {
      const actual = server.address().port;
      console.log(`[stub] http://127.0.0.1:${actual}`);
      resolve(actual);
    });
  });
}

function close() {
  return new Promise((resolve) => {
    if (!server.listening) {
      resolve();
      return;
    }
    server.close(() => resolve());
  });
}

if (require.main === module) listen();

module.exports = { server, listen, close, board, issues, fail };
