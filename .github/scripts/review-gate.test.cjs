'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const g = require('./review-gate.cjs');
const { createRepo } = require('./git-graph-fake.cjs');

const SHA = 'a'.repeat(40);
const OLD = 'b'.repeat(40);
const REVIEW_TEXT = 'Reviewed the diff and the touched files: the decision logic is pure and covered by tests, '
  + 'the workflow still runs from the default branch, and the docs match the behaviour. No must-fix items remain; the two nits are ticketed and the inline threads are resolved.';
const visible = (sha = SHA) => `${REVIEW_TEXT}\n\nNo findings on head ${sha}\n\n**Acceptable to merge on head ${sha}**`;
// A verdict that does not say there were no findings, for the thread rules.
const verdictOnly = (sha = SHA) => `${REVIEW_TEXT}\n\n**Acceptable to merge on head ${sha}**`;
const NO_THREADS = { total: 0, unanswered: 0, unresolved: 0 };
// The verdict rules are tested with one answered, resolved thread; the thread rules say otherwise.
const ONE_THREAD = { total: 1, unanswered: 0, unresolved: 0 };
const evaluate = (args) => g.evaluate({ threads: ONE_THREAD, ...args });
const ok = (sha = SHA) => `${visible(sha)}\n<!-- review-gate: acceptable sha=${sha} -->`;
const hidden = (sha = SHA) => `<!-- review-gate: acceptable sha=${sha} -->`;
const no = (sha = SHA) => `<!-- review-gate: changes-requested sha=${sha} -->`;
const quote = (s) => s.split('\n').map((l) => `> ${l}`).join('\n');
const e = (body, at = '2026-11-21T18:00:00Z', association = 'OWNER') => ({ body, at, association });

test('parseMarkers: finds verdict and full sha, ignores short sha and junk', () => {
  assert.deepEqual(g.parseMarkers(ok()), [{ verdict: 'acceptable', sha: SHA }]);
  assert.deepEqual(g.parseMarkers('<!-- review-gate: acceptable sha=abc1234 -->'), []);
  assert.deepEqual(g.parseMarkers('review-gate: acceptable sha=' + SHA), []);
  assert.deepEqual(g.parseMarkers(null), []);
  assert.deepEqual(g.parseMarkers(`<!--review-gate:ACCEPTABLE sha=${SHA.toUpperCase()}-->`), [{ verdict: 'acceptable', sha: SHA }]);
});

test('passes with label + acceptable marker for head sha', () => {
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok())] });
  assert.equal(r.state, 'success');
});

test('fails without label even when marker is present', () => {
  const r = evaluate({ labels: [], headSha: SHA, entries: [e(ok())] });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /label/);
});

test('fails with label but no marker', () => {
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [] });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /Awaiting/);
});

test('marker for an older commit does not pass', () => {
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok(OLD))] });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /older commit/);
});

test('untrusted author markers are ignored', () => {
  for (const association of ['NONE', 'CONTRIBUTOR', 'FIRST_TIME_CONTRIBUTOR', null]) {
    const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok(), undefined, association)] });
    assert.equal(r.state, 'failure', String(association));
  }
  const member = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok(), undefined, 'COLLABORATOR')] });
  assert.equal(member.state, 'success');
});

test('latest marker for the head sha wins', () => {
  const later = evaluate({ labels: ['review-acceptable'], headSha: SHA,
    entries: [e(no(), '2026-11-21T19:00:00Z'), e(ok(), '2026-11-21T18:00:00Z')] });
  assert.equal(later.state, 'failure');
  assert.match(later.description, /requested changes/);
  const reAccepted = evaluate({ labels: ['review-acceptable'], headSha: SHA,
    entries: [e(no(), '2026-11-21T18:00:00Z'), e(ok(), '2026-11-21T19:00:00Z')] });
  assert.equal(reAccepted.state, 'success');
});

test('a new push fails, even with label and marker, unless a merge-from-base carry is proven', () => {
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok())], pushed: true });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /New commits/);
  const carried = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [e(ok(OLD))], pushed: true,
    carry: { ok: true, anchor: OLD, hops: [{ sha: SHA }] } });
  assert.equal(carried.state, 'success');
});

test('descriptions fit the 140 char status limit', () => {
  const longReason = 'x'.repeat(300);
  for (const args of [
    { labels: [], headSha: SHA, entries: [] },
    { labels: [], headSha: SHA, entries: [], pushed: true },
    { labels: [], headSha: SHA, entries: [e(ok(OLD))] },
    { labels: [], headSha: SHA, entries: [], pushed: true, carry: { ok: false, reason: longReason, hops: [] } },
    { labels: ['review-acceptable'], headSha: SHA, entries: [], carry: { ok: true, anchor: OLD, hops: new Array(10).fill({}) } },
    { labels: [], headSha: SHA, entries: [], carry: { ok: true, anchor: OLD, hops: [{}] } },
    { labels: [], headSha: SHA, entries: [], carry: { ok: false, apiError: true, reason: longReason, hops: [] } },
  ]) assert.ok(evaluate(args).description.length <= 140);
});

const LABELLED = ['review-acceptable'];
const carryOk = (hops = 1) => ({ ok: true, anchor: OLD, hops: new Array(hops).fill({ sha: SHA }) });

test('carry: acceptable carried across merge-from-base commits passes with the label', () => {
  const one = evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))], carry: carryOk(1) });
  assert.equal(one.state, 'success');
  assert.match(one.description, /Carried acceptable from bbbbbbb across 1 merge-from-base commit$/);
  const three = evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))], carry: carryOk(3) });
  assert.match(three.description, /across 3 merge-from-base commits$/);
});

test('carry: a carried acceptance still needs the review-acceptable label', () => {
  const r = evaluate({ labels: [], headSha: SHA, entries: [e(ok(OLD))], carry: carryOk() });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /label/);
});

test('carry: an unverifiable carry (API error) fails the status', () => {
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))], pushed: true,
    carry: { ok: false, apiError: true, reason: 'boom', hops: [] } });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /API error/);
});

test('carry: a failed carry on a push reports why, and never passes', () => {
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))], pushed: true,
    carry: { ok: false, reason: 'not a two-parent merge commit', hops: [] } });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /not carried: not a two-parent merge commit/);
});

test('carry: a failed carry on a non-push run keeps the older-commit failure', () => {
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))],
    carry: { ok: false, reason: 'tip diverged from base on a main-touched file', hops: [] } });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /older commit/);
});

test('latestVerdictsBySha: latest trusted verdict per sha; untrusted ignored', () => {
  const m = g.latestVerdictsBySha([
    e(ok(OLD), '2026-11-21T18:00:00Z'),
    e(no(OLD), '2026-11-21T19:00:00Z'),
    e(ok(SHA), '2026-11-21T18:00:00Z'),
    e(no(SHA), '2026-11-21T19:00:00Z', 'NONE'),
  ]);
  assert.equal(m.get(OLD), 'changes-requested');
  assert.equal(m.get(SHA), 'acceptable');
  assert.equal(m.size, 2);
});

test('resolveCarry: only attempted with the label and no marker of its own for the head', async () => {
  let calls = 0;
  const walk = async () => { calls++; return carryOk(); };
  const args = { github: {}, owner: 'o', repo: 'r', baseRef: 'main', headSha: SHA, walk };
  assert.equal(await g.resolveCarry({ ...args, labels: [], entries: [e(ok(OLD))] }), null);
  assert.equal(await g.resolveCarry({ ...args, labels: LABELLED, entries: [e(ok())] }), null);
  assert.equal(await g.resolveCarry({ ...args, labels: LABELLED, entries: [e(no())] }), null);
  assert.equal(calls, 0);
  assert.equal((await g.resolveCarry({ ...args, labels: LABELLED, entries: [e(ok(OLD))] })).ok, true);
  assert.equal(calls, 1);
});

