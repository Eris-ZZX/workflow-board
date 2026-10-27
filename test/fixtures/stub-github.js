// 本地 stub 自测：模拟 GitHub REST API。
// 用 GITHUB_API 指向本 stub，即可离线验证 server 聚合管线。
// 支持：GET /search/issues /repos/{o}/{r}/issues/{n}/timeline
// 超时其他真实调用（search 未实现时 404）。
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

function mkIssue(repo, n, wf, opts = {}) {
  return {
    id: n,
    number: n,
    title: `${repo} Issue ${n}（${wf}）`,
    state: 'open',
    html_url: `https://github.com/Eris-ZZX/${repo}/issues/${n}`,
    pull_request: undefined,
    user: { login: 'eris-zzx' },
    labels: [{ name: wf }],
    assignees: opts.assignees ? opts.assignees.map((login) => ({ login })) : [],
    body: opts.body || `## 任务\n任务 ${n}\n## 结论\n结论 ${n}`,
    updated_at: opts.updatedAt || '2026-10-27T10:00:00Z',
    created_at: '2026-10-26T10:00:00Z',
  };
}

const issues = [
  mkIssue('scq-ai-workbench', 101, 'wf:doing', { assignees: ['alice', 'bob'], updatedAt: '2026-10-27T11:00:00Z' }),
  mkIssue('scq-ai-workbench', 102, 'wf:doing', { updatedAt: '2026-10-27T09:00:00Z' }),
  mkIssue('scq-ai-workbench', 103, 'wf:backlog'),
  mkIssue('scq-ai-workbench', 104, 'wf:blocked', { assignees: ['carol'] }),
  mkIssue('scq-ai-workbench', 105, 'wf:review', { assignees: ['dave'] }),
  mkIssue('PQE-platform', 201, 'wf:done', { updatedAt: '2026-10-27T08:00:00Z' }),
  mkIssue('PQE-platform', 202, 'wf:doing', { assignees: ['eve'] }),
  mkIssue('PQE-platform', 203, 'wf:backlog'),
  mkIssue('PQE-platform', 204, 'wf:blocked'),
  mkIssue('PQE-platform', 205, 'wf:review'),
];

const server = http.createServer((req, res) => {
  const u = new URL(req.url, 'http://localhost');
  res.setHeader('Content-Type', 'application/json; charset=utf-8');

  const send = (obj) => {
    res.writeHead(200);
    res.end(JSON.stringify(obj));
  };

  const m = req.method === 'GET' && u.pathname.match(/^\/search\/issues\?/);
  if (m) {
    // 返回全部 issues（含关联 PR 的 body 变体）
    return send({ total_count: issues.length, incomplete_results: false, items: issues });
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

const PORT = Number(process.env.STUB_PORT) || 3999;
server.listen(PORT, () => console.log(`[stub] http://localhost:${PORT}`));

module.exports = { server, board, issues };