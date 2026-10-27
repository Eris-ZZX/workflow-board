'use strict';
// 极简 YAML 子集解析器 —— 仅支持本仓库 repos.yaml 使用的块结构：
//   顶层块  key:
//   块内条目   - key: value
//   条目字段     key: value
//   条目列表     key:  （后续缩进更深的 - value）
//   纯标量列表:  - value
// 不支持：嵌套 map、多行折行、锚点/别名、流内联集合、块标量 | >。
// 双引号字符串只处理 \\ 与 \" 转义，其余原样保留（兼容 Windows 路径）。

function leadingSpaces(line) {
  let i = 0;
  while (i < line.length && line[i] === ' ') i += 1;
  return i;
}

// 去掉行尾注释（# 前有空白），但不误伤引号内、值内无空白的 #。
function stripComment(line) {
  let inDouble = false;
  let inSingle = false;
  for (let i = 0; i < line.length; i += 1) {
    const ch = line[i];
    if (inDouble) {
      if (ch === '\\') { i += 1; continue; }
      if (ch === '"') inDouble = false;
      continue;
    }
    if (inSingle) {
      if (ch === "'") inSingle = false;
      continue;
    }
    if (ch === '"') { inDouble = true; continue; }
    if (ch === "'") { inSingle = true; continue; }
    if (ch === '#' && i > 0 && line[i - 1] === ' ') return line.slice(0, i);
  }
  return line;
}

function parseScalar(raw) {
  let s = raw.trim();
  if (s.length >= 2) {
    if (s[0] === '"' && s[s.length - 1] === '"') {
      s = s.slice(1, -1).replace(/\\"/g, '"').replace(/\\\\/g, '\\');
      return s;
    }
    if (s[0] === "'" && s[s.length - 1] === "'") {
      return s.slice(1, -1).replace(/''/g, "'");
    }
  }
  return s;
}

const KEY_RE = /^([A-Za-z_][A-Za-z0-9_]*):(.*)$/;

function parseYaml(text) {
  const root = {};
  let block = null; // 当前顶层块名
  let item = null; // 当前条目对象
  let listField = null; // 条目内当前列表字段名

  for (const raw of String(text).split(/\r?\n/)) {
    const line = stripComment(raw);
    if (!line.trim()) continue;
    const indent = leadingSpaces(line);
    const content = line.trim();

    if (indent === 0) {
      const m = content.match(/^([A-Za-z_][A-Za-z0-9_]*):\s*$/);
      if (m) {
        block = m[1];
        if (!Array.isArray(root[block])) root[block] = [];
        item = null;
        listField = null;
      } else {
        const kv = content.match(KEY_RE);
        if (kv) root[kv[1].trim()] = parseScalar(kv[2]);
        item = null;
        listField = null;
      }
      continue;
    }

    // 块内条目：  - key: value  或纯标量列表项  - value
    if (indent === 2 && content.startsWith('- ')) {
      if (block && Array.isArray(root[block])) {
        const rest = content.slice(2);
        item = {};
        root[block].push(item);
        const kv = rest.match(KEY_RE);
        if (kv) {
          const v = parseScalar(kv[2]);
          if (v === '') {
            listField = kv[1].trim();
            item[listField] = [];
          } else {
            item[kv[1].trim()] = v;
            listField = null;
          }
        } else {
          listField = null;
          item._scalar = parseScalar(rest);
        }
      }
      continue;
    }

    // 更高缩进的列表项（条目内列表，如 labels 下的 - wf:backlog）
    if (content.startsWith('- ')) {
      if (item && listField && Array.isArray(item[listField])) {
        item[listField].push(parseScalar(content.slice(2)));
      }
      continue;
    }

    // 条目字段：    key: value  或   key:（后接列表项）
    const kv = content.match(KEY_RE);
    if (kv) {
      const keyName = kv[1].trim();
      const v = parseScalar(kv[2]);
      if (item && indent >= 4) {
        if (v === '') {
          listField = keyName;
          item[keyName] = [];
        } else {
          item[keyName] = v;
          listField = null;
        }
      } else if (!item) {
        root[keyName] = v;
      }
      continue;
    }

    // 兜底：忽略无法识别的行
  }

  return root;
}

module.exports = { parseYaml, parseScalar };