test('resolveCarry: acceptable markers stop the walk, changes-requested markers block it', async () => {
  let classify;
  const walk = async (a) => { classify = a.classify; return carryOk(); };
  const entries = [e(ok(OLD), '2026-11-21T18:00:00Z'), e(no('c'.repeat(40)), '2026-11-21T18:00:00Z'),
    e(ok('d'.repeat(40)), '2026-11-21T18:00:00Z'), e(no('d'.repeat(40)), '2026-11-21T19:00:00Z')];
  await g.resolveCarry({ github: {}, owner: 'o', repo: 'r', baseRef: 'main', headSha: SHA, labels: LABELLED, entries, walk });
  assert.equal(classify(OLD), 'stop');
  assert.equal(classify(OLD.toUpperCase()), 'stop');
  assert.equal(classify('c'.repeat(40)), 'block');
  assert.equal(classify('d'.repeat(40)), 'block');
  assert.equal(classify('e'.repeat(40)), null);
});

test('resolveCarry: untrusted acceptable markers never anchor a carry', async () => {
  let classify;
  const walk = async (a) => { classify = a.classify; return { ok: false, reason: 'x', hops: [] }; };
  await g.resolveCarry({ github: {}, owner: 'o', repo: 'r', baseRef: 'main', headSha: SHA, labels: LABELLED,
    entries: [e(ok(OLD), undefined, 'CONTRIBUTOR')], walk });
  assert.equal(classify(OLD), null);
});

test('shouldRemoveLabel: a carried or unverifiable push keeps the label; a failed carry removes it', () => {
  const push = { labels: LABELLED, headSha: SHA, entries: [e(ok(OLD))], pushed: true };
  assert.equal(g.shouldRemoveLabel({ ...push, carry: carryOk() }), false);
  assert.equal(g.shouldRemoveLabel({ ...push, carry: { ok: false, apiError: true, reason: 'x', hops: [] } }), false);
  assert.equal(g.shouldRemoveLabel({ ...push, carry: { ok: false, reason: 'x', hops: [] } }), true);
  assert.equal(g.shouldRemoveLabel({ ...push, carry: null }), true);
});

test('prNumberFromContext: PR events, reviews, and PR comments only', () => {
  assert.equal(g.prNumberFromContext({ eventName: 'pull_request_target', payload: { pull_request: { number: 5 } } }), 5);
  assert.equal(g.prNumberFromContext({ eventName: 'pull_request_review', payload: { pull_request: { number: 6 } } }), 6);
  assert.equal(g.prNumberFromContext({ eventName: 'issue_comment', payload: { issue: { number: 7, pull_request: {} } } }), 7);
  assert.equal(g.prNumberFromContext({ eventName: 'issue_comment', payload: { issue: { number: 8 } } }), null);
});

function fakeGithub({ labels = [], comments = [], reviews = [], state = 'open', removeStatus, addLabelStatus, headSha = SHA, graph,
  threads = [], threadPages, graphqlError, listError, existingStatuses = [] } = {}) {
  const calls = { statuses: [], removed: [], added: [] };
  const github = {
    rest: {
      pulls: {
        get: async () => ({ data: { state, head: { sha: headSha }, base: { ref: 'main' }, labels: labels.map((name) => ({ name })), html_url: 'u' } }),
        listReviews: 'listReviews',
      },
      // The head is a single-parent commit by default, so it is never a merge-only tip.
      git: { getCommit: async () => ({ data: { parents: [{ sha: OLD }] } }) },
      issues: {
        listComments: 'listComments',
        removeLabel: async (a) => {
          if (removeStatus) { const err = new Error('x'); err.status = removeStatus; throw err; }
          calls.removed.push(a.name);
        },
        addLabels: async (a) => {
          if (addLabelStatus) { const err = new Error('x'); err.status = addLabelStatus; throw err; }
          calls.added.push(...(a.labels || []));
        },
      },
      repos: {
        createCommitStatus: async (a) => { calls.statuses.push(a); },
        listCommitStatusesForRef: async () => ({ data: existingStatuses }),
      },
    },
    graphql: async (query, variables) => {
      if (graphqlError) throw new Error('graphql');
      const page = variables.cursor ? Number(variables.cursor) : 0;
      const pages = threadPages || [threads];
      const nodes = pages[Math.min(page, pages.length - 1)].map((x) => ({ isResolved: x.resolved, comments: { totalCount: x.comments,
        nodes: Array.from({ length: Math.min(x.comments, 100) }, (_, i) => ({ authorAssociation: i === 0 ? 'OWNER' : x.replyBy || 'OWNER' })) } }));
      const hasNextPage = page + 1 < pages.length;
      return { repository: { pullRequest: { reviewThreads: { nodes, pageInfo: { hasNextPage, endCursor: String(page + 1) } } } } };
    },
    paginate: async (fn) => {
      if (listError) throw new Error('list');
      if (fn === 'listComments') return comments;
      if (fn === 'listReviews') return reviews;
      assert.fail(`unexpected paginate target: ${fn}`);
    },
  };
  // A graph (git-graph-fake.cjs) replaces the single-parent default with a real commit graph, so the
  // real walker runs against GitHub-shaped getCommit / compare responses.
  if (graph) {
    github.rest.git = graph.github.rest.git;
    github.rest.repos.compareCommitsWithBasehead = graph.github.rest.repos.compareCommitsWithBasehead;
  }
  return { github, calls };
}
const core = { info() {} };
const ctx = (eventName, action, payload) => ({ eventName, payload: { action, ...payload }, repo: { owner: 'o', repo: 'r' }, runId: 1 });

const c = (body, created_at = '2026-11-21T18:00:00Z', author_association = 'OWNER', updated_at = created_at) =>
  ({ body, created_at, updated_at, author_association });

test('run: posts success status on head sha from an issue comment', async () => {
  const { github, calls } = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok())] });
  const r = await g.run({ github, core, context: ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } }) });
  assert.equal(r.state, 'success');
  assert.equal(calls.statuses[0].sha, SHA);
  assert.equal(calls.statuses[0].context, 'review-gate');
  assert.deepEqual(calls.removed, []);
});

const rev = (state, commit_id = SHA, submitted_at = '2026-11-21T18:00:00Z', author_association = 'OWNER', body = '') =>
  ({ state, commit_id, submitted_at, author_association, body });

test('reviewEntries: dismissed and pending reviews are dropped', () => {
  const r = g.reviewEntries([rev('APPROVED'), rev('DISMISSED'), rev('PENDING'), rev('CHANGES_REQUESTED'), rev('COMMENTED')]);
  assert.deepEqual(r.map((x) => x.state), ['APPROVED', 'CHANGES_REQUESTED', 'COMMENTED']);
});

test('evaluate: an Approve review with no visible review text does not pass', () => {
  const entries = g.reviewEntries([rev('APPROVED')]);
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /Approve on .* no visible/);
});

test('evaluate: an Approve review whose body says Acceptable to merge on head, with review text, passes', () => {
  const entries = g.reviewEntries([rev('APPROVED', SHA, undefined, 'OWNER', visible())]);
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries });
  assert.equal(r.state, 'success');
  assert.match(r.description, /approved/);
});

