'use strict';
// merge-only-tip (cultpodcasts/RedditPodcastPoster#1555): decide whether a PR tip is a PURE
// merge-from-base commit, i.e. someone merged the base branch (main) into the PR branch and
// added nothing else. Used by review-gate (carry an acceptable review across the merge) and
// by RPP's PR gate (skip the heavy build when the previous tip was already green).
//
// A hop is a commit M that passes ALL of:
//   1. exactly two parents: P1 (the PR side) and P2 (the base side), in that order (GitHub's
//      "Update branch" button and `git merge origin/main` both put the PR branch first);
//   2. P2 is on the base branch (compare base...P2 is `behind` or `identical`);
//   3. the merge delta (P1..M) is a subset of the base side (merge-base..P2): every newly
//      introduced file key (status, path, blob) appears on the base side. Extras or tampered
//      blobs fail (evil merge). A subset (not exact equality) allows stacked / cherry-pick
//      tips that already held some of main's blobs before the merge;
//   4. the tip honours main on every base-touched path: compare P2..M must not touch any path
//      the base side changed (auto-merged divergent hunks and dropped main changes fail);
//   5. no compare listing was truncated (GitHub returns at most 300 files per compare, on
//      page 1 only, and does not page them), so a hidden file can never ride along.
// Filename overlap between PR and base sides is allowed when (3) and (4) hold — that is how
// stacked PRs sync main without a human re-mark.
// Known residual: compare entries carry no file mode or type, so a merge that only flips a mode
// (100644 -> 100755) or swaps a file for a symlink with the SAME blob, on a file the base side also
// changed, has an identical key and passes. Blob content is still verified. Accepted: closing it
// needs a tree read per hop (git.getTree, comparing mode as well as sha) and would complicate the mirror.
// OWN-DIFF CARRY (cultpodcasts/RedditPodcastPoster#2004), opt-in via `allowOwnDiff` (review-gate
// only; the PR gate's build-skip keeps the strict rules above, because a combined edit to the
// same C# file was never built). When (3) or (4) fails, e.g. because main and the PR both edited
// the same path, a hop may still carry if the PR's OWN DIFF is unchanged by the merge:
//   before = compare P2...P1  (merge-base(P1,P2)..P1: only what the PR itself contributes, as
//                              the reviewer saw it; main's side is excluded by the merge base)
//   after  = compare P2...M   (M contains P2, so this is M against current main: exactly what
//                              the merge result still carries on top of main)
// The hop carries only when every file of before and after matches by (status, path, previous
// path) and by the WHOLE patch text: added/removed lines AND context lines, in order, with only
// the '@@ -a,b +c,d @@' offset numbers blanked (lines compared byte for byte, CR kept). Why this is
// sound: M differs from main (P2) ONLY in the files and hunks of after, so equal text means M is
// main plus the PR's reviewed edits with the same surrounding code: no extra file, no altered,
// added or dropped PR line, no reverted main hunk, and no PR line reordered against the code
// around it (a conflict resolved with the PR line before or after main's new line changes the
// context, so it does not carry). It FAILS CLOSED when a resolution changes anything of that, when
// a file has no patch (binary, too large, mode only) or its +/- counts disagree with its
// additions/deletions (clipped), when any listing reaches 300 files, and on any API error.
// TRADE-OFF: a base change within the 3 context lines of a PR hunk changes that hunk's context, so
// it needs a re-review (fail closed); main edits away from every PR hunk still carry.
// RESIDUALS (accepted): a PR line moved between two places with identical surrounding context
// (repeated blocks) would pass; a mode-only or symlink swap on a file in the own diff keeps the
// existing residual (compare entries carry no mode).
// In allowOwnDiff mode the strict path also rejects a merge that silently DROPS a PR change on a
// path main changed too (result = main's blob; the strict rules cannot see that), unless the PR's
// own listing is truncated, where it keeps the strict-only behaviour so large PRs still carry.
// API calls per hop: 1 getCommit + 4 compares, plus 1 compare for the own diff when allowOwnDiff
// is set: at most 6 per hop and 60 for a 10 hop chain (classify calls are the caller's).
// A chain is a run of such hops following FIRST parents, at most MAX_HOPS long, ending at a
// commit the caller classifies as an anchor (a reviewed or already-green commit).
// Everything fails closed: an unexpected shape or an API error is "not merge-only".
// Pure helpers are exported for tests; the API calls are injected via `github` (octokit).
// Mirrored byte-identical across RedditPodcastPoster, Api and website. Tests: merge-only-tip.test.cjs.

const MAX_HOPS = 10;
// GitHub returns at most 300 files for a compare, on page 1 only: `per_page` and `page` page the
// commits list, never `files` (page 2 onwards come back with no files). A listing of 300 may
// therefore be clipped, so it counts as truncated.
const COMPARE_FILE_CAP = 300;
const SHA_RE = /^[0-9a-f]{40}$/i;
const BASE_ANCESTOR_STATUSES = new Set(['behind', 'identical']);

