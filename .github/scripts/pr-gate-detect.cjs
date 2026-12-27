'use strict';
// pr-gate-detect (cultpodcasts/RedditPodcastPoster#1555): decide whether PR gate can skip the
// heavy `build` job (dotnet.yml), and whether a merge-from-main tip that still needs build+test
// can skip the episode-domain coverage gate (~2 min of a second instrumented test pass).
//
// skip_heavy=true when EITHER (#1958) every file in the PR is on the PR-wide non-build allowlist
// (isPrNonBuildPath; any tip shape; an unreadable list never skips), OR ALL of these hold (#1555):
//   1. the PR tip is a chain of PURE merge-from-base commits (see merge-only-tip.cjs);
//   2. the chain sits on top of a first-parent commit whose required check-run `gate` (PR gate
//      workflow, GitHub Actions app) already concluded `success` (that gate built and tested the
//      PR's own code); and
//   3. every file the merged-in base side touched is on the NON-BUILD allowlist below (docs,
//      markdown, .cursor, workflow scripts). A clean absorption of main (including stacked tips
//      that already held some of main's blobs) does not imply the combination compiles (main can
//      rename an API in file B while the PR calls it from file A), and main's own CI covers
//      main's content alone, not PR + main together. So any base-side file that could affect the
//      build or tests means the full build runs.
//
// skip_coverage=true only when (1) and (2) hold, (3) does not (so skip_heavy=false), and the
// merged-in side did not touch the coverage machinery (COVERAGE_MACHINERY_PATTERNS): the tip is
// still merge-from-main only above a green gate, so restore/build/test still run for the PR+main
// combo, but the coverage gate (already green on the PR's own tip) is skipped to cut wall time on
// batch merges. skip_coverage is therefore false whenever skip_heavy=true (no build runs, so the
// output is moot), for feature commits, rebases and non-merge tips, and when main changed the
// coverage script, its baselines or the Build workflow (the prior gate judged the PR against the
// old ones, so the tip must be judged against the new ones).
//
// actionlint and bicep still run on every tip.
// Trust: this runs on `pull_request` from the PR's own merge ref, so a PR author controls these
// scripts and pr-gate.yml. The skip decision is only as strong as "PR gate is required on main"
// (docs/deployment.md § PR gate); it is not a security boundary.
// `github.event.before` is NOT used: it is unreliable on `pull_request`. The first-parent
// chain is walked instead, at most MAX_HOPS commits.
// Fails closed: any other shape, an unverifiable listing or an API error yields
// skip_heavy=false and skip_coverage=false. Outputs: skip_heavy, skip_coverage ('true'|'false'),
// reason.
// Tests: pr-gate-detect.test.cjs.

const { walkMergeOnlyChain } = require('./merge-only-tip.cjs');

const GATE_CHECK_NAME = 'gate';