test('evaluate: Changes Requested for head fails even with a visible acceptable comment', () => {
  const entries = [e(ok(), '2026-11-21T18:00:00Z'), ...g.reviewEntries([rev('CHANGES_REQUESTED', SHA, '2026-11-21T19:00:00Z')])];
  const r = evaluate({ labels: LABELLED, headSha: SHA, entries });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /requested changes/);
});

test('evaluate: a later visible acceptable review clears an earlier Changes Requested', () => {
  const entries = g.reviewEntries([
    rev('CHANGES_REQUESTED', SHA, '2026-11-21T18:00:00Z'),
    rev('APPROVED', SHA, '2026-11-21T19:00:00Z', 'OWNER', visible()),
  ]);
  assert.equal(evaluate({ labels: LABELLED, headSha: SHA, entries }).state, 'success');
});

test('evaluate: untrusted reviewers never pass the gate', () => {
  const entries = g.reviewEntries([rev('APPROVED', SHA, undefined, 'NONE', visible())]);
  assert.equal(evaluate({ labels: LABELLED, headSha: SHA, entries }).state, 'failure');
});

test('shouldRemoveLabel: a visible acceptable review keeps the label; Changes Requested removes it', () => {
  assert.equal(g.shouldRemoveLabel({
    labels: LABELLED, headSha: SHA, entries: g.reviewEntries([rev('APPROVED', SHA, undefined, 'OWNER', visible())]),
  }), false);
  assert.equal(g.shouldRemoveLabel({
    labels: LABELLED, headSha: SHA, entries: [e(ok()), ...g.reviewEntries([rev('CHANGES_REQUESTED', SHA, '2026-11-21T19:00:00Z')])],
  }), true);
});

test('run: a visible acceptable Approve for head auto-adds label and posts success', async () => {
  const { github, calls } = fakeGithub({
    labels: [], comments: [], reviews: [rev('APPROVED', SHA, undefined, 'OWNER', visible())],
  });
  const r = await g.run({
    github, core, context: ctx('pull_request_review', 'submitted', { pull_request: { number: 1 } }),
  });
  assert.deepEqual(calls.added, ['review-acceptable']);
  assert.equal(r.state, 'success');
  assert.equal(calls.statuses[0].state, 'success');
  assert.match(r.description, /approved/);
});

test('run: Approve for an older SHA is ignored; still awaiting', async () => {
  const { github, calls } = fakeGithub({
    labels: [], comments: [], reviews: [rev('APPROVED', OLD)],
  });
  const failures = [];
  const coreFail = { info() {}, setFailed(m) { failures.push(m); } };
  const r = await g.run({
    github, core: coreFail, context: ctx('pull_request_review', 'submitted', { pull_request: { number: 1 } }),
  });
  assert.deepEqual(calls.added, []);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /Awaiting/);
  assert.equal(failures.length, 1);
});

test('run: Changes Requested for head fails and setFailed', async () => {
  const { github, calls } = fakeGithub({
    labels: LABELLED, comments: [], reviews: [rev('CHANGES_REQUESTED')],
  });
  const failures = [];
  const coreFail = { info() {}, setFailed(m) { failures.push(m); } };
  const r = await g.run({
    github, core: coreFail, context: ctx('pull_request_review', 'submitted', { pull_request: { number: 1 } }),
  });
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses[0].state, 'failure');
  assert.equal(failures.length, 1);
  assert.match(failures[0], /requested changes/);
});

test('run: setFailed is not called on success', async () => {
  const { github } = fakeGithub({ labels: LABELLED, comments: [c(ok())] });
  const failures = [];
  const coreFail = { info() {}, setFailed(m) { failures.push(m); } };
  const r = await g.run({
    github, core: coreFail, context: ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } }),
  });
  assert.equal(r.state, 'success');
  assert.deepEqual(failures, []);
});

test('run: setFailed is called when status is failure', async () => {
  const { github } = fakeGithub({ labels: [], comments: [] });
  const failures = [];
  const coreFail = { info() {}, setFailed(m) { failures.push(m); } };
  const r = await g.run({
    github, core: coreFail, context: ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } }),
  });
  assert.equal(r.state, 'failure');
  assert.equal(failures.length, 1);
  assert.equal(failures[0], r.description);
});

test('run: synchronize removes the label and fails', async () => {
  const { github, calls } = fakeGithub({ labels: ['review-acceptable'],
    comments: [{ created_at: '2026-11-21T18:00:00Z', author_association: 'OWNER', body: ok() }] });
  const r = await g.run({ github, core, context: ctx('pull_request_target', 'synchronize', { pull_request: { number: 1 } }) });
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses[0].state, 'failure');
});

test('run: label already gone (404) on synchronize is fine', async () => {
  const { github, calls } = fakeGithub({ labels: ['review-acceptable'], removeStatus: 404 });
  const r = await g.run({ github, core, context: ctx('pull_request_target', 'synchronize', { pull_request: { number: 1 } }) });
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses.length, 1);
});

test('run: 403 on label removal still publishes a non-success status (synchronize)', async () => {
  const { github, calls } = fakeGithub({
    labels: ['review-acceptable'], comments: [c(ok())], removeStatus: 403,
  });
  const warnings = [];
  const coreWarn = { info() {}, warning(m) { warnings.push(m); } };
  const r = await g.run({
    github, core: coreWarn,
    context: ctx('pull_request_target', 'synchronize', { pull_request: { number: 1 } }),
  });
  assert.notEqual(r.state, 'success');
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses.length, 1);
  assert.equal(calls.statuses[0].state, 'failure');
  assert.equal(calls.statuses[0].sha, SHA);
  assert.equal(calls.statuses[0].context, 'review-gate');
  assert.equal(warnings.length, 1);
  assert.match(warnings[0], /403/);
});

test('run: 403 on stale-label removal still publishes a non-success status', async () => {
  const { github, calls } = fakeGithub({
    labels: ['review-acceptable'], comments: [c(ok(OLD))], removeStatus: 403,
  });
  const warnings = [];
  const coreWarn = { info() {}, warning(m) { warnings.push(m); } };
  const r = await g.run({
    github, core: coreWarn,
    context: ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } }),
  });
  assert.notEqual(r.state, 'success');
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses.length, 1);
  assert.equal(calls.statuses[0].state, 'failure');
  assert.equal(calls.statuses[0].sha, SHA);
  assert.match(r.description, /older commit/);
  assert.equal(warnings.length, 1);
  assert.match(warnings[0], /403/);
});

test('run: non-PR issue comment and closed PR post nothing', async () => {
  const a = fakeGithub();
  assert.equal(await g.run({ github: a.github, core, context: ctx('issue_comment', 'created', { issue: { number: 3 } }) }), null);
  const b = fakeGithub({ state: 'closed' });
  assert.equal(await g.run({ github: b.github, core, context: ctx('issue_comment', 'created', { issue: { number: 3, pull_request: {} } }) }), null);
  assert.equal(a.calls.statuses.length + b.calls.statuses.length, 0);
});

test('comments are ordered by created_at: editing an older acceptable does not override a newer changes-requested', async () => {
  const { github } = fakeGithub({ labels: ['review-acceptable'], comments: [
    c(ok(), '2026-11-21T18:00:00Z', 'OWNER', '2026-11-21T20:00:00Z'),
    c(no(), '2026-11-21T19:00:00Z'),
  ] });
  const r = await g.run({ github, core, context: ctx('issue_comment', 'edited', { issue: { number: 1, pull_request: {} } }) });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /requested changes/);
  assert.deepEqual(g.commentEntries([c('x', 'C', 'OWNER', 'U')]).map((e) => e.at), ['C']);
});

