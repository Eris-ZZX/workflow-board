'use strict';
// 跟踪仓列表的纯数据层：校验 PUT 体、按 owner/repo 合并进 repos.yaml、标记 tracked。
// 已有仓的原文块原样保留（注释、path、中文名、labels 都不改）；
// 新仓才按默认 wf labels 生成，path 可空。不读、不扫本机路径。
const { parseYaml } = require('./yaml');

const DEFAULT_WF_LABELS = Object.freeze([
  'wf:backlog',
  'wf:doing',
  'wf:review',
  'wf:done',
  'wf:blocked',
]);

// 列表默认把这个 owner 排在前面（大小写不敏感）。搜索结果同样处理。
const PREFERRED_OWNER = 'Eris-ZZX';

const MAX_REPOS = 200;
const NAME_RE = /^[A-Za-z0-9_.-]{1,100}$/;

function repoKey(owner, repo) {
  return `${String(owner || '').trim().toLowerCase()}/${String(repo || '').trim().toLowerCase()}`;
}

function isGitHubName(value) {
  return NAME_RE.test(value) && /[A-Za-z0-9]/.test(value);
}

function fail(status, message) {
  const err = new Error(message);
  err.status = status;
  return err;
}

// 合法 id：写进 yaml 时不做引号。不合格则忽略，改由仓库名生成。
function isSafeId(value) {
  return /^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$/.test(value);
}

function parseTrackedBody(body) {
  if (!body || typeof body !== 'object' || Array.isArray(body)) {
    return { error: '请求体必须是 JSON 对象，形如 { "repos": [ { "owner", "repo" } ] }' };
  }
  if (!Array.isArray(body.repos)) {
    return { error: 'repos 必须是数组' };
  }
  if (body.repos.length === 0) {
    return { error: '跟踪列表不能为空' };
  }
  if (body.repos.length > MAX_REPOS) {
    return { error: `跟踪列表过长（最多 ${MAX_REPOS} 个）` };
  }

  const repos = [];
  const seen = new Set();
  for (let i = 0; i < body.repos.length; i += 1) {
    const item = body.repos[i];
    if (!item || typeof item !== 'object' || Array.isArray(item)) {
      return { error: `repos[${i}] 必须是对象` };
    }
    const owner = String(item.owner == null ? '' : item.owner).trim();
    const repo = String(item.repo == null ? '' : item.repo).trim();
    if (!isGitHubName(owner) || !isGitHubName(repo)) {
      return { error: `repos[${i}] 的 owner/repo 非法（${owner || '∅'}/${repo || '∅'}）` };
    }
    const key = repoKey(owner, repo);
    if (seen.has(key)) continue;
    seen.add(key);

    const name = item.name == null ? '' : String(item.name).trim();
    const id = item.id == null ? '' : String(item.id).trim();
    if (/[\r\n\u0000]/.test(name) || name.length > 120) {
      return { error: `repos[${i}] 的 name 非法` };
    }
    if (id && (/[\r\n\u0000]/.test(id) || id.length > 64)) {
      return { error: `repos[${i}] 的 id 非法` };
    }
    let path = null;
    if (item.path != null && String(item.path).trim() !== '') {
      path = String(item.path);
      if (/[\r\n\u0000]/.test(path) || path.length > 1024) {
        return { error: `repos[${i}] 的 path 非法` };
      }
    }
    repos.push({
      owner,
      repo,
      name,
      id: isSafeId(id) ? id : '',
      path,
    });
  }
  if (repos.length === 0) return { error: '跟踪列表不能为空' };
  return { repos };
}

function parsePage(raw) {
  if (raw == null || String(raw).trim() === '') return { page: 1 };
  const text = String(raw).trim();
  if (!/^\d+$/.test(text)) return { error: 'page 必须是正整数' };
  const page = Number(text);
  if (!Number.isSafeInteger(page) || page < 1 || page > 100) {
    return { error: 'page 超出范围（1–100）' };
  }
  return { page };
}

function parseQuery(raw) {
  if (raw == null) return { q: '' };
  const q = String(raw).trim();
  if (q.length > 200) return { error: '搜索词过长（最多 200 字）' };
  if (/[\u0000-\u001F]/.test(q)) return { error: '搜索词含有非法控制字符' };
  return { q };
}

function preferOwnerFirst(repos, owner = PREFERRED_OWNER) {
  const want = String(owner || '').toLowerCase();
  const preferred = [];
  const rest = [];
  for (const repo of repos || []) {
    if (String(repo.owner || '').toLowerCase() === want) preferred.push(repo);
    else rest.push(repo);
  }
  return preferred.concat(rest);
}

function applyTracked(repos, trackedRepos) {
  const keys = new Set((trackedRepos || []).map((r) => repoKey(r.owner, r.repo)));
  return preferOwnerFirst(repos).map((repo) => ({
    owner: repo.owner,
    repo: repo.repo,
    fullName: repo.fullName,
    description: repo.description || '',
    private: Boolean(repo.private),
    htmlUrl: repo.htmlUrl || '',
    tracked: keys.has(repoKey(repo.owner, repo.repo)),
  }));
}

function indentOf(line) {
  let n = 0;
  while (n < line.length && (line[n] === ' ' || line[n] === '\t')) n += 1;
  return n;
}

function quoteString(value) {
  return `"${String(value).replace(/\\/g, '\\\\').replace(/"/g, '\\"')}"`;
}

function slugId(repo, used) {
  let base = String(repo || '').toLowerCase().replace(/[^a-z0-9._-]+/g, '-').replace(/^-+|-+$/g, '');
  if (!base || !/[a-z0-9]/.test(base)) base = 'repo';
  base = base.slice(0, 48);
  let id = base;
  let n = 2;
  while (used.has(id)) {
    id = `${base}-${n}`;
    n += 1;
  }
  used.add(id);
  return id;
}

