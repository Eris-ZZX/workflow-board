'use strict';
// 聚合采集：按配置逐仓拉 open issues（全部 wf:* 列）+ 近期 closed 的 wf:done，
// 归一化、按窗口过滤、去重合并。纯数据层，不涉及 HTTP 服务，便于单测。
const { fetchIssuesByLabels, fetchLinkedPRs } = require('./github');
const { normalizeIssue, selectDoneClosed, mergeIssues, DONE_LABEL } = require('./board');

// timeline 补充关联 PR：失败（限流/权限）时静默降级，正文提取的 PR 仍在。
async function enrichWithTimeline(repo, rawIssue, issue, opts = {}) {
  try {
    const prs = await fetchLinkedPRs(repo.owner, repo.repo, rawIssue.number, { maxPages: 1, ...opts });
    const nums = prs.map((p) => p.number);
    issue.linkedPRs = [...new Set([...(issue.linkedPRs || []), ...nums])];
  } catch {
    // 见上：保持正文提取结果即可。
  }
}

// 采集单仓：open（所有列 label）+ closed 的 wf:done（窗口内）。
// closed 拉取失败只降级该块，不影响 open 数据上板。
async function collectRepoIssues(repo, config, opts = {}) {
  const enrich = Boolean(opts.enrichLinkedPRs);
  const labels = (config.columns || []).map((c) => c.label).filter(Boolean);

  const rawOpen = await fetchIssuesByLabels(repo.owner, repo.repo, labels, { maxPages: 2 });
  const openIssues = [];
  for (const it of rawOpen) {
    const issue = normalizeIssue(repo, it);
    if (enrich) await enrichWithTimeline(repo, it, issue);
    openIssues.push(issue);
  }

  let doneClosed = [];
  try {
    const rawClosed = await fetchIssuesByLabels(repo.owner, repo.repo, [DONE_LABEL], {
      state: 'closed',
      maxPages: 2,
    });
    const closedIssues = [];
    for (const it of rawClosed) {
      const issue = normalizeIssue(repo, it);
      if (enrich) await enrichWithTimeline(repo, it, issue);
      closedIssues.push(issue);
    }
    doneClosed = selectDoneClosed(closedIssues, {
      doneClosedDays: config.doneClosedDays,
      now: opts.now,
    });
  } catch (err) {
    if (opts.onClosedError) opts.onClosedError(err, repo);
  }

  return mergeIssues(openIssues, doneClosed);
}

// 采集全部仓。
async function collectIssues(config, opts = {}) {
  const all = [];
  for (const repo of config.repos || []) {
    // eslint-disable-next-line no-await-in-loop
    const rows = await collectRepoIssues(repo, config, opts);
    all.push(...rows);
  }
  return all;
}

module.exports = { collectIssues, collectRepoIssues };