// Paths that cannot change what the build, tests, coverage gate or unit-test guardrails see.
// Deny first: docs/contracts/** is compared against a generated copy by the build, and the tests read
// docs/episode-language.md (CatalogueLanguageWordListReviewRules). Keep this in step with any test that
// reads a repo file: pr-gate-detect.test.cjs scans the C# sources and fails when one is missed.
const DENY_PATTERNS = [/^docs\/contracts\//, /^docs\/episode-language\.md$/];
const NON_BUILD_PATTERNS = [
  /^docs\//,
  /^\.cursor\//,
  /^\.github\/scripts\//,
  /^\.github\/ISSUE_TEMPLATE\//,
  /\.md$/i,
];

// PR-wide skip (#1958): a PR none of whose files can change what restore/build/test/Pester see skips `build`
// whatever its tip looks like. This is a POSITIVE allowlist (anything unlisted runs the build), wider than
// NON_BUILD_PATTERNS for exactly two areas that the merge-from-main rule above keeps on the full build:
//   - Infrastructure/** (bicep is verified by the `bicep` job, which always runs), EXCEPT the bicep files that C#
//     tests read from disk (QueueTriggerDeclarationRules, ActivityBookingTtlRules): INFRA_READ_BY_TESTS;
//   - .github/workflows/** (verified by the `actionlint` job, which always runs), EXCEPT dotnet.yml (it IS the
//     build) and pr-gate.yml (it is the gate).
// Not allowlisted, so they run the build: any *.cs / *.csproj / *.slnx / *.props / *.targets / global.json /
// nuget.config / *.json / scripts/** (Pester + guardrail inputs) / contracts/** / plans/** and every unknown path.
const INFRA_READ_BY_TESTS = [
  /^Infrastructure\/functions\.bicep$/,
  /^Infrastructure\/cosmos-db\.bicep$/,
  /^Infrastructure\/cosmos-db-diagnostics\.bicep$/,
  /^Infrastructure\/function-application-insights\.bicep$/,
  /^Infrastructure\/log-analytics-workspace-transforms\.bicep$/,
];
const PR_EXTRA_NON_BUILD_PATTERNS = [
  /^Infrastructure\//,
  /^\.github\/workflows\/(?!dotnet\.yml$|pr-gate\.yml$)[^/]+\.ya?ml$/,
];
// Fails closed at this many files: the pulls files API stops at 3000.
const MAX_PR_FILES = 3000;

// The coverage gate's own inputs. A merged-in change here is never judged by the prior green gate
// (which ran the old script/baselines), so the tip must run coverage.
const COVERAGE_MACHINERY_PATTERNS = [
  /^scripts\/coverage-gate\.ps1$/,
  /^plans\/episode-domain-refactor\/coverage-baseline\.json$/,
  /^\.github\/workflows\/dotnet\.yml$/,
];

// True when changing `path` alters how the coverage gate judges the code.
function isCoverageMachineryPath(path) {
  const p = String(path || '');
  return COVERAGE_MACHINERY_PATTERNS.some((re) => re.test(p));
}

// True when changing `path` cannot affect the heavy build.
function isNonBuildPath(path) {
  const p = String(path || '');
  if (!p || DENY_PATTERNS.some((re) => re.test(p))) return false;
  return NON_BUILD_PATTERNS.some((re) => re.test(p));
}

// True when changing `path` cannot affect the heavy build wherever it appears in a PR (#1958).
function isPrNonBuildPath(path) {
  const p = String(path || '');
  if (!p || DENY_PATTERNS.some((re) => re.test(p)) || INFRA_READ_BY_TESTS.some((re) => re.test(p))) return false;
  return NON_BUILD_PATTERNS.some((re) => re.test(p)) || PR_EXTRA_NON_BUILD_PATTERNS.some((re) => re.test(p));
}

// Build-affecting paths across a PR's file list ({ filename, previous_filename? }). A rename counts both
// ends (moving a .cs file into docs/ still changes the build). An empty or malformed list is unknown (fail closed).
function prBuildAffectingPaths(files) {
  if (!Array.isArray(files) || files.length === 0) return ['<unknown paths>'];
  const out = new Set();
  for (const f of files) {
    const names = [f && f.filename, f && f.previous_filename].filter((n) => n !== undefined && n !== null);
    if (!names.length) out.add('<unknown paths>');
    for (const n of names) if (!isPrNonBuildPath(n)) out.add(n);
  }
  return [...out].sort();
}

// Every file the PR changes (base...head), paginated.
async function listPrFiles({ github, owner, repo, number }) {
  return github.paginate(github.rest.pulls.listFiles, { owner, repo, pull_number: number, per_page: 100 });
}

// Paths from the walked hops that are NOT on the allowlist. A hop with no `paths` array is
// unknown, so it counts as build-affecting (fail closed).
function buildAffectingPaths(hops) {
  const out = new Set();
  for (const hop of hops || []) {
    if (!Array.isArray(hop && hop.paths)) { out.add('<unknown paths>'); continue; }
    for (const p of hop.paths) if (!isNonBuildPath(p)) out.add(p);
  }
  return [...out].sort();
}
const GATE_APP_SLUG = 'github-actions';

// True when `sha` has a completed, successful `gate` check-run posted by GitHub Actions.
async function hasGreenGate({ github, owner, repo, sha }) {
  const { data } = await github.rest.checks.listForRef({
    owner, repo, ref: sha, check_name: GATE_CHECK_NAME, filter: 'latest', per_page: 100,
  });
  return ((data && data.check_runs) || []).some((cr) => cr.name === GATE_CHECK_NAME
    && cr.status === 'completed'
    && cr.conclusion === 'success'
    && cr.app && cr.app.slug === GATE_APP_SLUG);
}

// Pure-ish decision; resolves { skip, skipCoverage, reason }.
async function decide({ github, owner, repo, baseRef, headSha, number, walk = walkMergeOnlyChain, green = hasGreenGate, files = listPrFiles }) {
  if (!headSha || !baseRef) {
    return { skip: false, skipCoverage: false, reason: 'pull request head or base unknown' };
  }
  // #1958: no C#/build-affecting file anywhere in the PR (any tip shape). Any error or doubt falls through
  // to the merge-from-base logic below, which itself fails closed to the full build.
  if (number) {
    try {
      const list = await files({ github, owner, repo, number });
      if (Array.isArray(list) && list.length > 0 && list.length < MAX_PR_FILES && prBuildAffectingPaths(list).length === 0) {
        return {
          skip: true,
          skipCoverage: false,
          reason: `no C#/build-affecting file in the PR (${list.length} file${list.length === 1 ? '' : 's'}, all non-build paths)`,
        };
      }
    } catch {
      // fall through: an unreadable file list is never a reason to skip
    }
  }
  let result;
  try {
    result = await walk({
      github, owner, repo, baseRef, headSha,
      classify: async (sha) => ((await green({ github, owner, repo, sha })) ? 'stop' : null),
    });
  } catch (err) {
    return {
      skip: false,
      skipCoverage: false,
      reason: `error while checking the tip: ${err.message || err}`,
    };
  }
  if (result && result.ok) {
    const n = result.hops.length;
    const affecting = buildAffectingPaths(result.hops);
    if (affecting.length) {
      const shown = affecting.slice(0, 3).join(', ');
      const more = affecting.length > 3 ? ` and ${affecting.length - 3} more` : '';
      if (affecting.some(isCoverageMachineryPath)) {
        return {
          skip: false,
          skipCoverage: false,
          reason: `merged-in main changes the coverage gate (${affecting.filter(isCoverageMachineryPath).join(', ')}); full build runs with coverage`,
        };
      }
      return {
        skip: false,
        // Prior gate already covered the PR; this tip only absorbed main. Still build+test the
        // combo, but skip the ~2 min instrumented coverage re-pass.
        skipCoverage: true,
        reason: `merged-in main changes build-affecting files (${shown}${more}); full build runs, coverage skipped`,
      };
    }
    return {
      skip: true,
      // No build runs at all, so there is no coverage pass to skip: report "not skipped".
      skipCoverage: false,
      reason: `merge-from-base only (${n} commit${n === 1 ? '' : 's'}, non-build files only) above ${String(result.anchor).slice(0, 7)} with a green gate`,
    };
  }
  return {
    skip: false,
    skipCoverage: false,
    reason: (result && result.reason) || 'tip is not merge-from-base only',
  };
}

async function run({ github, context, core, walk, green, files }) {
  const pr = context.payload && context.payload.pull_request;
  const { owner, repo } = context.repo;
  const { skip, skipCoverage, reason } = pr
    ? await decide({ github, owner, repo, baseRef: pr.base && pr.base.ref, headSha: pr.head && pr.head.sha, number: pr.number, walk, green, files })
    : { skip: false, skipCoverage: false, reason: 'not a pull_request event' };
  core.setOutput('skip_heavy', skip ? 'true' : 'false');
  core.setOutput('skip_coverage', skipCoverage ? 'true' : 'false');
  core.setOutput('reason', reason);
  core.info(`PR gate detect: skip_heavy=${skip} skip_coverage=${skipCoverage} (${reason})`);
  if (core.summary) {
    await core.summary
      .addRaw(
        `PR gate detect: heavy build **${skip ? 'skipped' : 'runs'}**${skip ? '' : `, coverage **${skipCoverage ? 'skipped' : 'runs'}**`} (${reason})\n`,
      )
      .write();
  }
  return { skip, skipCoverage, reason };
}

module.exports = {
  GATE_CHECK_NAME, GATE_APP_SLUG, isNonBuildPath, isPrNonBuildPath, prBuildAffectingPaths, listPrFiles, INFRA_READ_BY_TESTS, isCoverageMachineryPath, buildAffectingPaths, hasGreenGate, decide, run,
};