test('one body naming both verdicts for the head: changes-requested wins', () => {
  assert.equal(g.latestVerdict([e(`${ok()}\n${no()}`)], SHA).verdict, 'changes-requested');
  assert.equal(g.latestVerdict([e(`${no()}\n${ok()}`)], SHA).verdict, 'changes-requested');
  assert.equal(g.latestVerdict([e(ok())], SHA).verdict, 'acceptable');
});

test('quoted and fenced markers are ignored', () => {
  assert.deepEqual(g.parseMarkers(quote(ok())), []);
  assert.deepEqual(g.parseMarkers(`Thanks\n>> nested\n   > <!-- review-gate: acceptable sha=${SHA} -->`), []);
  assert.deepEqual(g.parseMarkers('```\n' + ok() + '\n```'), []);
  assert.deepEqual(g.parseMarkers('~~~md\n' + ok() + '\n~~~'), []);
  assert.deepEqual(g.parseMarkers('```\nx\n```\n' + ok()), [{ verdict: 'acceptable', sha: SHA }]);
  // quoting an old acceptable after changes-requested must not flip the gate back
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [
    e(ok(), '2026-11-21T18:00:00Z'), e(no(), '2026-11-21T19:00:00Z'), e(quote(ok()), '2026-11-21T20:00:00Z'),
  ] });
  assert.equal(r.state, 'failure');
});

test('inline code and indented code-block markers are ignored', () => {
  const marker = `<!-- review-gate: acceptable sha=${SHA} -->`;
  assert.deepEqual(g.parseMarkers(`the reviewer should post \`${marker}\``), []);
  assert.deepEqual(g.parseMarkers('see ``' + marker + '``'), []);
  assert.deepEqual(g.parseMarkers('see `` `' + marker + '` ``'), []);
  assert.deepEqual(g.parseMarkers(`example:\n\n    ${marker}`), []);
  assert.deepEqual(g.parseMarkers('example:\n\n\t' + marker), []);
  // a real marker after a code span still counts
  assert.deepEqual(g.parseMarkers('see `' + marker + '`\n' + ok()), [{ verdict: 'acceptable', sha: SHA }]);
  // mid-paragraph indent (no blank line) is not a code block, so it still counts
  assert.deepEqual(g.parseMarkers(`note:\n    ${marker}`), [{ verdict: 'acceptable', sha: SHA }]);
  // talking about a marker in backticks after changes-requested must not flip the gate
  const r = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [
    e(ok(), '2026-11-21T18:00:00Z'), e(no(), '2026-11-21T19:00:00Z'),
    e(`the reviewer should post \`${marker}\``, '2026-11-21T20:00:00Z'),
  ] });
  assert.equal(r.state, 'failure');
  const indented = evaluate({ labels: ['review-acceptable'], headSha: SHA, entries: [
    e(ok(), '2026-11-21T18:00:00Z'), e(no(), '2026-11-21T19:00:00Z'),
    e(`example:\n\n    ${marker}`, '2026-11-21T20:00:00Z'),
  ] });
  assert.equal(indented.state, 'failure');
});

test('shouldRemoveLabel: push, or label without acceptable marker for head; never when absent', () => {
  const L = ['review-acceptable'];
  assert.equal(g.shouldRemoveLabel({ labels: [], headSha: SHA, entries: [], pushed: true }), false);
  assert.equal(g.shouldRemoveLabel({ labels: L, headSha: SHA, entries: [e(ok())], pushed: true }), true);
  assert.equal(g.shouldRemoveLabel({ labels: L, headSha: SHA, entries: [e(ok())] }), false);
  assert.equal(g.shouldRemoveLabel({ labels: L, headSha: SHA, entries: [e(ok(OLD))] }), true);
  assert.equal(g.shouldRemoveLabel({ labels: L, headSha: SHA, entries: [e(ok()), e(no(), '2026-11-21T19:00:00Z')] }), true);
  assert.equal(g.shouldRemoveLabel({ labels: L, headSha: SHA, entries: [] }), true);
});

test('run: a dropped push run self-heals: a later comment run removes the stale label', async () => {
  const { github, calls } = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: ctx('issue_comment', 'edited', { issue: { number: 1, pull_request: {} } }) });
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.equal(r.state, 'failure');
});

const pushCtx = () => ctx('pull_request_target', 'synchronize', { pull_request: { number: 1 } });
const commentCtx = () => ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } });
const walkOk = async () => carryOk(2);
const walkFail = async () => ({ ok: false, reason: 'tip diverged from base on a main-touched file', hops: [] });
const walkNever = async () => { throw new Error('walk must not run'); };

test('run: a merge-from-base push on an acceptable commit keeps the label and passes', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: pushCtx(), walk: walkOk });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
  assert.equal(calls.statuses[0].state, 'success');
  assert.equal(calls.statuses[0].sha, SHA);
  assert.match(calls.statuses[0].description, /Carried acceptable from bbbbbbb across 2 merge-from-base commits/);
});

test('run: the carry walk gets the PR base ref, head sha and repo', async () => {
  const { github } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  let seen;
  await g.run({ github, core, context: pushCtx(), walk: async (a) => { seen = a; return carryOk(); } });
  assert.equal(seen.baseRef, 'main');
  assert.equal(seen.headSha, SHA);
  assert.equal(seen.owner, 'o');
  assert.equal(seen.repo, 'r');
});

test('run: a later comment or label run on a carried head still passes (stateless)', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: commentCtx(), walk: walkOk });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
});

test('run: a push that is not merge-from-base only removes the label and fails with the reason', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: pushCtx(), walk: walkFail });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.match(calls.statuses[0].description, /tip diverged from base on a main-touched file/);
});

test('run: a rebase or feature commit (single parent head, real walker) removes the label and fails', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.match(r.description, /not a two-parent merge commit/);
});

test('run: an API error during the carry keeps the label but fails the status', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))] });
  github.rest.git.getCommit = async () => { throw new Error('502'); };
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, []);
  assert.match(r.description, /API error/);
});

test('run: changes-requested on the head never carries', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD)), c(no(), '2026-11-21T19:00:00Z')] });
  const r = await g.run({ github, core, context: commentCtx(), walk: walkNever });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
});

test('run: no carry is attempted without the label', async () => {
  const { github } = fakeGithub({ labels: [], comments: [c(ok(OLD))] });
  const r = await g.run({ github, core, context: pushCtx(), walk: walkNever });
  assert.equal(r.state, 'failure');
});

test('run: a carried head never attempts a label removal', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(ok(OLD))], removeStatus: 403 });
  const r = await g.run({ github, core, context: pushCtx(), walk: walkOk });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
});

// Wiring: review-gate.run + the REAL walkMergeOnlyChain + the label/status outcome, on an in-memory
// two-parent commit graph (no injected walker). Covers pr.base.ref plumbing and classify casing.
function carryGraph({ tamper } = {}) {
  const graph = createRepo();
  const root = graph.root({ 'src/a.txt': 'a0', 'docs/readme.md': 'r0' });
  const anchor = graph.commit(root, { 'src/feature.txt': 'f1' });
  const main1 = graph.commit(root, { 'src/a.txt': 'a1' });
  graph.branches.main = main1;
  const head = graph.merge(anchor, main1, tamper);
  return { graph, anchor, head };
}
const realCarry = ({ graph, anchor, head }, comments) => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: comments || [c(ok(anchor.toUpperCase()))], headSha: head, graph });
  return { github, calls };
};