function notMergeOnly(reason) {
  return { ok: false, reason };
}

// Every path a compare entry touches (a rename touches both names).
function touchedPaths(files) {
  const out = new Set();
  for (const f of files || []) {
    out.add(f.filename);
    if (f.previous_filename) out.add(f.previous_filename);
  }
  return out;
}

function filesOverlap(prFiles, baseFiles) {
  const pr = touchedPaths(prFiles);
  for (const p of touchedPaths(baseFiles)) {
    if (pr.has(p)) return true;
  }
  return false;
}

// Canonical, order-independent description of what a diff does to each file.
function fileKeys(files) {
  return (files || [])
    .map((f) => `${f.status}|${f.filename}|${f.previous_filename || ''}|${f.sha || ''}`)
    .sort();
}

// True when the merge delta is exactly the base side: nothing added, dropped or altered.
function deltaMatchesBaseSide(deltaFiles, baseFiles) {
  const a = fileKeys(deltaFiles);
  const b = fileKeys(baseFiles);
  return a.length === b.length && a.every((k, i) => k === b[i]);
}

// True when every delta file key appears on the base side (evil extras / tampered blobs fail;
// a proper subset is allowed when the PR tip already held some of main's content).
function deltaSubsetOfBaseSide(deltaFiles, baseFiles) {
  const base = new Set(fileKeys(baseFiles));
  return fileKeys(deltaFiles).every((k) => base.has(k));
}

// What a compare file contributes to the own diff: its shape plus the whole patch (context lines
// included, hunk offsets blanked). null when the entry cannot be verified: no
// patch (binary, too large, mode only) unless it is a pure rename or copy (no changes), which is
// keyed by its blob.
function ownDiffKey(f) {
  const head = `${f.status}|${f.filename}|${f.previous_filename || ''}`;
  if (typeof f.patch === 'string' && f.patch.length > 0) {
    const lines = f.patch.split('\n');
    // A clipped patch can never pass: its +/- counts must match the listing's own totals.
    if (Number.isInteger(f.additions) && Number.isInteger(f.deletions)) {
      const plus = lines.filter((l) => l.startsWith('+')).length;
      const minus = lines.filter((l) => l.startsWith('-')).length;
      if (plus !== f.additions || minus !== f.deletions) return null;
    }
    // The whole patch, context included, with only the hunk offsets blanked (kept: the text after
    // the second '@@', GitHub's enclosing-function heading). Lines are compared as they are (CR kept).
    return `${head}|${lines.map((l) => l.replace(/^@@ [^@]*@@/, '@@')).join('\n')}`;
  }
  if ((f.status === 'renamed' || f.status === 'copied') && f.changes === 0) return `${head}|blob:${f.sha || ''}`;
  return null;
}

// { equal: true } when both listings describe the same own diff, else { equal: false, reason }.
function ownDiffEqual(beforeFiles, afterFiles) {
  const keys = (files) => {
    const out = [];
    for (const f of files || []) {
      const k = ownDiffKey(f);
      if (k === null) return { missing: f.filename };
      out.push(k);
    }
    return { out: out.sort() };
  };
  const b = keys(beforeFiles);
  const a = keys(afterFiles);
  const missing = b.missing || a.missing;
  if (missing) return { equal: false, reason: `patch unavailable for ${missing}` };
  if (b.out.length !== a.out.length || !b.out.every((k, i) => k === a.out[i])) {
    return { equal: false, reason: 'PR-side lines differ after the merge' };
  }
  return { equal: true };
}

// All files of a compare, or `truncated: true` when the listing may be incomplete: it reached
// GitHub's 300 file cap (a single request, since files are not paged), or it has no files array
// although the compare is not `identical`. Fails closed: an unknown listing is never complete.
async function listCompareFiles(github, owner, repo, basehead) {
  const { data } = await github.rest.repos.compareCommitsWithBasehead({ owner, repo, basehead });
  if (!data || !Array.isArray(data.files)) {
    return { files: [], truncated: !(data && data.status === 'identical') };
  }
  return { files: data.files, truncated: data.files.length >= COMPARE_FILE_CAP };
}

