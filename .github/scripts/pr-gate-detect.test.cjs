'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const d = require('./pr-gate-detect.cjs');

const HEAD = 'a'.repeat(40);
const PRIOR = 'b'.repeat(40);

const checkRun = (over = {}) => ({ name: 'gate', status: 'completed', conclusion: 'success', app: { slug: 'github-actions' }, ...over });
const githubWith = (runsBySha, fail) => ({
  rest: {
    checks: {
      listForRef: async ({ ref, check_name }) => {
        if (fail) throw new Error('checks 500');
        assert.equal(check_name, 'gate');
        return { data: { check_runs: runsBySha[ref] || [] } };
      },
    },
  },
});

test('hasGreenGate: a completed successful gate check-run from GitHub Actions is green', async () => {
  const github = githubWith({ [PRIOR]: [checkRun()] });
  assert.equal(await d.hasGreenGate({ github, owner: 'o', repo: 'r', sha: PRIOR }), true);
});

test('hasGreenGate: failed, cancelled, skipped, running, foreign-app or differently named runs are not green', async () => {
  for (const over of [
    { conclusion: 'failure' }, { conclusion: 'cancelled' }, { conclusion: 'skipped' },
    { conclusion: null, status: 'in_progress' }, { app: { slug: 'some-other-app' } }, { app: null }, { name: 'build' },
  ]) {
    const github = githubWith({ [PRIOR]: [checkRun(over)] });
    assert.equal(await d.hasGreenGate({ github, owner: 'o', repo: 'r', sha: PRIOR }), false, JSON.stringify(over));
  }
  assert.equal(await d.hasGreenGate({ github: githubWith({}), owner: 'o', repo: 'r', sha: PRIOR }), false);
});

const base = { owner: 'o', repo: 'r', baseRef: 'main', headSha: HEAD };

test('decide: merge-only tip above a green gate skips the heavy build', async () => {
  let classify;
  const walk = async (a) => { classify = a.classify; return { ok: true, anchor: PRIOR, hops: [{ paths: ['docs/a.md'] }, { paths: [] }] }; };
  const github = githubWith({ [PRIOR]: [checkRun()] });
  const r = await d.decide({ ...base, github, walk });
  assert.equal(r.skip, true);
  assert.equal(r.skipCoverage, false, 'no build runs, so there is no coverage pass to skip');
  assert.match(r.reason, /merge-from-base only \(2 commits, non-build files only\) above bbbbbbb with a green gate/);
  assert.equal(await classify(PRIOR), 'stop');
  assert.equal(await classify(HEAD), null);
});