test('run (real walker): a clean merge-from-base head over an acceptable anchor keeps the label and passes', async () => {
  const scenario = carryGraph();
  const { github, calls } = realCarry(scenario);
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
  assert.equal(calls.statuses[0].sha, scenario.head);
  assert.equal(calls.statuses[0].state, 'success');
  assert.match(calls.statuses[0].description, new RegExp(`Carried acceptable from ${scenario.anchor.slice(0, 7)} across 1 merge-from-base commit`));
});

test('run (real walker): an evil merge (extra hand-edited file) removes the label and fails', async () => {
  const scenario = carryGraph({ tamper: { 'src/sneaky.txt': 'x' } });
  const { github, calls } = realCarry(scenario);
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.equal(calls.statuses[0].state, 'failure');
  assert.match(calls.statuses[0].description, /differ from the base side/);
});

test('run (real walker): a changes-requested marker on the anchor blocks the carry', async () => {
  const scenario = carryGraph();
  const { github, calls } = realCarry(scenario, [c(ok(scenario.anchor)), c(no(scenario.anchor), '2026-11-21T19:00:00Z')]);
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
});

// ---- Visible verdict rule (PR #1746: green on a hidden marker with no review text) ----
const gate = (entries, extra = {}) => evaluate({ labels: LABELLED, headSha: SHA, entries, ...extra });

test('visible rule: the hidden marker alone keeps the status red and says what is missing', () => {
  const r = gate([e(hidden())]);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /Hidden marker/);
  assert.match(r.description, /Acceptable to merge on head/);
  assert.ok(r.description.length <= 140);
});

test('visible rule: a marker plus a stamp-only phrase (no review text) stays red', () => {
  const r = gate([e(`Acceptable to merge on head ${SHA}\n${hidden()}`)]);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /no review text/);
});

test('visible rule: a visible comment with review text passes, with or without a hidden marker', () => {
  assert.equal(gate([e(visible())]).state, 'success');
  assert.equal(gate([e(ok())]).state, 'success');
  assert.match(gate([e(visible())]).description, /Visible review/);
});

test('visible rule: the phrase needs the full 40-char sha of the head', () => {
  assert.equal(gate([e(visible(OLD))]).state, 'failure');
  assert.match(gate([e(visible(OLD))]).description, /older commit/);
  assert.equal(gate([e(`${REVIEW_TEXT}\n\nAcceptable to merge on head ${SHA.slice(0, 7)}`)]).state, 'failure');
  assert.equal(gate([e(`${REVIEW_TEXT}\n\nAcceptable to merge on head ${SHA}a`)]).state, 'failure');
  assert.equal(gate([e(`${REVIEW_TEXT}\n\nacceptable to MERGE on HEAD ${SHA.toUpperCase()}`)]).state, 'success');
});

test('visible rule: text only a marker-reader sees does not count (html comments, hidden html, reference links)', () => {
  const phrase = `Acceptable to merge on head ${SHA}`;
  for (const body of [
    `${REVIEW_TEXT}\n<!-- ${phrase} -->`,
    `${REVIEW_TEXT}\n<div hidden>${phrase}</div>`,
    `${REVIEW_TEXT}\n<img alt="${phrase}" src="x">`,
    `${REVIEW_TEXT}\n[//]: # (${phrase})`,
    `${REVIEW_TEXT}\n[note]: <> "${phrase}"`,
  ]) assert.equal(gate([e(body)]).state, 'failure', body);
  // review text hidden in an html comment does not make a stamp substantive
  assert.equal(gate([e(`<!-- ${REVIEW_TEXT} -->\nAcceptable to merge on head ${SHA}`)]).state, 'failure');
});

test('visible rule: quoted, fenced, indented and inline-code verdicts are ignored', () => {
  const phrase = `Acceptable to merge on head ${SHA}`;
  for (const body of [
    `${REVIEW_TEXT}\n\n${quote(phrase)}`,
    `${REVIEW_TEXT}\n\n\`\`\`\n${phrase}\n\`\`\``,
    `${REVIEW_TEXT}\n\n~~~\n${phrase}\n~~~`,
    `${REVIEW_TEXT}\n\n    ${phrase}`,
    `${REVIEW_TEXT}\n\nPost \`${phrase}\` when ready.`,
  ]) assert.equal(gate([e(body)]).state, 'failure', body);
  // quoting an old acceptable after a changes-requested must not flip the gate back
  const r = gate([e(visible(), '2026-11-21T18:00:00Z'), e(no(), '2026-11-21T19:00:00Z'),
    e(quote(visible()), '2026-11-21T20:00:00Z')]);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /requested changes/);
});

// ---- Fail-closed rendering (reviewer findings on PR #1755) ----
const PHRASE = `Acceptable to merge on head ${SHA}`;
const FILLER = REVIEW_TEXT;

test('fail-closed: hidden constructs that are unclosed, nested or attribute-hidden never carry a verdict', () => {
  const bodies = {
    'unclosed html comment swallows the rest': `<!--\n${FILLER}\n${PHRASE}`,
    'unclosed hidden div': `<div hidden>\n${FILLER}\n${PHRASE}`,
    'nested hidden div closes early': `<div hidden><div>x</div>${PHRASE}\n${FILLER}</div>`,
    'aria-hidden paragraph': `<p aria-hidden="true">\n${FILLER}\n${PHRASE}\n</p>`,
    'style element': `<style>\n${FILLER}\n${PHRASE}\n</style>`,
    'textarea element': `<textarea>\n${FILLER}\n${PHRASE}\n</textarea>`,
    'template element': `<template>\n${FILLER}\n${PHRASE}\n</template>`,
    'inline style attribute': `<span style="display:none">\n${FILLER}\n${PHRASE}</span>`,
    'unterminated tag': `${FILLER}\n<div hidden\n${PHRASE}`,
  };
  for (const [name, body] of Object.entries(bodies)) {
    assert.equal(g.latestVerdict([e(body)], SHA).verdict, null, name);
    assert.equal(gate([e(body)]).state, 'failure', name);
  }
  const r = gate([e(bodies['unclosed hidden div'])]);
  assert.match(r.description, /hidden or unsupported HTML/);
  assert.ok(r.description.length <= 140);
});

test('fail-closed: an unclosed html comment hides everything after it, so review text there does not count', () => {
  assert.equal(g.renderedText('before\n<!-- never closed\nafter').includes('after'), false);
  assert.equal(gate([e(`${PHRASE}\n<!-- ${FILLER}`)]).state, 'failure');
});

test('verdict line: a negated or embedded sentence is not a verdict', () => {
  for (const body of [
    `${FILLER}\n\nThis is NOT acceptable to merge on head ${SHA}.`,
    `${FILLER}\n\nNot yet. Acceptable to merge on head ${SHA} only after the threads are fixed.`,
    `${FILLER}\n\nI will say Acceptable to merge on head ${SHA} later.`,
    `${FILLER}\n\nNOT Acceptable to merge on head ${SHA}`,
  ]) assert.equal(gate([e(body)]).state, 'failure', body);
});