// Assess one merge commit. Resolves { ok: true, firstParent, secondParent, files } or
// { ok: false, reason }. Throws on API errors (callers fail closed).
async function assessMergeOnlyHop({ github, owner, repo, baseRef, sha, allowOwnDiff = false }) {
  if (!SHA_RE.test(String(sha || ''))) return notMergeOnly('invalid commit SHA');
  if (!baseRef) return notMergeOnly('base ref unknown');
  const { data: commit } = await github.rest.git.getCommit({ owner, repo, commit_sha: sha });
  const parents = ((commit && commit.parents) || []).map((p) => p.sha);
  if (parents.length !== 2 || !parents.every((p) => SHA_RE.test(String(p || '')))) {
    return notMergeOnly('not a two-parent merge commit');
  }
  const [first, second] = parents;

  const { data: onBase } = await github.rest.repos.compareCommitsWithBasehead({
    owner, repo, basehead: `${baseRef}...${second}`, per_page: 1,
  });
  if (!onBase || !BASE_ANCESTOR_STATUSES.has(onBase.status)) {
    return notMergeOnly(`second parent is not on ${baseRef}`);
  }

  const baseSide = await listCompareFiles(github, owner, repo, `${first}...${second}`);
  const delta = await listCompareFiles(github, owner, repo, `${first}...${sha}`);
  const tipVsBase = await listCompareFiles(github, owner, repo, `${second}...${sha}`);
  if (baseSide.truncated || delta.truncated || tipVsBase.truncated) {
    return notMergeOnly('file listing truncated; cannot verify the merge');
  }
  const result = {
    ok: true, firstParent: first, secondParent: second, files: delta.files.length,
    paths: [...touchedPaths(delta.files)].sort(),
  };
  let strictReason = null;
  if (!deltaSubsetOfBaseSide(delta.files, baseSide.files)) {
    strictReason = 'merge changes differ from the base side';
  } else if (filesOverlap(tipVsBase.files, baseSide.files)) {
    strictReason = 'tip diverged from base on a main-touched file';
  }
  if (!allowOwnDiff) return strictReason === null ? result : notMergeOnly(strictReason);

  // Own-diff mode (#2004): see the header. before = P2...P1, after = P2...M (tipVsBase).
  const own = await listCompareFiles(github, owner, repo, `${second}...${first}`);
  if (strictReason === null) {
    // Strict rules passed. They cannot see a merge that silently DROPS a PR change on a path main
    // also changed (the result is then main's own blob, so the delta looks like main's side). A
    // PR path that vanished from the diff against main is only legitimate when the tip kept the
    // PR's blob (the delta has no entry for it: both sides made the same change). A truncated
    // own listing cannot be checked, so a very large PR keeps the strict-only behaviour.
    if (own.truncated) return result;
    const afterPaths = touchedPaths(tipVsBase.files);
    const deltaPaths = touchedPaths(delta.files);
    const dropped = [...touchedPaths(own.files)].filter((p) => !afterPaths.has(p) && deltaPaths.has(p));
    if (dropped.length > 0) return notMergeOnly(`merge dropped the PR's own change on ${dropped.sort()[0]}`);
    return result;
  }
  if (own.truncated) return notMergeOnly('file listing truncated; cannot verify the merge');
  const eq = ownDiffEqual(own.files, tipVsBase.files);
  if (!eq.equal) return notMergeOnly(`${strictReason}; merge also changed the PR's own diff (${eq.reason})`);
  return { ...result, viaOwnDiff: true };
}

// Walk first-parent merge-only hops from headSha until `classify(sha)` returns 'stop'
// (an anchor to carry from) or 'block' (an anchor that must not be carried). classify may be
// sync or async and is only called for commits after at least one hop. Resolves
// { ok: true, anchor, hops } or { ok: false, reason, hops, apiError?, blocked? }.
async function walkMergeOnlyChain({ github, owner, repo, baseRef, headSha, classify, maxHops = MAX_HOPS, allowOwnDiff = false }) {
  const hops = [];
  let current = headSha;
  for (let i = 0; i < maxHops; i++) {
    let hop;
    try {
      hop = await assessMergeOnlyHop({ github, owner, repo, baseRef, sha: current, allowOwnDiff });
    } catch (err) {
      return { ok: false, apiError: true, reason: `API error while checking merge-only tip: ${err.message || err}`, hops };
    }
    if (!hop.ok) return { ok: false, reason: hop.reason, hops };
    hops.push({ sha: current, firstParent: hop.firstParent, secondParent: hop.secondParent, paths: hop.paths, viaOwnDiff: hop.viaOwnDiff === true });
    current = hop.firstParent;
    let verdict;
    try {
      verdict = await classify(current);
    } catch (err) {
      return { ok: false, apiError: true, reason: `API error while classifying ${current.slice(0, 7)}: ${err.message || err}`, hops };
    }
    if (verdict === 'stop') return { ok: true, anchor: current, hops };
    if (verdict === 'block') return { ok: false, blocked: true, anchor: current, reason: `blocked at ${current.slice(0, 7)}`, hops };
  }
  return { ok: false, reason: `no anchor within ${maxHops} merge-from-base commits`, hops };
}

module.exports = {
  MAX_HOPS, COMPARE_FILE_CAP, touchedPaths, filesOverlap, fileKeys,
  deltaMatchesBaseSide, deltaSubsetOfBaseSide, ownDiffKey, ownDiffEqual, listCompareFiles, assessMergeOnlyHop, walkMergeOnlyChain,
};
