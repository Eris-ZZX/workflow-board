'use strict';
const fs = require('node:fs');
const path = require('node:path');
const { parseYaml } = require('./yaml');

// repos.yaml 位置：默认仓库根，可用环境变量 REPOS_YAML 覆盖（测试用）。
function resolveConfigPath() {
  return process.env.REPOS_YAML || path.join(__dirname, '..', 'repos.yaml');
}

function norm(v) {
  return v === null || v === undefined ? '' : String(v);
}

// 读取并规范化 repos.yaml -> { repos: RepoCfg[], columns: ColumnCfg[] }
function loadConfig(filePath = resolveConfigPath()) {
  const raw = fs.readFileSync(filePath, 'utf8');
  const doc = parseYaml(raw);

  const columns = Array.isArray(doc.columns)
    ? doc.columns.map((c) => ({
        key: norm(c.key),
        title: norm(c.title) || norm(c.key),
        label: norm(c.label),
      }))
    : [];

  const repos = Array.isArray(doc.repos)
    ? doc.repos.map((r) => ({
        id: norm(r.id),
        name: norm(r.name) || norm(r.id),
        owner: norm(r.owner),
        repo: norm(r.repo),
        path: r.path ? norm(r.path) : null,
        labels: Array.isArray(r.labels) ? r.labels.map(norm) : [],
      }))
    : [];

  return { repos, columns };
}

// GitHub token 仅服务端读取：环境变量 GITHUB_TOKEN 或 GH_TOKEN。
// 绝不进入前端 / 浏览器 / 公开静态资源。
function readToken() {
  return process.env.GITHUB_TOKEN || process.env.GH_TOKEN || '';
}

module.exports = { loadConfig, readToken, resolveConfigPath };