test('verdict line: heading, list and emphasis prefixes on its own line still count', () => {
  for (const line of [`**${PHRASE}**`, `# ${PHRASE}`, `- ${PHRASE}`, `1. ${PHRASE}.`, `_${PHRASE}_`, `  ${PHRASE}  `]) {
    assert.equal(gate([e(`${FILLER}\n\n${line}\n`)]).state, 'success', line);
  }
});

test('image alt text and link destinations are not review text or a verdict', () => {
  assert.equal(gate([e(`${FILLER}\n\n![${PHRASE}](x.png)`)]).state, 'failure');
  assert.equal(gate([e(`${FILLER}\n\n![${PHRASE}][ref]\n\n[ref]: x.png`)]).state, 'failure');
  assert.equal(gate([e(`${PHRASE}\n\n![${FILLER}](x.png)`)]).state, 'failure');
  assert.equal(gate([e(`${PHRASE}\n\n[ok](${'https://example.com/'.padEnd(400, 'a')} "${FILLER}")`)]).state, 'failure');
  assert.equal(g.renderedText('see [the docs](https://x.test/very/long) now').trim(), 'see the docs now');
});

test('review text floor: character padding and entity padding do not make a stamp substantive', () => {
  assert.equal(gate([e(`${'a'.repeat(300)}\n\n${PHRASE}`)]).state, 'failure');
  assert.equal(gate([e(`${'&nbsp;'.repeat(60)}\n\n${PHRASE}`)]).state, 'failure');
  assert.equal(gate([e(`${'word '.repeat(80)}\n\n${PHRASE}`)]).state, 'failure');
  assert.match(gate([e(`${'a'.repeat(300)}\n\n${PHRASE}`)]).description, /no review text/);
});

test('angle-bracket text: backticked generics and placeholders are fine, bare ones fail closed', () => {
  const body = (t) => `${FILLER}\n\n${t}\n\n**${PHRASE}**`;
  assert.equal(gate([e(body('Uses \`Task<T>\` and \`<n>\`.'))]).state, 'success');
  const bare = gate([e(body('Uses Task<T> and <n>.'))]);
  assert.equal(bare.state, 'failure');
  assert.match(bare.description, /hidden or unsupported HTML/);
});

test('a normal formatted review (headings, bullets, bold, links, details) still passes', () => {
  const review = [
    '## Review of the gate change', '',
    'I read the diff and the touched files, then ran the unit tests and checked the workflow against the docs.', '',
    '- **P1** fail-closed rendering: fixed in [review-gate.cjs](.github/scripts/review-gate.cjs), see <https://github.com/o/r/pull/1>',
    '- *Nit*: padding floor, ticketed as <b>follow-up</b>', '',
    '<details><summary>Evidence</summary>', '', 'All threads resolved; CI is green on this head and nothing else is outstanding.', '', '</details>', '',
    `**${PHRASE}**`, '', `<!-- review-gate: acceptable sha=${SHA} -->`,
  ].join('\n');
  assert.equal(gate([e(review)]).state, 'success');
  assert.equal(g.latestVerdict([e(review)], SHA).verdict, 'acceptable');
});

test('visible rule: only trusted accounts count', () => {
  for (const association of ['NONE', 'CONTRIBUTOR', 'FIRST_TIME_CONTRIBUTOR', null]) {
    assert.equal(gate([e(visible(), undefined, association)]).state, 'failure', String(association));
  }
  for (const association of ['OWNER', 'MEMBER', 'COLLABORATOR']) {
    assert.equal(gate([e(visible(), undefined, association)]).state, 'success', association);
  }
});

test('visible rule: the label is still required', () => {
  const r = evaluate({ labels: [], headSha: SHA, entries: [e(visible())] });
  assert.equal(r.state, 'failure');
  assert.match(r.description, /label/);
});

test('visible rule: changes-requested wins, as a hidden marker, visible text, or a review state', () => {
  const later = '2026-11-21T19:00:00Z';
  for (const withdrawal of [e(no(), later), e(`Changes requested on head ${SHA}: see threads`, later),
    ...g.reviewEntries([rev('CHANGES_REQUESTED', SHA, later)]).map((x) => [x])]) {
    const entries = Array.isArray(withdrawal) ? [e(visible()), ...withdrawal] : [e(visible()), withdrawal];
    const r = gate(entries);
    assert.equal(r.state, 'failure');
    assert.match(r.description, /requested changes/);
  }
  // a later visible acceptable beats an earlier withdrawal; latest per head wins
  assert.equal(gate([e(no(), '2026-11-21T18:00:00Z'), e(visible(), '2026-11-21T19:00:00Z')]).state, 'success');
});

test('visible rule: a dismissed Changes Requested no longer withdraws', () => {
  const entries = [e(visible()), ...g.reviewEntries([rev('DISMISSED', SHA, '2026-11-21T19:00:00Z')])];
  assert.equal(gate(entries).state, 'success');
});

test('visible rule: the carry anchor must be a visible verdict', async () => {
  let classify;
  const walk = async (a) => { classify = a.classify; return carryOk(); };
  const base = { github: {}, owner: 'o', repo: 'r', baseRef: 'main', headSha: SHA, labels: LABELLED, walk };
  await g.resolveCarry({ ...base, entries: [e(hidden(OLD))] });
  assert.equal(classify(OLD), null);
  await g.resolveCarry({ ...base, entries: [e(visible(OLD))] });
  assert.equal(classify(OLD), 'stop');
  // a hidden-marker-only head has no verdict of its own, so carry is still attempted
  assert.equal((await g.resolveCarry({ ...base, entries: [e(hidden()), e(visible(OLD))] })).ok, true);
});

test('visible rule (run): a hidden marker alone posts a failure status and fails the job', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(hidden())] });
  const failures = [];
  const r = await g.run({ github, core: { info() {}, setFailed(m) { failures.push(m); } }, context: commentCtx() });
  assert.equal(r.state, 'failure');
  assert.equal(calls.statuses[0].state, 'failure');
  assert.match(calls.statuses[0].description, /Hidden marker/);
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.equal(failures.length, 1);
});

test('visible rule (run): a visible comment posts success', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(visible())] });
  const r = await g.run({ github, core, context: commentCtx() });
  assert.equal(r.state, 'success');
  assert.equal(calls.statuses[0].state, 'success');
});

test('visible rule (run): the carry rule is unchanged for a visible anchor', async () => {
  const { github, calls } = fakeGithub({ labels: LABELLED, comments: [c(visible(OLD))] });
  const r = await g.run({ github, core, context: pushCtx(), walk: walkOk });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
  const hiddenAnchor = fakeGithub({ labels: LABELLED, comments: [c(hidden(OLD))] });
  const r2 = await g.run({ github: hiddenAnchor.github, core, context: pushCtx() });
  assert.equal(r2.state, 'failure');
});

