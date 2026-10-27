'use strict';
// Issue 正文约定解析（README 已文档化）：
//   ## 任务     —— 任务描述
//   ## 结论     —— 结论节（看板展示，缺则显示空）
//   ## 数据备注 —— 可选数据备注
// 以及从正文提取「关联 PR」编号。

const SECTION_KEYS = {
  '任务': 'task',
  'task': 'task',
  '结论': 'conclusion',
  'conclusion': 'conclusion',
  '数据备注': 'dataNote',
  '备注': 'dataNote',
  'note': 'dataNote',
};

function normalizeHeading(name) {
  return name.trim().replace(/[#*`]/g, '').trim().toLowerCase();
}

// 按 ## 标题切分正文，返回 { task, conclusion, dataNote }（无则 null）。
// 行扫描实现，避免正则跨越标题边界。
function extractSections(body) {
  const text = body || '';
  const out = { task: null, conclusion: null, dataNote: null };
  let current = null; // 当前分节的 key
  const buf = [];
  const HEADING_RE = /^#{1,6}\s+(.+?)\s*$/;

  for (const line of text.split(/\r?\n/)) {
    const m = line.match(HEADING_RE);
    if (m) {
      if (current) out[current] = buf.join('\n').trim() || null;
      const key = SECTION_KEYS[normalizeHeading(m[1])];
      current = key || null; // 不认识的分节标题：结束当前节，不开始新节
      buf.length = 0;
    } else if (current) {
      buf.push(line);
    }
  }
  if (current) out[current] = buf.join('\n').trim() || null;
  return out;
}

// 截断长文本，避免 API 响应过大。
function clamp(text, maxLen = 2000) {
  if (text === null || text === undefined) return null;
  const s = String(text);
  return s.length > maxLen ? `${s.slice(0, maxLen)}…（已截断）` : s;
}

const PR_NUM_RE = /(?:^|[^#\w])#(\d+)\b/g;
const PULL_LINK_RE = /(?:pull|pulls)\/(\d+)/gi;
const KEYWORD_RE = /(?:close[sd]?|fix(?:es|ed)?|resolve[sd]?|关联|相关|pr|PR)(?:\s+#(\d+)|\s*[:：]\s*#(\d+))/g;
const MAX_PR = 8; // 关联 PR 展示上限（服务端收集时不做截断，最后统一限）

// 从正文提取关联 PR 编号（先全量收集去重、数值升序、上限 MAX_PR）。
// 规则：pull/N 链接 / 关键词(closes|fixes|resolves|关联|相关|PR) + #N /
// 含「关联/相关」行内的普通 #N。
function extractLinkedPRNumbers(body) {
  const text = body || '';
  const numbers = new Set();
  const push = (n) => {
    if (n) numbers.add(Number(n));
  };

  let m;
  PULL_LINK_RE.lastIndex = 0;
  while ((m = PULL_LINK_RE.exec(text))) push(m[1]);
  KEYWORD_RE.lastIndex = 0;
  while ((m = KEYWORD_RE.exec(text))) {
    push(m[1] || m[2]);
  }
  const lineRe = /^.*(?:关联|相关).*$/gm;
  let lm;
  while ((lm = lineRe.exec(text))) {
    PR_NUM_RE.lastIndex = 0;
    let pm;
    while ((pm = PR_NUM_RE.exec(lm[0]))) push(pm[1]);
  }
  return [...numbers].sort((a, b) => a - b).slice(0, MAX_PR);
}

module.exports = { extractSections, extractLinkedPRNumbers, clamp };