test('decide: a merge-only tip whose chain never reaches a green gate runs the full build', async () => {
  const walk = async () => ({ ok: false, reason: 'no anchor within 10 merge-from-base commits', hops: [] });
  const r = await d.decide({ ...base, github: githubWith({}), walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, false);
  assert.match(r.reason, /no anchor/);
});

test('decide: a feature commit, rebase, evil merge or overlap runs the full build with coverage', async () => {
  for (const reason of ['not a two-parent merge commit', 'merge changes differ from the base side', 'tip diverged from base on a main-touched file']) {
    const walk = async () => ({ ok: false, reason, hops: [] });
    const r = await d.decide({ ...base, github: githubWith({}), walk });
    assert.equal(r.skip, false);
    assert.equal(r.skipCoverage, false);
    assert.equal(r.reason, reason);
  }
});

test('isNonBuildPath: docs, markdown, .cursor and workflow scripts are non-build; code, workflows and contracts are not', () => {
  for (const p of ['docs/deployment.md', 'docs/adr/0001.txt', 'README.md', 'Cloud/Api/architecture.md', 'AGENTS.md', '.cursor/rules/x.mdc',
    '.github/scripts/review-gate.cjs', '.github/ISSUE_TEMPLATE/bug.yml']) {
    assert.equal(d.isNonBuildPath(p), true, p);
  }
  for (const p of ['Cloud/Api/Program.cs', 'RedditPodcastPoster.slnx', 'Directory.Packages.props', 'scripts/assert-slnf.ps1',
    '.github/workflows/dotnet.yml', '.github/workflows/pr-gate.yml', 'docs/contracts/streaming-submit.json',
    'docs/contracts/notes.md', 'contracts/package.json', 'Infrastructure/main.bicep', '', undefined, null]) {
    assert.equal(d.isNonBuildPath(p), false, String(p));
  }
});

test('buildAffectingPaths: lists only non-allowlisted paths, and a hop without paths is unknown (fail closed)', () => {
  assert.deepEqual(d.buildAffectingPaths([]), []);
  assert.deepEqual(d.buildAffectingPaths([{ paths: ['docs/a.md', 'src/b.cs'] }, { paths: ['src/b.cs', 'a.csproj'] }]), ['a.csproj', 'src/b.cs']);
  assert.deepEqual(d.buildAffectingPaths([{ paths: [] }, {}]), ['<unknown paths>']);
});

test('decide: a merge-only tip above a green gate whose merged-in main touches code runs build+test but skips coverage', async () => {
  const walk = async () => ({ ok: true, anchor: PRIOR, hops: [{ paths: ['docs/a.md', 'Cloud/Api/Foo.cs'] }] });
  const r = await d.decide({ ...base, github: githubWith({}), walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, true);
  assert.match(r.reason, /build-affecting files \(Cloud\/Api\/Foo\.cs\).*coverage skipped/);
});

test('decide: any hop in the chain touching a build file runs build+test, skips coverage; a long list is summarised', async () => {
  const walk = async () => ({ ok: true, anchor: PRIOR, hops: [{ paths: ['docs/a.md'] }, { paths: ['a.cs', 'b.cs', 'c.cs', 'd.cs'] }] });
  const r = await d.decide({ ...base, github: githubWith({}), walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, true);
  assert.match(r.reason, /\(a\.cs, b\.cs, c\.cs and 1 more\).*coverage skipped/);
});

test('isCoverageMachineryPath: the coverage script, its baseline JSON and dotnet.yml are coverage machinery; other build files are not', () => {
  for (const p of ['scripts/coverage-gate.ps1', 'plans/episode-domain-refactor/coverage-baseline.json', '.github/workflows/dotnet.yml']) {
    assert.equal(d.isCoverageMachineryPath(p), true, p);
  }
  for (const p of ['scripts/assert-slnf.ps1', 'Cloud/Api/Foo.cs', '.github/workflows/pr-gate.yml', 'plans/episode-domain-refactor/README.md', '', undefined, null]) {
    assert.equal(d.isCoverageMachineryPath(p), false, String(p));
  }
});

test('decide: merged-in main that changes the coverage script, baseline or Build workflow still runs coverage', async () => {
  for (const machinery of ['scripts/coverage-gate.ps1', 'plans/episode-domain-refactor/coverage-baseline.json', '.github/workflows/dotnet.yml']) {
    const walk = async () => ({ ok: true, anchor: PRIOR, hops: [{ paths: ['Cloud/Api/Foo.cs'] }, { paths: [machinery] }] });
    const r = await d.decide({ ...base, github: githubWith({}), walk });
    assert.equal(r.skip, false, machinery);
    assert.equal(r.skipCoverage, false, machinery);
    assert.match(r.reason, /changes the coverage gate/, machinery);
    assert.ok(r.reason.includes(machinery), machinery);
  }
});

test('decide: an empty merge (no files) above a green gate still skips', async () => {
  const walk = async () => ({ ok: true, anchor: PRIOR, hops: [{ paths: [] }] });
  const r = await d.decide({ ...base, github: githubWith({}), walk });
  assert.equal(r.skip, true);
  assert.equal(r.skipCoverage, false);
});
test('decide: a failing, cancelled or missing prior gate (real classify) runs the full build with coverage', async () => {
  // Walk that asks classify about the prior commit, as the real walker does after one hop.
  const walk = async (a) => ((await a.classify(PRIOR)) === 'stop'
    ? { ok: true, anchor: PRIOR, hops: [{ paths: ['README.md'] }] }
    : { ok: false, reason: 'no anchor within 10 merge-from-base commits', hops: [] });
  for (const runs of [[], [checkRun({ conclusion: 'failure' })], [checkRun({ conclusion: 'cancelled' })]]) {
    const r = await d.decide({ ...base, github: githubWith({ [PRIOR]: runs }), walk });
    assert.equal(r.skip, false);
    assert.equal(r.skipCoverage, false);
  }
  const green = await d.decide({ ...base, github: githubWith({ [PRIOR]: [checkRun()] }), walk });
  assert.equal(green.skip, true);
  assert.equal(green.skipCoverage, false);
});

test('decide: an API error from the checks lookup fails closed (full build with coverage)', async () => {
  const walk = async (a) => ((await a.classify(PRIOR)) === 'stop' ? { ok: true, anchor: PRIOR, hops: [{ paths: [] }] } : { ok: false, reason: 'x', hops: [] });
  const r = await d.decide({ ...base, github: githubWith({}, true), walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, false);
  assert.match(r.reason, /checks 500/);
});

test('decide: a walk that throws fails closed (full build with coverage)', async () => {
  const r = await d.decide({ ...base, github: githubWith({}), walk: async () => { throw new Error('boom'); } });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, false);
  assert.match(r.reason, /boom/);
});

test('decide: a walk that reports an API error fails closed (full build with coverage)', async () => {
  const walk = async () => ({ ok: false, apiError: true, reason: 'API error while checking merge-only tip: 502', hops: [] });
  const r = await d.decide({ ...base, github: githubWith({}), walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, false);
});

test('decide: unknown head or base runs the full build with coverage', async () => {
  const walk = async () => { throw new Error('walk must not run'); };
  const noHead = await d.decide({ ...base, headSha: undefined, github: githubWith({}), walk });
  const noBase = await d.decide({ ...base, baseRef: undefined, github: githubWith({}), walk });
  assert.equal(noHead.skip, false);
  assert.equal(noHead.skipCoverage, false);
  assert.equal(noBase.skip, false);
  assert.equal(noBase.skipCoverage, false);
});

function fakeCore() {
  const outputs = {};
  return { outputs, setOutput: (k, v) => { outputs[k] = v; }, info() {} };
}
const prCtx = () => ({ repo: { owner: 'o', repo: 'r' }, payload: { pull_request: { base: { ref: 'main' }, head: { sha: HEAD } } } });

test('run: publishes skip_heavy=true and a reason for a green-gate merge-only tip', async () => {
  const core = fakeCore();
  let seen;
  const walk = async (a) => { seen = a; return { ok: true, anchor: PRIOR, hops: [{ paths: ['README.md'] }] }; };
  const r = await d.run({ github: githubWith({}), context: prCtx(), core, walk });
  assert.equal(r.skip, true);
  assert.equal(r.skipCoverage, false);
  assert.equal(core.outputs.skip_heavy, 'true');
  assert.equal(core.outputs.skip_coverage, 'false');
  assert.match(core.outputs.reason, /merge-from-base only \(1 commit, non-build files only\)/);
  assert.equal(seen.headSha, HEAD);
  assert.equal(seen.baseRef, 'main');
});

test('run: publishes skip_heavy=false and skip_coverage=true when merge-only tip absorbed build-affecting main', async () => {
  const core = fakeCore();
  const walk = async () => ({ ok: true, anchor: PRIOR, hops: [{ paths: ['Cloud/Api/Foo.cs'] }] });
  const r = await d.run({ github: githubWith({}), context: prCtx(), core, walk });
  assert.equal(r.skip, false);
  assert.equal(r.skipCoverage, true);
  assert.equal(core.outputs.skip_heavy, 'false');
  assert.equal(core.outputs.skip_coverage, 'true');
});

test('run: publishes skip_heavy=false and skip_coverage=false when the tip is not merge-only', async () => {
  const core = fakeCore();
  const walk = async () => ({ ok: false, reason: 'not a two-parent merge commit', hops: [] });
  await d.run({ github: githubWith({}), context: prCtx(), core, walk });
  assert.equal(core.outputs.skip_heavy, 'false');
  assert.equal(core.outputs.skip_coverage, 'false');
});

test('run: a non pull_request event publishes skip_heavy=false and skip_coverage=false', async () => {
  const core = fakeCore();
  await d.run({ github: githubWith({}), context: { repo: { owner: 'o', repo: 'r' }, payload: {} }, core });
  assert.equal(core.outputs.skip_heavy, 'false');
  assert.equal(core.outputs.skip_coverage, 'false');
});

// Static guards on the workflow wiring so the fail-closed contract can't regress.
const workflow = fs.readFileSync(path.join(__dirname, '..', 'workflows', 'pr-gate.yml'), 'utf8').replace(/\r\n/g, '\n');
const code = workflow.split('\n').filter((l) => !/^\s*#/.test(l)).join('\n');

test('workflow: build needs detect and is skipped only when skip_heavy is exactly true', () => {
  assert.match(code, /^  build:\s*\n    needs: detect\s*\n    if: .*needs\.detect\.outputs\.skip_heavy != 'true'/m);
  // `!cancelled()` is what lets a FAILED detect still run the full build (fail closed).
  assert.match(code, /^  build:\s*\n    needs: detect\s*\n    if: \$\{\{ !cancelled\(\) && needs\.detect\.outputs\.skip_heavy != 'true' \}\}/m);
});

test('workflow: build passes skip_coverage from detect into the reusable Build workflow', () => {
  assert.match(code, /skip_heavy: \$\{\{ steps\.detect\.outputs\.skip_heavy \}\}/);
  assert.match(code, /skip_coverage: \$\{\{ steps\.detect\.outputs\.skip_coverage \}\}/);
  assert.match(
    code,
    /uses: \.\/\.github\/workflows\/dotnet\.yml\s*\n\s*with:\s*\n\s*skip_coverage: \$\{\{ needs\.detect\.outputs\.skip_coverage == 'true' \}\}/,
  );
});

// dotnet.yml is the single place that decides whether feature tips lose coverage. Unset (push,
// pull_request on other bases, a failed detect) must run coverage, so the input needs default
// false and the step must only be skipped on an explicit boolean true.
const dotnetWorkflow = fs.readFileSync(path.join(__dirname, '..', 'workflows', 'dotnet.yml'), 'utf8').replace(/\r\n/g, '\n');
const dotnetCode = dotnetWorkflow.split('\n').filter((l) => !/^\s*#/.test(l)).join('\n');

test('workflow: dotnet.yml declares skip_coverage as an optional workflow_call boolean defaulting to false', () => {
  assert.match(
    dotnetCode,
    /^  workflow_call:\s*\n    inputs:\s*\n      skip_coverage:\s*\n(?:        description: .*\n)?        type: boolean\s*\n        required: false\s*\n        default: false\s*$/m,
  );
});

test('workflow: dotnet.yml skips the coverage gate step only when skip_coverage is exactly boolean true', () => {
  assert.match(
    dotnetCode,
    /- name: Episode domain coverage gate\s*\n      if: \$\{\{ inputs\.skip_coverage != true \}\}\s*\n      shell: pwsh\s*\n      run: \.\/scripts\/coverage-gate\.ps1/,
  );
  // No other step may be gated on skip_coverage: only the coverage pass is skippable.
  assert.equal([...dotnetCode.matchAll(/inputs\.skip_coverage/g)].length, 1);
});

test('workflow: gate waits for detect and accepts a skipped build only when skip_heavy=true', () => {
  assert.match(code, /needs: \[ detect, build, actionlint, bicep, scripts \]/);
  assert.match(code, /SKIP_HEAVY: \$\{\{ needs\.detect\.outputs\.skip_heavy \}\}/);
  assert.match(code, /DETECT_RESULT: \$\{\{ needs\.detect\.result \}\}/);
  // The verdict logic is unit tested in pr-gate-verdict.test.cjs; the workflow must call it, not re-implement it.
  assert.match(code, /run: node \.github\/scripts\/pr-gate-verdict\.cjs/);
});

test('workflow: actionlint and bicep never depend on detect, so they run on every tip', () => {
  const section = (name) => code.slice(code.indexOf(`\n  ${name}:`)).split(/\n  [a-z]+:\n/)[0];
  assert.doesNotMatch(section('actionlint'), /needs:/);
  assert.doesNotMatch(section('bicep'), /needs:/);
});

test('workflow: detect has read-only checks permission and SHA-pinned actions', () => {
  assert.match(code, /^  detect:[\s\S]*?permissions:\s*\n      contents: read\s*\n      checks: read/m);
  const uses = [...code.matchAll(/^\s*(?:-\s+)?uses:\s*(\S+)/gm)].map((m) => m[1]).filter((u) => !u.startsWith('./'));
  assert.ok(uses.length >= 3);
  for (const u of uses) assert.match(u, /@[0-9a-f]{40}$/, u);
});

// ---- PR-wide skip (#1958): no C#/build-affecting file anywhere in the PR ----

const prFiles = (...names) => names.map((filename) => (typeof filename === 'string' ? { filename } : filename));
const neverWalk = async () => { throw new Error('walk must not be needed'); };

test('isPrNonBuildPath: docs, markdown, bicep (except test-read), other workflows and workflow scripts are non-build', () => {
  for (const p of ['docs/a.md', 'docs/adr/0001.txt', 'README.md', '.cursor/rules/x.mdc', '.github/scripts/pr-gate-detect.cjs',
    'Infrastructure/function-storage.bicep', 'Infrastructure/functions.bicepparam', 'Infrastructure/functions-budget-subscription.bicep',
    '.github/workflows/deploy.yml', '.github/workflows/review-gate.yml', '.github/workflows/new-thing.yaml']) {
    assert.equal(d.isPrNonBuildPath(p), true, p);
  }
});

test('isPrNonBuildPath: C#, projects, props, scripts, contracts, the build and gate workflows, test-read files and unknown paths run the build', () => {
  for (const p of ['Cloud/Api/Program.cs', 'X/X.csproj', 'RedditPodcastPoster.slnx', 'Directory.Build.props', 'Directory.Build.targets',
    'Directory.Packages.props', 'global.json', 'nuget.config', 'NuGet.Config', '.editorconfig', 'scripts/assert-slnf.ps1', 'scripts/tests/x.Tests.ps1',
    'contracts/package.json', 'plans/episode-domain-refactor/coverage-baseline.json', 'docs/contracts/streaming-submit-contract.json',
    'docs/episode-language.md', 'Infrastructure/functions.bicep', 'Infrastructure/cosmos-db.bicep',
    'Infrastructure/function-application-insights.bicep',
    '.github/workflows/dotnet.yml', '.github/workflows/pr-gate.yml', '.github/workflows/sub/x.yml', 'Console-Apps/X/appsettings.json',
    'Cloud/Api/host.json', 'unknown.bin', '', undefined, null]) {
    assert.equal(d.isPrNonBuildPath(p), false, String(p));
  }
});

test('prBuildAffectingPaths: a rename counts both ends; an empty or malformed list is unknown (fail closed)', () => {
  assert.deepEqual(d.prBuildAffectingPaths(prFiles('docs/a.md', 'Infrastructure/x.bicep')), []);
  assert.deepEqual(d.prBuildAffectingPaths(prFiles({ filename: 'docs/Foo.md', previous_filename: 'Cloud/Foo.cs' })), ['Cloud/Foo.cs']);
  for (const bad of [[], null, undefined, 'x', [{}], [null]]) {
    assert.deepEqual(d.prBuildAffectingPaths(bad), ['<unknown paths>'], JSON.stringify(bad));
  }
});

test('decide: a docs-only, bicep-only or workflow-only PR skips the heavy build whatever its tip looks like', async () => {
  for (const names of [['docs/a.md'], ['Infrastructure/function-storage.bicep', 'docs/post-migration/cost-analysis.md'],
    ['.github/workflows/review-gate.yml', '.github/scripts/review-gate.cjs']]) {
    const r = await d.decide({ ...base, number: 7, github: {}, walk: neverWalk, files: async () => prFiles(...names) });
    assert.equal(r.skip, true, names.join());
    assert.equal(r.skipCoverage, false);
    assert.match(r.reason, /no C#\/build-affecting file in the PR/);
  }
});

test('decide: a PR touching C#, a project, a test-read bicep, dotnet.yml or pr-gate.yml does not take the PR-wide skip', async () => {
  for (const names of [['docs/a.md', 'Cloud/Api/Program.cs'], ['X/X.csproj'], ['Infrastructure/cosmos-db.bicep'], ['Infrastructure/functions.bicep', 'docs/a.md'],
    ['.github/workflows/dotnet.yml'], ['.github/workflows/pr-gate.yml'], ['scripts/x.ps1'], ['global.json']]) {
    const walk = async () => ({ ok: false, reason: 'not a two-parent merge commit', hops: [] });
    const r = await d.decide({ ...base, number: 7, github: githubWith({}), walk, files: async () => prFiles(...names) });
    assert.equal(r.skip, false, names.join());
    assert.equal(r.reason, 'not a two-parent merge commit');
  }
});

test('decide: an unreadable, empty or capped file list never skips (falls back to the merge-from-base logic)', async () => {
  const walk = async () => ({ ok: false, reason: 'fallback', hops: [] });
  const capped = Array.from({ length: 3000 }, (_, i) => ({ filename: `docs/${i}.md` }));
  for (const files of [async () => { throw new Error('403'); }, async () => [], async () => null, async () => capped]) {
    const r = await d.decide({ ...base, number: 7, github: githubWith({}), walk, files });
    assert.equal(r.skip, false);
    assert.equal(r.reason, 'fallback');
  }
});

test('decide: without a PR number the PR-wide check is not attempted', async () => {
  const walk = async () => ({ ok: false, reason: 'fallback', hops: [] });
  const r = await d.decide({ ...base, github: githubWith({}), walk, files: async () => { throw new Error('must not be called'); } });
  assert.equal(r.skip, false);
});

test('decide: a PR-wide non-build PR skips even when it is also a merge-only chain above a red gate', async () => {
  const walk = async () => ({ ok: false, reason: 'no anchor', hops: [] });
  const r = await d.decide({ ...base, number: 7, github: githubWith({}), walk, files: async () => prFiles('docs/a.md') });
  assert.equal(r.skip, true);
});

test('listPrFiles: pages through the pulls files API for the PR number', async () => {
  const calls = [];
  const github = { rest: { pulls: { listFiles: 'LF' } }, paginate: async (fn, args) => { calls.push([fn, args]); return [{ filename: 'a' }]; } };
  assert.deepEqual(await d.listPrFiles({ github, owner: 'o', repo: 'r', number: 9 }), [{ filename: 'a' }]);
  assert.deepEqual(calls, [['LF', { owner: 'o', repo: 'r', pull_number: 9, per_page: 100 }]]);
});

test('run: publishes skip_heavy=true for a PR with no build-affecting file', async () => {
  const out = {};
  const core = { setOutput: (k, v) => { out[k] = v; }, info() {} };
  const context = { repo: { owner: 'o', repo: 'r' }, payload: { pull_request: { number: 5, base: { ref: 'main' }, head: { sha: HEAD } } } };
  await d.run({ github: {}, context, core, walk: neverWalk, files: async () => prFiles('docs/a.md') });
  assert.equal(out.skip_heavy, 'true');
  assert.equal(out.skip_coverage, 'false');
  assert.match(out.reason, /no C#\/build-affecting file/);
});

test('workflow: detect may read pull requests (file list) and nothing else is added', () => {
  assert.match(code, /^  detect:[\s\S]*?permissions:\s*\n      contents: read\s*\n      checks: read\s*\n      pull-requests: read\s*\n/m);
});

// Drift guard: any C# test that reads a repo file from disk must be on the deny side, or a PR that
// only edits that file would skip the build that checks it.
// Repo-relative paths a C# source names, in either form: "docs", "x.md" or "docs/x.md", for every
// root that holds skippable files, plus root markdown files.
const ROOTS = '(?:Infrastructure|docs|\\.cursor|\\.github)';
function pathsReadByCSharp(text) {
  const found = new Set();
  for (const m of text.matchAll(new RegExp(`"(${ROOTS})"((?:\\s*,\\s*"[^"\\\\]+")+)`, 'g'))) {
    found.add([m[1], ...[...m[2].matchAll(/"([^"]+)"/g)].map((p) => p[1])].join('/'));
  }
  for (const m of text.matchAll(new RegExp(`"(${ROOTS}/[^"\\s*]+\\.[A-Za-z0-9]+)"`, 'g'))) found.add(m[1]);
  // A root markdown file: the only segment after a root variable, or a bare File.Read* argument.
  for (const m of text.matchAll(/(?:Path\.(?:Combine|Join)\(\s*[A-Za-z_]\w*\s*,\s*|File\.ReadAll\w+\(\s*)"([A-Za-z0-9_-]+\.md)"/g)) found.add(m[1]);
  return [...found];
}

test('drift: the scan sees pair, multi-segment, slash-joined and root markdown reads', () => {
  const source = [
    'Path.Combine(root, "docs", "a.md")',
    'Path.Combine(root, ".cursor", "rules", "b.mdc")',
    'File.ReadAllText("docs/c/d.md")',
    'File.ReadAllText(".github/workflows/e.yml")',
    'Path.Combine(root, "AGENTS.md")',
    'var url = "https://example.test/docs/page.html"; var note = "see docs/f.md for detail";',
  ].join(';\n');
  assert.deepEqual(pathsReadByCSharp(source).sort(),
    ['.cursor/rules/b.mdc', '.github/workflows/e.yml', 'AGENTS.md', 'docs/a.md', 'docs/c/d.md']);
});

// Drift guard: any C# test that reads a repo file from disk must be on the deny side, or a PR that
// only edits that file would skip the build that checks it.
test('drift: every allow-listed file a C# test source reads from disk is not skippable', () => {
  const root = path.join(__dirname, '..', '..');
  const found = new Set();
  const walkDir = (dir) => {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      if (['obj', 'bin', 'node_modules', '.git'].includes(e.name)) continue;
      const full = path.join(dir, e.name);
      if (e.isDirectory()) walkDir(full);
      else if (e.name.endsWith('.cs') && /Tests/.test(path.relative(root, full))) {
        // Only paths that exist: test data also names made-up files.
        for (const p of pathsReadByCSharp(fs.readFileSync(full, 'utf8'))) if (fs.existsSync(path.join(root, p))) found.add(p);
      }
    }
  };
  walkDir(root);
  for (const p of found) assert.equal(d.isPrNonBuildPath(p), false, `${p} is read by C# but is skippable`);
  assert.ok(found.has('Infrastructure/functions.bicep') && found.has('Infrastructure/cosmos-db.bicep'), 'scan found the known readers');
});

const prGateVerdict = require('./pr-gate-verdict.cjs');

test('workflow: the script tests run in the required gate, on every PR', () => {
  assert.match(code, /^  scripts:\s*\n    runs-on:[\s\S]*?run: node --test '\.github\/scripts\/\*\.test\.cjs'/m);
  assert.match(code, /^  gate:\s*\n    if: always\(\)\s*\n    needs: \[ detect, build, actionlint, bicep, scripts \]/m);
  assert.ok(prGateVerdict.REQUIRED_JOBS.includes('scripts'));
});