// Static guards on the workflow so the P1/P2 fixes can't regress.
const workflow = fs.readFileSync(path.join(__dirname, '..', 'workflows', 'review-gate.yml'), 'utf8');
const code = workflow.split('\n').filter((l) => !/^\s*#/.test(l)).join('\n');

test('workflow: only triggers that run the default branch copy of the gate', () => {
  const on = code.slice(code.indexOf('\non:'), code.indexOf('\npermissions:'));
  const triggers = [...on.matchAll(/^  ([a-z_]+):/gm)].map((m) => m[1]);
  // pull_request_review(_comment) would run the pull request's own copy of this workflow.
  assert.deepEqual(triggers, ['pull_request_target', 'issue_comment', 'schedule']);
  assert.match(on, /- cron: '\*\/15 \* \* \* \*'/);
});

test('workflow: a scheduled run sweeps every open PR, any other event evaluates its own', () => {
  assert.match(code, /const \{ run, sweep \} = require\(/);
  assert.match(code, /await \(context\.eventName === 'schedule' \? sweep : run\)\(\{ github, context, core \}\);/);
});

test('workflow: job id and name differ from the review-gate status context', () => {
  const jobs = code.slice(code.indexOf('\njobs:'));
  const ids = [...jobs.matchAll(/^  ([A-Za-z0-9_-]+):\s*$/gm)].map((m) => m[1]);
  assert.ok(ids.length > 0);
  for (const id of ids) assert.notEqual(id, g.STATUS_CONTEXT);
  for (const m of jobs.matchAll(/^    name:\s*(.+)$/gm)) assert.notEqual(m[1].trim(), g.STATUS_CONTEXT);
});

test('workflow: least privilege and SHA-pinned actions', () => {
  assert.match(code, /^  pull-requests: write$/m);
  assert.match(code, /^  statuses: write$/m);
  const uses = [...code.matchAll(/^\s*(?:-\s+)?uses:\s*(\S+)/gm)].map((m) => m[1]);
  assert.ok(uses.length >= 2);
  for (const u of uses) assert.match(u, /@[0-9a-f]{40}$/, u);
});

test('workflow: push runs have their own concurrency group', () => {
  assert.match(code, /group:.*github\.event\.action == 'synchronize' && 'push' \|\| 'eval'/);
});

// #2004: main and the PR both edited docs/x.md; the PR's own diff is unchanged by the merge.
function overlapCarryGraph({ resolved }) {
  const graph = createRepo();
  const doc = (edits) => ['l1', 'l2', 'l3', 'l4', 'l5', 'l6', 'l7', 'l8'].map((l, i) => edits[i + 1] || l).join('\n');
  const root = graph.root({ 'docs/x.md': doc({}) });
  const anchor = graph.commit(root, { 'docs/x.md': doc({ 2: 'l2-pr' }) });
  const main1 = graph.commit(root, { 'docs/x.md': doc({ 7: 'l7-main' }) });
  graph.branches.main = main1;
  const head = graph.merge(anchor, main1, { 'docs/x.md': doc(resolved) });
  return { graph, anchor, head };
}

test('run (real walker, #2004): main and the PR both edited a path, PR own diff unchanged => carries, label kept', async () => {
  const scenario = overlapCarryGraph({ resolved: { 2: 'l2-pr', 7: 'l7-main' } });
  const { github, calls } = realCarry(scenario);
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'success');
  assert.deepEqual(calls.removed, []);
  assert.match(calls.statuses[0].description, /Carried acceptable from/);
});

test('run (real walker, #2004): a conflict resolution that alters the PR own line removes the label and fails', async () => {
  const scenario = overlapCarryGraph({ resolved: { 2: 'l2-resolved', 7: 'l7-main' } });
  const { github, calls } = realCarry(scenario);
  const r = await g.run({ github, core, context: pushCtx() });
  assert.equal(r.state, 'failure');
  assert.deepEqual(calls.removed, ['review-acceptable']);
  assert.match(calls.statuses[0].description, /not carried/);
});

// --- review threads (cultpodcasts/RedditPodcastPoster#2091) ---

const answered = { resolved: true, comments: 2 };
const commentEvent = () => ctx('issue_comment', 'created', { issue: { number: 1, pull_request: {} } });
const runWith = async (options, extra = {}) => {
  const fake = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok())], ...options });
  const result = await g.run({ github: fake.github, core, context: commentEvent(), ...extra });
  return { result, calls: fake.calls };
};

test('threads: every thread answered and resolved passes, with or without the no-findings line', async () => {
  const { result } = await runWith({ comments: [c(verdictOnly())], threads: [answered, answered] });
  assert.equal(result.state, 'success');
});

test('threads: a thread with no reply fails, even when resolved', async () => {
  const { result } = await runWith({ threads: [answered, { resolved: true, comments: 1 }] });
  assert.equal(result.state, 'failure');
  assert.match(result.description, /1 review thread has no reply/);
});

test('threads: only a reply from a trusted account counts', async () => {
  for (const replyBy of ['NONE', 'CONTRIBUTOR']) {
    const { result } = await runWith({ threads: [{ resolved: true, comments: 2, replyBy }] });
    assert.match(result.description, /1 review thread has no reply/, replyBy);
  }
  const member = await runWith({ threads: [{ resolved: true, comments: 2, replyBy: 'MEMBER' }] });
  assert.equal(member.result.state, 'success');
});

test('threads: an unresolved thread fails, even when answered', async () => {
  const { result } = await runWith({ threads: [{ resolved: false, comments: 3 }, { resolved: false, comments: 2 }] });
  assert.equal(result.state, 'failure');
  assert.match(result.description, /2 review threads are not resolved/);
});

test('threads: with no threads the verdict must say No findings on head, on its own line', async () => {
  for (const body of [
    verdictOnly(),
    `${verdictOnly()}\nThere are No findings on head ${SHA} today.`,
    `${verdictOnly()}\n\n> No findings on head ${SHA}`,
    `${verdictOnly()}\n\n<!-- No findings on head ${SHA} -->`,
    `${verdictOnly()}\n\nNo findings on head ${OLD}`,
  ]) {
    const { result } = await runWith({ comments: [c(body)] });
    assert.equal(result.state, 'failure', body);
    assert.match(result.description, /No findings on head/);
  }
});

test('threads: the no-findings line must be in the verdict that counts, and does not count as review text', () => {
  const separate = evaluate({ labels: LABELLED, headSha: SHA, threads: NO_THREADS,
    entries: [e(`No findings on head ${SHA}`, '2026-11-21T17:00:00Z'), e(verdictOnly())] });
  assert.equal(separate.state, 'failure');
  const stamp = evaluate({ labels: LABELLED, headSha: SHA, threads: NO_THREADS,
    entries: [e(`No findings on head ${SHA}\n\nAcceptable to merge on head ${SHA}`)] });
  assert.match(stamp.description, /no review text/);
});

test('threads: fail closed when they cannot be read or there are too many to check', async () => {
  const unread = await runWith({ graphqlError: true });
  assert.equal(unread.result.state, 'failure');
  assert.match(unread.result.description, /Could not read review threads/);
  const many = await runWith({ threadPages: Array.from({ length: g.MAX_THREAD_PAGES + 1 }, () => [answered]) });
  assert.equal(many.result.state, 'failure');
  assert.match(many.result.description, /Too many review threads/);
  assert.equal(evaluate({ labels: LABELLED, headSha: SHA, entries: [e(ok())], threads: undefined }).state, 'failure');
});

test('threads: every page is read', async () => {
  const { result } = await runWith({ threadPages: [[answered], [{ resolved: false, comments: 2 }]] });
  assert.match(result.description, /1 review thread is not resolved/);
});

test('run: fail closed when comments or reviews cannot be read, keeping the label', async () => {
  const { result, calls } = await runWith({ listError: true });
  assert.equal(result.state, 'failure');
  assert.match(result.description, /API error/);
  assert.equal(calls.statuses[0].state, 'failure');
  assert.deepEqual(calls.removed, []);
});

test('threads: a failing thread keeps the label, which belongs to the verdict', async () => {
  const { calls } = await runWith({ threads: [{ resolved: false, comments: 2 }] });
  assert.deepEqual(calls.removed, []);
});