function renderRepoLines(repo) {
  const lines = [
    `  - id: ${repo.id}`,
    `    name: ${quoteString(repo.name)}`,
    `    owner: ${repo.owner}`,
    `    repo: ${repo.repo}`,
  ];
  if (repo.path) lines.push(`    path: ${quoteString(repo.path)}`);
  lines.push('    labels:');
  for (const label of repo.labels) lines.push(`      - ${label}`);
  return lines;
}

function identifyBlock(blockLines) {
  const doc = parseYaml(`repos:\n${blockLines.join('\n')}\n`);
  const repo = Array.isArray(doc.repos) ? doc.repos[0] : null;
  if (!repo || !repo.owner || !repo.repo) return null;
  if (!isGitHubName(String(repo.owner)) || !isGitHubName(String(repo.repo))) return null;
  return {
    id: repo.id ? String(repo.id) : '',
    name: repo.name ? String(repo.name) : '',
    owner: String(repo.owner),
    repo: String(repo.repo),
    path: repo.path ? String(repo.path) : '',
    labels: Array.isArray(repo.labels) ? repo.labels.map((x) => String(x)) : [],
  };
}

// 把原文拆成「repos: 之前 / 各仓原文块 / repos 段之后」。
// repos 段之后从「下一节的顶层键或其引导注释」开始，因此列定义和段前注释会留在尾部。
function splitReposDocument(raw) {
  const eol = raw.includes('\r\n') ? '\r\n' : '\n';
  const lines = String(raw).split(/\r?\n/);
  const reposIdx = lines.findIndex((line) => /^repos:\s*$/.test(line));
  if (reposIdx < 0) throw fail(500, 'repos.yaml 缺少顶层 repos: 段，已拒绝写入');

  const headLines = lines.slice(0, reposIdx);
  const preface = [];
  const blocks = [];
  let current = null;
  let i = reposIdx + 1;

  const nextMeaningful = (from) => {
    for (let j = from; j < lines.length; j += 1) {
      if (lines[j].trim()) return j;
    }
    return -1;
  };

  while (i < lines.length) {
    const line = lines[i];
    const trimmed = line.trim();
    if (!trimmed) {
      if (current) current.lines.push(line);
      else preface.push(line);
      i += 1;
      continue;
    }
    const indent = indentOf(line);
    if (indent === 0) {
      if (trimmed.startsWith('#')) {
        const n = nextMeaningful(i + 1);
        if (n >= 0 && indentOf(lines[n]) > 0) {
          if (current) current.lines.push(line);
          else preface.push(line);
          i += 1;
          continue;
        }
      }
      break;
    }
    if (trimmed.startsWith('- ') && indent <= 2) {
      if (current) blocks.push(current);
      current = { lines: [line] };
      i += 1;
      continue;
    }
    if (current) current.lines.push(line);
    else preface.push(line);
    i += 1;
  }
  if (current) blocks.push(current);
  return { eol, headLines, preface, blocks, tailLines: lines.slice(i) };
}

function buildNewRepo(item, usedIds) {
  const id = item.id && !usedIds.has(item.id.toLowerCase())
    ? item.id
    : slugId(item.repo, usedIds);
  if (item.id && id === item.id) usedIds.add(item.id.toLowerCase());
  return {
    id,
    name: item.name || item.repo,
    owner: item.owner,
    repo: item.repo,
    path: item.path || '',
    labels: DEFAULT_WF_LABELS.slice(),
  };
}

// 合并写回。incoming 已去重。返回完整 yaml 文本。
function mergeReposYaml(raw, incoming) {
  const parts = splitReposDocument(raw);
  const desiredKeys = new Set(incoming.map((r) => repoKey(r.owner, r.repo)));
  const kept = [];
  const seen = new Set();

  for (const block of parts.blocks) {
    const meta = identifyBlock(block.lines);
    block.meta = meta;
    if (!meta) {
      kept.push(block);
      continue;
    }
    const key = repoKey(meta.owner, meta.repo);
    if (seen.has(key)) continue;
    seen.add(key);
    if (desiredKeys.has(key)) kept.push(block);
  }

  const usedIds = new Set();
  for (const block of kept) {
    if (block.meta && block.meta.id) usedIds.add(String(block.meta.id).toLowerCase());
  }

  const fresh = [];
  for (const item of incoming) {
    const key = repoKey(item.owner, item.repo);
    if (seen.has(key)) continue;
    seen.add(key);
    fresh.push(buildNewRepo(item, usedIds));
  }

  const out = [...parts.headLines, 'repos:', ...parts.preface];
  for (const block of kept) out.push(...block.lines);
  if (fresh.length) {
    if (out.length && out[out.length - 1].trim()) out.push('');
    for (const repo of fresh) out.push(...renderRepoLines(repo));
    const tailHead = parts.tailLines.find((line) => line.trim());
    if (tailHead) out.push('');
  }
  out.push(...parts.tailLines);

  return out.join(parts.eol);
}

function toPublicRepo(repo) {
  return {
    id: repo.id,
    name: repo.name,
    owner: repo.owner,
    repo: repo.repo,
    fullName: `${repo.owner}/${repo.repo}`,
    path: repo.path || null,
    labels: Array.isArray(repo.labels) ? repo.labels.slice() : [],
  };
}

module.exports = {
  DEFAULT_WF_LABELS,
  PREFERRED_OWNER,
  repoKey,
  parseTrackedBody,
  parsePage,
  parseQuery,
  preferOwnerFirst,
  applyTracked,
  mergeReposYaml,
  toPublicRepo,
  quoteString,
};
