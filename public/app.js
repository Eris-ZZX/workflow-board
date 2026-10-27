'use strict';
// 中文只读看板前端：从 /api/board 拉取聚合数据，五列分列渲染。
// 安全边界：token 只存在于服务端环境变量；前端只请求同源 /api/board，
// 不会把任何凭据放进浏览器或公开静态资源。
(function () {
  const boardEl = document.getElementById('board');
  const statusEl = document.getElementById('status');
  const refreshBtn = document.getElementById('refresh');

  const POLL_MS = 5000; // 短轮询周期
  const COLUMN_KEYS = ['backlog', 'doing', 'review', 'done', 'blocked'];
  let timer = null;
  let lastGoodAt = null;

  function esc(s) {
    return String(s == null ? '' : s)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function fmtTime(iso) {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    const p = (n) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
  }

  function renderError(msg) {
    boardEl.innerHTML = `<div class="error-box"><strong>加载失败</strong><br>${esc(msg)}</div>`;
  }

  function cardHtml(c) {
    const meta = [];
    if (c.wf) meta.push(`<span class="badge wf">${esc(c.wf)}</span>`);
    meta.push(`<span class="badge repo">${esc(c.repoName || c.repo)}</span>`);
    (c.assignees || []).forEach((a) => meta.push(`<span class="badge assignee">@${esc(a)}</span>`));
    (c.linkedPRs || []).forEach((n) => {
      // 不做嵌套 <a>（整卡已链到 Issue）；展示编号即可
      meta.push(`<span class="badge pr" title="关联 PR #${esc(n)}">PR#${esc(n)}</span>`);
    });

    let body = '';
    if (c.conclusion) {
      body += `<div class="card-section"><span class="section-label">结论</span><div class="card-conclusion">${esc(c.conclusion)}</div></div>`;
    } else {
      body += `<div class="card-section"><span class="section-label">结论</span><div class="card-empty">（暂无结论）</div></div>`;
    }
    if (c.dataNote) {
      body += `<div class="card-section"><span class="section-label">数据备注</span><div class="card-note">${esc(c.dataNote)}</div></div>`;
    }
    if (c.task) {
      body += `<details class="card-section"><summary>任务</summary><div class="card-conclusion">${esc(c.task)}</div></details>`;
    }

    body += `<div class="meta-line">#${c.number} · 更新 ${fmtTime(c.updatedAt)}</div>`;
    return `
      <a class="card" data-key="${esc(c.wf || '')}" href="${esc(c.url)}" target="_blank" rel="noopener noreferrer"
         title="在 GitHub 打开 #${esc(c.number)}">
        <p class="card-title">#${c.number} ${esc(c.title)}</p>
        <div class="card-meta">${meta.join('')}</div>
        ${body}
      </a>`;
  }

  function render(board) {
    boardEl.innerHTML = '';
    COLUMN_KEYS.forEach((key) => {
      const col = (board.columns || []).find((c) => c.key === key) || { key, title: key, rows: [] };
      const rows = col.rows || [];
      const colEl = document.createElement('section');
      colEl.className = 'column';
      colEl.dataset.key = col.key;
      const head = document.createElement('div');
      head.className = 'column-head';
      head.innerHTML = `<span>${esc(col.title)}</span><span class="count">${rows.length}</span>`;
      const bodyEl = document.createElement('div');
      bodyEl.className = 'column-body';
      if (rows.length === 0) {
        bodyEl.innerHTML = '<div class="empty-col">暂无条目</div>';
      } else {
        rows.forEach((c) => {
          const wrap = document.createElement('div');
          wrap.innerHTML = cardHtml(c);
          bodyEl.appendChild(wrap.firstElementChild);
        });
      }
      colEl.appendChild(head);
      colEl.appendChild(bodyEl);
      boardEl.appendChild(colEl);
    });
    lastGoodAt = new Date();
    statusEl.textContent = `更新于 ${fmtTime(board.fetchedAt || lastGoodAt.toISOString())}`;
    statusEl.classList.remove('error');
  }

  async function load() {
    refreshBtn.disabled = true;
    statusEl.textContent = '刷新中…';
    try {
      const res = await fetch('/api/board', { cache: 'no-store' });
      const data = await res.json().catch(() => ({}));
      if (!res.ok || !data.ok) {
        throw new Error(data.error || `HTTP ${res.status}`);
      }
      render(data);
    } catch (err) {
      if (lastGoodAt) {
        statusEl.textContent = `刷新失败（${err.message}）· 显示上次数据`;
        statusEl.classList.add('error');
      } else {
        statusEl.textContent = '加载失败';
        statusEl.classList.add('error');
        renderError(err.message);
      }
    } finally {
      refreshBtn.disabled = false;
    }
  }

  function startPolling() {
    load();
    timer = setInterval(load, POLL_MS);
  }
  refreshBtn.addEventListener('click', () => {
    load();
    // 点击刷新即重置周期，避免连续刷新叠加
    if (timer) { clearInterval(timer); }
    timer = setInterval(load, POLL_MS);
  });

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', startPolling);
  } else {
    startPolling();
  }
})();