test('threads: a carried acceptance still needs answered, resolved threads or the no-findings line at its anchor', () => {
  const args = { labels: LABELLED, headSha: SHA, carry: carryOk(), threads: NO_THREADS };
  assert.equal(evaluate({ ...args, entries: [e(ok(OLD))] }).state, 'success');
  assert.equal(evaluate({ ...args, entries: [e(verdictOnly(OLD))] }).state, 'failure');
  assert.equal(evaluate({ ...args, entries: [e(verdictOnly(OLD))], threads: { total: 1, unanswered: 0, unresolved: 0 } }).state, 'success');
  assert.equal(evaluate({ ...args, entries: [e(ok(OLD))], threads: { total: 1, unanswered: 0, unresolved: 1 } }).state, 'failure');
});

test('threads: descriptions fit the 140 char status limit', () => {
  for (const threads of [undefined, { error: true }, { truncated: true }, NO_THREADS,
    { total: 9999, unanswered: 9999, unresolved: 0 }, { total: 9999, unanswered: 0, unresolved: 9999 }]) {
    assert.ok(g.evaluate({ labels: LABELLED, headSha: SHA, entries: [e(verdictOnly())], threads }).description.length <= 140);
  }
});

test('run: onlyIfChanged posts nothing when the status already says the same', async () => {
  const first = await runWith({});
  const posted = { context: 'review-gate', state: first.result.state, description: first.result.description };
  const same = await runWith({ existingStatuses: [{ context: 'other', state: 'failure' }, posted] }, { onlyIfChanged: true });
  assert.deepEqual(same.calls.statuses, []);
  const changed = await runWith({ existingStatuses: [posted], threads: [{ resolved: false, comments: 2 }] }, { onlyIfChanged: true });
  assert.equal(changed.calls.statuses[0].state, 'failure');
});

test('sweep: re-evaluates every open PR and does not fail the job for a red one', async () => {
  const fake = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok())], threads: [{ resolved: false, comments: 2 }] });
  fake.github.rest.pulls.list = 'listPulls';
  const paginate = fake.github.paginate;
  fake.github.paginate = async (fn, args) => (fn === 'listPulls' ? [{ number: 4 }, { number: 5 }] : paginate(fn, args));
  const failures = [];
  await g.sweep({ github: fake.github, core: { info() {}, setFailed: (m) => failures.push(m) },
    context: { eventName: 'schedule', payload: {}, repo: { owner: 'o', repo: 'r' }, runId: 1 } });
  assert.equal(fake.calls.statuses.length, 2);
  assert.deepEqual(failures, []);
});

test('sweep: a PR that cannot be evaluated fails the job after the others are done', async () => {
  const fake = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok())] });
  fake.github.rest.pulls.list = 'listPulls';
  const get = fake.github.rest.pulls.get;
  fake.github.rest.pulls.get = async (a) => { if (a.pull_number === 4) throw new Error('boom'); return get(a); };
  const paginate = fake.github.paginate;
  fake.github.paginate = async (fn, args) => (fn === 'listPulls' ? [{ number: 4 }, { number: 5 }] : paginate(fn, args));
  const failures = [];
  await g.sweep({ github: fake.github, core: { info() {}, setFailed: (m) => failures.push(m) },
    context: { eventName: 'schedule', payload: {}, repo: { owner: 'o', repo: 'r' }, runId: 1 } });
  assert.equal(fake.calls.statuses.length, 1);
  assert.match(failures[0], /#4/);
});

test('sweep: a PR that cannot be evaluated gets a failure status over an earlier green one', async () => {
  const fake = fakeGithub({ labels: ['review-acceptable'], comments: [c(ok())] });
  fake.github.rest.pulls.list = 'listPulls';
  fake.github.graphql = undefined;
  fake.github.rest.issues.removeLabel = async () => {};
  const paginate = fake.github.paginate;
  fake.github.paginate = async (fn, args) => (fn === 'listPulls' ? [{ number: 4, head: { sha: SHA } }] : paginate(fn, args));
  fake.github.rest.pulls.get = async () => { throw new Error('boom'); };
  const failures = [];
  await g.sweep({ github: fake.github, core: { info() {}, setFailed: (m) => failures.push(m) },
    context: { eventName: 'schedule', payload: {}, repo: { owner: 'o', repo: 'r' }, runId: 1 } });
  assert.equal(fake.calls.statuses[0].state, 'failure');
  assert.equal(fake.calls.statuses[0].sha, SHA);
  assert.ok(fake.calls.statuses[0].description.length <= 140);
  assert.equal(failures.length, 1);
});

// Claude reviews (#2158)
const STARTED = (sha = SHA) => `Claude review started on head ${sha}`;
const COMPLETE = (sha = SHA) => `Claude review complete on head ${sha}`;
const at = (minute, body, association) => e(body, `2026-11-21T18:${String(minute).padStart(2, '0')}:00Z`, association);
const claudeRun = (entries, extra = {}) => evaluate({ labels: ['review-acceptable'], headSha: SHA, entries, ...extra });

test('claude: a start with no completion holds an already accepted head', () => {
  const r = claudeRun([at(1, ok()), at(2, STARTED())]);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /in progress/);
});

test('claude: a start on an older head still holds the PR', () => {
  assert.match(claudeRun([at(1, STARTED(OLD)), at(2, ok())]).description, /in progress/);
});

test('claude: a verdict older than the completion does not pass', () => {
  const r = claudeRun([at(1, STARTED()), at(2, ok()), at(3, COMPLETE())]);
  assert.equal(r.state, 'failure');
  assert.match(r.description, /predates/);
});

test('claude: a verdict after the completion passes, as does one in the same body', () => {
  assert.equal(claudeRun([at(1, STARTED()), at(2, COMPLETE()), at(3, ok())]).state, 'success');
  assert.equal(claudeRun([at(1, STARTED()), at(2, `${COMPLETE()}\n\n${ok()}`)]).state, 'success');
});

test('claude: a second start reopens the hold', () => {
  const r = claudeRun([at(1, STARTED()), at(2, COMPLETE()), at(3, ok()), at(4, STARTED())]);
  assert.match(r.description, /in progress/);
});

test('claude: untrusted, quoted, code and mid-sentence lines do not count', () => {
  for (const body of [quote(STARTED()), '`' + STARTED() + '`', `Post "${STARTED()}" first`, `<!-- ${STARTED()} -->`]) {
    assert.equal(claudeRun([at(1, ok()), at(2, body)]).state, 'success', body);
  }
  assert.equal(claudeRun([at(1, ok()), at(2, STARTED(), 'NONE')]).state, 'success');
});

test('claude: unrenderable HTML can start a hold but cannot complete one', () => {
  const wrap = (s) => `<div hidden>x</div>\n${s}`;
  assert.match(claudeRun([at(1, ok()), at(2, wrap(STARTED()))]).description, /in progress/);
  assert.match(claudeRun([at(1, ok()), at(2, STARTED()), at(3, wrap(COMPLETE()))]).description, /in progress/);
});

test('claude: a carried acceptance older than the completion does not pass', () => {
  const r = claudeRun([at(1, ok(OLD)), at(2, STARTED()), at(3, COMPLETE())], { carry: carryOk() });
  assert.match(r.description, /predates/);
});

test('claude: descriptions fit the 140 char status limit', () => {
  for (const entries of [[at(1, ok()), at(2, STARTED())], [at(1, ok()), at(2, COMPLETE())]]) {
    assert.ok(claudeRun(entries).description.length <= 140);
  }
});
