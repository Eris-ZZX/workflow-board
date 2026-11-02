'use strict';
// repos.yaml 的「合并写回」：只重写 repos: 段的条目，其余内容（文件头注释、顶层
// 标量如 doneClosedDays、columns 块）按原顺序原样保留；已在盘上的仓连注释 / path /
// name 一起保留原文，新增仓按默认 wf labels 生成。
//
// 之所以保留原文而不是整份重新序列化：repos.yaml 是人工维护的配置文件，注释里
// 记着每个仓的来源（GitLab 镜像、本机 path 来历等），重排会把这些信息抹掉。
const fs = require('node:fs');
const path = require('node:path');
const { parseYaml } = require('./yaml');

const DEFAULT_WF_LABELS = ['wf:backlog', 'wf:doing', 'wf:review', 'wf:done', 'wf:blocked'];

const TOP_KEY_RE = /^([A-Za-z_][A-Za-z0-9_]*):(.*)$/;
const ENTRY_RE = /^( {2,4})- /;
const SLUG_RE = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/;
const MAX_NAME_LEN = 60;

function isBlankOrComment(line) {
  const t = line.trim();
  return t === '' || t.startsWith('#');
}

function isTopKey(line) {
  return !/^\s/.test(line) && TOP_KEY_RE.test(line);
}

// 定位顶层 repos: 段的 [start, end) 行区间（end 指向下一个顶层键或文件尾）。
function findReposRange(lines) {
  const start = lines.findIndex((l) => isTopKey(l) && l.match(TOP_KEY_RE)[1] === 'repos');
  if (start === -1) return null;
  let end = lines.length;
  for (let i = start + 1; i < lines.length; i += 1) {
    if (isTopKey(lines[i])) {
      end = i;
      break;
    }
  }
  return { start, end };
}

// 把 repos: 段正文切成条目：每条 = `- ` 首行 + 后续字段行；条目上方的注释归到该
// 条目（写回时一起保留）。第一个条目之前的说明性注释留在 prelude 里。
function splitEntries(bodyLines) {
  const prelude = [];
  const entries = [];
  let current = null;
  let pending = [];

  for (const line of bodyLines) {
    if (ENTRY_RE.test(line)) {
      if (current) {
        // 条目末尾的空行 / 注释属于下一条目（或段尾），先挪出去。
        while (current.raw.length && isBlankOrComment(current.raw[current.raw.length - 1])) {
          pending.unshift(current.raw.pop());
        }
      } else if (entries.length === 0) {
        prelude.push(...pending);
        pending = [];
      }
      current = { leading: pending, raw: [line] };
      pending = [];
      entries.push(current);
      continue;
    }

    if (!current) {
      pending.push(line);
      continue;
    }
    current.raw.push(line);
  }

  const tail = [];
  if (current) {
    while (current.raw.length && isBlankOrComment(current.raw[current.raw.length - 1])) {
      tail.unshift(current.raw.pop());
    }
  } else {
    tail.push(...pending);
  }

  return { prelude, entries, tail };
}

function parseEntry(entry) {
  const doc = parseYaml(`repos:\n${entry.raw.join('\n')}\n`);
  const raw = (doc.repos && doc.repos[0]) || {};
  const owner = raw.owner ? String(raw.owner) : '';
  const repo = raw.repo ? String(raw.repo) : '';
  return {
    owner,
    repo,
    id: raw.id ? String(raw.id) : '',
    key: `${owner}/${repo}`.toLowerCase(),
    leading: entry.leading,
    raw: entry.raw,
  };
}

