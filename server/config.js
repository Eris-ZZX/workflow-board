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

// 「已完成」列额外保留 closed issue 的默认时间窗口（天）。
const DEFAULT_DONE_CLOSED_DAYS = 14;

// 仅接受正整数（含纯数字字符串）；其它一律视为非法。
function parseDoneClosedDays(value) {
  if (value === null || value === undefined) return null;
  const text = String(value).trim();
  if (!/^\d+$/.test(text)) return null;
  const n = Number(text);
  return Number.isSafeInteger(n) && n > 0 ? n : null;
}

// 窗口天数优先级：环境变量 DONE_CLOSED_DAYS > repos.yaml 顶层 doneClosedDays > 14。
function resolveDoneClosedDays(yamlValue, envValue = process.env.DONE_CLOSED_DAYS) {
  return parseDoneClosedDays(envValue) ?? parseDoneClosedDays(yamlValue) ?? DEFAULT_DONE_CLOSED_DAYS;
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

  return { repos, columns, doneClosedDays: resolveDoneClosedDays(doc.doneClosedDays) };
}

// GitHub token 仅服务端读取：环境变量 GITHUB_TOKEN 或 GH_TOKEN。
// 绝不进入前端 / 浏览器 / 公开静态资源。
function readToken() {
  return process.env.GITHUB_TOKEN || process.env.GH_TOKEN || '';
}

// Cursor 网页会话（WorkosCursorSessionToken 的 cookie 原值）。
// 只给服务端代理 Dashboard Spending 用，绝不下发到桌面壳或任何响应体。
function readCursorSessionToken() {
  return String(process.env.CURSOR_SESSION_TOKEN || '').trim();
}

module.exports = {
  loadConfig,
  readToken,
  readCursorSessionToken,
  resolveConfigPath,
  resolveDoneClosedDays,
  parseDoneClosedDays,
  DEFAULT_DONE_CLOSED_DAYS,
};