// 双引号转义（与 server/yaml.js 的 parseScalar 对齐：只处理 \\ 与 \"）。
function yamlScalar(value) {
  const s = String(value == null ? '' : value);
  const plain =
    s.length > 0 &&
    !/^\s|\s$/.test(s) &&
    !/[:#"'[\]{}&*!|>%@`,\t]/.test(s) &&
    !/^[-?]/.test(s);
  return plain ? s : JSON.stringify(s);
}

function slugify(value, fallback = 'repo') {
  const s = String(value || '')
    .toLowerCase()
    .replace(/[^a-z0-9._-]+/g, '-')
    .replace(/-{2,}/g, '-')
    .replace(/^[-.]+|[-.]+$/g, '');
  return s || fallback;
}

function badRequest(message) {
  const err = new Error(message);
  err.status = 400;
  return err;
}

// 校验请求体里的跟踪列表 -> 规范化的 [{ owner, repo, name?, path?, id? }]。
// 去重键 owner/repo（大小写不敏感，先出现者胜）；任何一条不合法整体拒绝。
function normalizeDesiredRepos(input) {
  if (!Array.isArray(input)) throw badRequest('请求体 repos 必须是数组');
  if (input.length === 0) throw badRequest('至少保留一个跟踪仓（不能清空 repos）');

  const desired = [];
  const seen = new Set();

  input.forEach((item, i) => {
    const where = `第 ${i + 1} 项`;
    if (!item || typeof item !== 'object' || Array.isArray(item)) {
      throw badRequest(`${where}不是对象`);
    }

    const owner = typeof item.owner === 'string' ? item.owner.trim() : '';
    const repo = typeof item.repo === 'string' ? item.repo.trim() : '';
    if (!owner || !SLUG_RE.test(owner)) throw badRequest(`${where}的 owner 非法`);
    if (!repo || !SLUG_RE.test(repo)) throw badRequest(`${where}的 repo 非法`);

    const key = `${owner}/${repo}`.toLowerCase();
    if (seen.has(key)) return; // 大小写不敏感的重复项：保留先出现的那条
    seen.add(key);

    const entry = { owner, repo, key };

    if (item.id !== undefined && item.id !== null && String(item.id).trim() !== '') {
      const id = String(item.id).trim();
      if (!SLUG_RE.test(id)) throw badRequest(`${where}的 id 非法`);
      entry.id = id;
    }
    if (item.name !== undefined && item.name !== null && item.name !== '') {
      if (typeof item.name !== 'string') throw badRequest(`${where}的 name 必须是字符串`);
      const name = item.name.trim();
      if (name.length > MAX_NAME_LEN) throw badRequest(`${where}的 name 过长`);
      if (name) entry.name = name;
    }
    if (item.path !== undefined && item.path !== null && item.path !== '') {
      if (typeof item.path !== 'string') throw badRequest(`${where}的 path 必须是字符串`);
      const p = item.path.trim();
      if (p) entry.path = p;
    }

    desired.push(entry);
  });

  if (desired.length === 0) throw badRequest('至少保留一个跟踪仓（去重后为空）');
  return desired;
}

function readReposText(filePath) {
  return fs.readFileSync(filePath, 'utf8');
}

// 解析出当前跟踪列表（与 yaml.js 口径一致），供写回时比对。
function parseTrackedEntries(text) {
  const lines = String(text == null ? '' : text).split(/\r?\n/);
  const range = findReposRange(lines);
  if (!range) return [];
  const { entries } = splitEntries(lines.slice(range.start + 1, range.end));
  return entries.map(parseEntry);
}

function buildEntryLines(repo) {
  const lines = [`  # ${repo.owner}/${repo.repo}（托盘「配置跟踪仓」添加）`];
  lines.push(`  - id: ${yamlScalar(repo.id)}`);
  lines.push(`    name: ${yamlScalar(repo.name)}`);
  lines.push(`    owner: ${yamlScalar(repo.owner)}`);
  lines.push(`    repo: ${yamlScalar(repo.repo)}`);
  if (repo.path) lines.push(`    path: ${yamlScalar(repo.path)}`);
  lines.push('    labels:');
  for (const label of DEFAULT_WF_LABELS) lines.push(`      - ${label}`);
  return lines;
}

function renderEntry(entry, isFirst) {
  const lines = [];
  if (!isFirst) lines.push('');
  const leading = entry.leading.filter((l) => l.trim() !== '');
  lines.push(...leading, ...entry.raw);
  return lines;
}

// 合并写回：desired（请求体规范化结果）覆盖跟踪列表，其余文件内容按原顺序保留。
// 返回 { text, added[], removed[] }，不落盘（便于纯文本单测）。
function mergeReposYaml(text, desired) {
  const lines = String(text == null ? '' : text).split(/\r?\n/);
  const range = findReposRange(lines);
  const existing = range ? parseTrackedEntries(text) : [];

  const desiredByKey = new Map(desired.map((r) => [r.key, r]));
  const kept = existing.filter((e) => desiredByKey.has(e.key));
  const keptKeys = new Set(kept.map((e) => e.key));
  const removed = existing.filter((e) => !desiredByKey.has(e.key)).map((e) => `${e.owner}/${e.repo}`);

  const usedIds = new Set(kept.map((e) => e.id).filter(Boolean));
  const added = [];
  for (const want of desired) {
    if (keptKeys.has(want.key)) continue;
    let id = want.id || slugify(want.repo);
    if (usedIds.has(id)) {
      let n = 2;
      while (usedIds.has(`${id}-${n}`)) n += 1;
      id = `${id}-${n}`;
    }
    usedIds.add(id);
    const name = want.name || want.repo;
    added.push({
      id,
      name,
      owner: want.owner,
      repo: want.repo,
      path: want.path || null,
      leading: [],
      raw: buildEntryLines({ id, name, owner: want.owner, repo: want.repo, path: want.path || null }),
    });
  }

  // 段内：说明性注释（prelude）原样保留，其后是保留的旧条目 + 新增条目。
  const bodyLines = range ? lines.slice(range.start + 1, range.end) : [];
  const { prelude, tail } = splitEntries(bodyLines);

  const block = ['repos:'];
  const preludeLines = prelude.filter((l) => l.trim() !== '');
  if (preludeLines.length) block.push(...preludeLines, '');
  const allEntries = [...kept, ...added];
  allEntries.forEach((entry, i) => block.push(...renderEntry(entry, i === 0)));

  // 段尾原本的空行 / 注释保留在段后，再原样接回后续顶层段。
  const after = range ? lines.slice(range.end) : [];
  const out = range
    ? [...lines.slice(0, range.start), ...block, ...tail, ...after]
    : insertReposBlock(lines, block);

  const normalized = separateTopLevelKeys(out).join('\n').replace(/\n{3,}/g, '\n\n');
  return {
    text: normalized.endsWith('\n') ? normalized : `${normalized}\n`,
    added: added.map((a) => `${a.owner}/${a.repo}`),
    removed,
  };
}

// 顶层键前补一个空行（保留原有注释块，只是不让 `- wf:blocked` 紧贴 `columns:`）。
function separateTopLevelKeys(lines) {
  const out = [];
  for (const line of lines) {
    if (isTopKey(line)) {
      // 顶层键的说明注释（顶格 `#`）跟它是一体的，空行要补在注释块之前。
      let i = out.length;
      while (i > 0 && /^#/.test(out[i - 1])) i -= 1;
      if (i > 0 && out[i - 1].trim() !== '') out.splice(i, 0, '');
    }
    out.push(line);
  }
  while (out.length && out[out.length - 1].trim() === '') out.pop();
  return out;
}

// 原文件没有 repos: 段（罕见）：插到 columns: 前，否则追加到末尾。
function insertReposBlock(lines, block) {
  const idx = lines.findIndex((l) => isTopKey(l) && l.match(TOP_KEY_RE)[1] === 'columns');
  if (idx === -1) {
    const head = lines.slice();
    while (head.length && head[head.length - 1].trim() === '') head.pop();
    return [...head, '', ...block, ''];
  }
  return [...lines.slice(0, idx), ...block, '', ...lines.slice(idx)];
}

function writeReposYaml(filePath, text) {
  const dir = path.dirname(filePath);
  const tmp = path.join(dir, `.${path.basename(filePath)}.${process.pid}.${Date.now()}.tmp`);
  fs.writeFileSync(tmp, text, 'utf8');
  try {
    fs.renameSync(tmp, filePath);
  } catch (err) {
    try {
      fs.unlinkSync(tmp);
    } catch {
      // 临时文件清理失败不影响主流程。
    }
    throw err;
  }
}

// 落盘 + 校验：先用现成的 parseYaml 确认写出的文本能读回且仓清单与请求一致，
// 不一致就抛错（调用方回滚），绝不把服务留在「配置读不出来」的状态。
function saveReposYaml(filePath, desired) {
  const original = readReposText(filePath);
  const merged = mergeReposYaml(original, desired);

  const check = parseYaml(merged.text);
  const wantKeys = desired.map((r) => r.key).sort();
  const gotKeys = (Array.isArray(check.repos) ? check.repos : [])
    .map((r) => `${r.owner || ''}/${r.repo || ''}`.toLowerCase())
    .sort();
  if (wantKeys.length !== gotKeys.length || wantKeys.some((k, i) => k !== gotKeys[i])) {
    throw new Error('写回 repos.yaml 后校验失败（条目与请求不一致）');
  }

  writeReposYaml(filePath, merged.text);
  return { text: merged.text, added: merged.added, removed: merged.removed, original };
}

module.exports = {
  DEFAULT_WF_LABELS,
  normalizeDesiredRepos,
  mergeReposYaml,
  parseTrackedEntries,
  readReposText,
  saveReposYaml,
  writeReposYaml,
  findReposRange,
  splitEntries,
  slugify,
  yamlScalar,
};
