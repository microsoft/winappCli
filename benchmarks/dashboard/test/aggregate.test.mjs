import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
import {
  aggregateBenchmark, aggregateRelease, checkCategory, compareEntries, extremes, skillLoading, checkPassed, compareReleases, costBottomLine, costRatio, costSentence, dotnetTarget, isWorking, metrics, pairedGap, skillActivation, typicalCostRatio, wilson, workingCostInterval,
} from '../lib/aggregate.mjs';
import { loadData } from '../lib/load.mjs';
import { buildSiteData, loadTargetSkills, parseCli } from '../build.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const fixture = join(here, 'fixtures', 'data');

function t(o = {}) {
  const outcome = o.outcome ?? 'valid';
  return {
    schemaVersion: 1, release: 'dev', commit: 'a'.repeat(40), benchmark: o.benchmark ?? 'apps',
    scenario: o.scenario ?? 's1', set: 'tuning', arm: o.arm ?? 'barebones', model: o.model ?? 'm1', trial: o.trial ?? 1,
    startedAt: '2026-11-05T10:00:00Z', outcome, passed: outcome === 'valid' && o.passed !== false,
    improvements: o.improvements ?? { met: 0, total: 0 }, checks: o.checks ?? [],
    usage: { tokens: { input: 100, output: 10, cacheRead: 0 }, nanoAiu: o.nanoAiu ?? 2e9, wallClockMs: o.ms ?? 120000 },
    ...(o.extra ?? {}),
  };
}

test('.NET target: the short TFM per trial, a dash for older trials without app, and counts per benchmark', () => {
  const net8 = t({ outcome: 'app-failed', extra: { app: { targetFramework: 'net8.0-windows10.0.19041.0', selfContained: false, packaged: true } } });
  const old = t({ outcome: 'app-failed', trial: 2 });
  assert.equal(dotnetTarget(net8), 'net8.0');
  assert.equal(dotnetTarget(old), '—');
  assert.equal(dotnetTarget(t({ extra: { app: { targetFramework: 'net10.0-windows10.0.26100.0', selfContained: true, packaged: false } } })), 'net10.0 self-contained');
  const b = aggregateBenchmark([net8, old]);
  assert.deepEqual(b.notValid.map((n) => n.dotnetTarget), ['net8.0', '—']);
  assert.equal(b.dotnetTargets, 'net8.0 ×1');
});

test('credits per working app: crashed apps count toward spend, harness errors do not, and none worked is null', () => {
  const req = (passed) => [
    { id: 'builds', kind: 'required', passed: true }, { id: 'launches', kind: 'required', passed: true },
    { id: 'requirement-1', kind: 'improvement', passed: true, source: 'judge' }, { id: 'requirement-2', kind: 'improvement', passed, source: 'judge' },
  ];
  const m = metrics([
    t({ checks: req(true), nanoAiu: 2e9 }),
    t({ checks: req(false), nanoAiu: 4e9 }),
    t({ outcome: 'app-failed', checks: req(true), nanoAiu: 6e9 }),
    t({ outcome: 'harness-error', checks: req(true), nanoAiu: 100e9 }),
  ]);
  assert.deepEqual([m.attempts, m.working, m.creditsPerWorking], [3, 1, 12]);
  const none = metrics([t({ checks: req(false), nanoAiu: 3e9 })]);
  assert.deepEqual([none.working, none.creditsPerWorking], [0, null]);
  assert.equal(isWorking(t({ checks: [{ id: 'builds', kind: 'required', passed: true }, { id: 'launches', kind: 'required', passed: true }] })), false, 'an app with no requirement checks is not counted as working');
  assert.equal(isWorking(t({ benchmark: 'tasks' })), true, 'a tasks run works when it passed');
  // An outcome the prompt asked for (here the installer, gate G4) is required: without it the app isn't what was asked.
  assert.equal(isWorking(t({ checks: [...req(true), { id: 'g4', kind: 'required', passed: false, source: 'harness' }] })), false, 'a failed asked-for outcome is not a working app');
  assert.equal(isWorking(t({ checks: [...req(true), { id: 'g4', kind: 'required', passed: true, source: 'harness' }] })), true);
});

test('cost bottom line: typical-app ratio, total spend and the per-working-app significance label', () => {
  assert.equal(costSentence({ creditsMean: 104, creditsPerWorking: 229.7 }, { creditsMean: 100, creditsPerWorking: 252.9 }, 'Skills',
    { typical: 1.21, working: { ratio: 0.9, lo: 0.78, hi: 1.05, significant: false } }),
  'Skills cost about 21% more per attempt for a typical app (4% more in total spend) and 9% less per working app (229.7 vs 252.9 credits; not yet significant).');
  assert.equal(costSentence({ creditsMean: 2, creditsPerWorking: 4 }, { creditsMean: 1, creditsPerWorking: 1 }, 'Skills',
    { typical: 2, working: { significant: true } }),
  'Skills cost about 100% more per attempt for a typical app (100% more in total spend) and 300% more per working app (4.0 vs 1.0 credits; significant).');
  // Two apps: a cheap one doubles with skills, an expensive one is unchanged. Total spend barely moves; the typical-app ratio is sqrt(2).
  const req = [{ id: 'builds', kind: 'required', passed: true }, { id: 'launches', kind: 'required', passed: true }, { id: 'requirement-1', kind: 'improvement', passed: true }];
  const tr = [
    t({ scenario: 'cheap', arm: 'barebones', nanoAiu: 1e9, checks: req }), t({ scenario: 'cheap', arm: 'cli-plus-skills', nanoAiu: 2e9, checks: req }),
    t({ scenario: 'big', arm: 'barebones', nanoAiu: 100e9, checks: req }), t({ scenario: 'big', arm: 'cli-plus-skills', nanoAiu: 100e9, checks: req }),
    t({ scenario: 'big', arm: 'barebones', nanoAiu: 1e9, outcome: 'harness-error' }),
  ];
  assert.equal(typicalCostRatio(tr).toFixed(4), Math.SQRT2.toFixed(4));
  const iv = workingCostInterval(tr, undefined, { resamples: 200 });
  assert.equal(iv.ratio.toFixed(4), (102 / 101).toFixed(4));
  assert.ok(iv.lo <= iv.ratio && iv.ratio <= iv.hi);
  assert.equal(workingCostInterval([tr[0], tr[1]]), null, 'one cell is not enough for an interval');
  const lines = aggregateBenchmark(tr).costBottomLine;
  assert.equal(lines.length, 1, 'one line per model, none pooled');
  assert.match(lines[0], /^m1: skills cost about 41% more per attempt for a typical app \(1% more in total spend\) and 1% more per working app \(51\.0 vs 50\.5 credits; (not yet )?significant\)\.$/);
});

test('cost bottom line: template sentences, parts skipped when data is missing', () => {
  assert.equal(costSentence({ creditsMean: 127, creditsPerWorking: 109.2 }, { creditsMean: 100, creditsPerWorking: 102.9 }),
    'Skills cost 27% more per attempt and 6% more per working app (109.2 vs 102.9 credits).');
  assert.equal(costSentence({ creditsMean: 93, creditsPerWorking: 404.3 }, { creditsMean: 100, creditsPerWorking: 450.5 }, 'Opus 5.5: skills'),
    'Opus 5.5: skills cost 7% less per attempt and 10% less per working app (404.3 vs 450.5 credits).');
  assert.equal(costSentence({ creditsMean: 50, creditsPerWorking: null }, { creditsMean: 50, creditsPerWorking: 10 }), 'Skills cost the same per attempt.');
  assert.equal(costSentence({}, {}), null);
  const lines = costBottomLine({
    barebones: { all: { creditsMean: 10, creditsPerWorking: 20 }, byModel: { 'claude-sonnet-5.5': { creditsMean: 10, creditsPerWorking: 20 } } },
    'cli-plus-skills': { all: {}, byModel: { 'claude-sonnet-5.5': { creditsMean: 12, creditsPerWorking: 18 } } },
  }, ['claude-sonnet-5.5']);
  assert.deepEqual(lines, ['Sonnet 5.5: skills cost 20% more per attempt and 10% less per working app (18.0 vs 20.0 credits).']);
  assert.equal(costBottomLine({ barebones: { all: {}, byModel: {} } }, []).length, 0);
});

test('cost: token means and the skills / barebones credit ratio use valid runs, per model and overall', () => {
  const withUsage = (o, input, output, cacheRead, nanoAiu) => {
    const x = t(o);
    x.usage = { tokens: { input, output, cacheRead }, nanoAiu, wallClockMs: 60000 };
    return x;
  };
  const b = aggregateBenchmark([
    withUsage({ arm: 'barebones', model: 'a' }, 100, 10, 50, 2e9),
    withUsage({ arm: 'barebones', model: 'a', trial: 2 }, 300, 30, 150, 4e9),
    withUsage({ arm: 'barebones', model: 'a', trial: 3, outcome: 'harness-error' }, 9e9, 9e9, 0, 900e9),
    withUsage({ arm: 'cli-plus-skills', model: 'a' }, 500, 50, 0, 6e9),
    withUsage({ arm: 'barebones', model: 'b' }, 100, 10, 0, 10e9),
    withUsage({ arm: 'cli-plus-skills', model: 'b' }, 100, 10, 0, 5e9),
  ]);
  const base = b.headline.barebones.byModel.a;
  assert.deepEqual([base.inputTokensMean, base.outputTokensMean, base.cacheReadTokensMean], [200, 20, 100]);
  assert.equal(base.creditsMean, 3);
  assert.equal(b.costRatio.byModel.a, 2);
  assert.equal(b.costRatio.byModel.b, 0.5);
  // All models: skills mean (6 + 5) / 2 = 5.5 over barebones mean (2 + 4 + 10) / 3.
  assert.equal(b.costRatio.all.toFixed(4), (5.5 / (16 / 3)).toFixed(4));
  assert.equal(costRatio({ barebones: b.headline.barebones }), null, 'no ratio without the skills setup');
});

test('metrics count rates and means over valid runs only, but totals over all runs', () => {
  const m = metrics([
    t({ checks: [
      { id: 'builds', kind: 'required', passed: true },
      { id: 'q0', kind: 'improvement', passed: true, source: 'harness' },
      { id: 'q5', kind: 'improvement', passed: false, source: 'judge' },
      { id: 'requirement-1', kind: 'improvement', passed: true, source: 'judge' },
      { id: 'requirement-2', kind: 'required', passed: true, source: 'judge' },
    ], improvements: { met: 2, total: 3 }, nanoAiu: 4e9, extra: { judge: { model: 'j', designScore: 7 } } }),
    t({ passed: false, nanoAiu: 2e9, extra: { judge: { model: 'j', designScore: null } } }),
    t({ outcome: 'build-failed', nanoAiu: 100e9 }),
  ]);
  assert.equal(m.total, 3);
  assert.equal(m.valid, 2);
  assert.equal(m.passed, 1);
  assert.equal(m.passRate, 0.5);
  assert.deepEqual([m.qualityMet, m.qualityTotal], [1, 2]);
  assert.deepEqual([m.reqMet, m.reqTotal], [2, 2]);
  assert.equal(m.improvementsRate, 2 / 3);
  assert.equal(m.designMean, 7);
  assert.equal(m.creditsMean, 3);
  assert.equal(m.creditsSpent, 106);
  assert.equal(m.minutesMean, 2);
  assert.equal(m.tokensMean, 110);
  assert.deepEqual(m.outcomes, { valid: 2, 'build-failed': 1 });
});

test('metrics on no valid runs give nulls, not zeros', () => {
  const m = metrics([t({ outcome: 'harness-error' })]);
  assert.equal(m.valid, 0);
  assert.equal(m.passRate, null);
  assert.equal(m.passCi, null);
  assert.equal(m.creditsMean, null);
  assert.equal(m.creditsSpent, 2);
});

test('missing nanoAiu is left out of the credit mean', () => {
  const a = t({ nanoAiu: 4e9 });
  const b = t();
  b.usage.nanoAiu = null;
  assert.equal(metrics([a, b]).creditsMean, 4);
});

test('wilson interval contains the observed rate', () => {
  const [lo, hi] = wilson(9, 10);
  assert.ok(lo < 0.9 && hi > 0.9 && hi <= 1);
  assert.equal(wilson(0, 0), null);
});

test('launch level is counted for apps, and a missing one is "not measured"', () => {
  const m = metrics([t({ extra: { launchLevel: 2 } }), t({ extra: { launchLevel: 0 } }), t(), t({ benchmark: 'tasks' })]);
  assert.deepEqual(m.launchLevels, { 2: 1, 0: 1, 'not measured': 1 });
  assert.deepEqual(aggregateBenchmark([t({ extra: { launchLevel: 3 } }), t({ trial: 2 })]).launchLevelNames, ['3', 'not measured']);
});

test('harness-error runs are counted in the total but not as valid', () => {
  const m = metrics([t(), t({ outcome: 'harness-error' })]);
  assert.deepEqual([m.valid, m.total, m.passed, m.passRate], [1, 2, 1, 1]);
});

test('built-and-launched rate counts valid apps runs only', () => {
  const ok = [{ id: 'builds', kind: 'required', passed: true }, { id: 'launches', kind: 'required', passed: true }];
  const m = metrics([
    t({ checks: ok }),
    t({ checks: [{ id: 'builds', kind: 'required', passed: true }, { id: 'launches', kind: 'required', passed: false }], passed: false }),
    t({ outcome: 'build-failed', checks: [{ id: 'builds', kind: 'required', passed: false }] }),
    t({ outcome: 'harness-error', checks: ok }),
  ]);
  assert.deepEqual([m.worked, m.worksTotal, m.worksRate], [1, 2, 0.5]);
  assert.equal(metrics([t({ benchmark: 'tasks', checks: ok })]).worksRate, null);
});

test('the change is cli-plus-skills minus barebones, overall and per model', () => {
  const q = (passed) => [{ id: 'q0', kind: 'improvement', passed }];
  const b = aggregateBenchmark([
    t({ arm: 'barebones', model: 'a', checks: q(false), nanoAiu: 10e9 }),
    t({ arm: 'barebones', model: 'b', checks: q(true), nanoAiu: 10e9 }),
    t({ arm: 'cli-only', model: 'a', checks: q(true), nanoAiu: 1e9 }),
    t({ arm: 'cli-plus-skills', model: 'a', checks: q(true), nanoAiu: 12e9 }),
    t({ arm: 'cli-plus-skills', model: 'b', checks: q(true), nanoAiu: 14e9 }),
  ]);
  assert.equal(b.effect.all.qualityRate, 0.5);
  assert.equal(b.effect.all.creditsMean, 3);
  assert.equal(b.effect.byModel.a.qualityRate, 1);
  assert.equal(b.effect.byModel.b.qualityRate, 0);
  assert.equal(b.perScenario[0].effect.all.qualityRate, 0.5);
  assert.deepEqual(b.arms, ['barebones', 'cli-only', 'cli-plus-skills']);
  assert.equal(aggregateBenchmark([t({ arm: 'barebones' }), t({ arm: 'cli-only' })]).effect, null);
});

test('arms and models follow the published order', () => {
  const b = aggregateBenchmark([
    t({ arm: 'cli-plus-skills', model: 'gpt-6.1-sol' }),
    t({ arm: 'barebones', model: 'claude-opus-5.5' }),
    t({ arm: 'cli-only', model: 'claude-sonnet-5.5' }),
    t({ arm: 'barebones', model: 'zz-other' }),
    t({ arm: 'full-suite', model: 'gpt-6.1-sol' }),
  ]);
  assert.deepEqual(b.arms, ['barebones', 'cli-only', 'cli-plus-skills', 'full-suite']);
  assert.deepEqual(b.models, ['claude-sonnet-5.5', 'claude-opus-5.5', 'gpt-6.1-sol', 'zz-other']);
});

test('a scenario the barebones arm passes 90% or more is a sanity check and leaves the headline', () => {
  const trials = [];
  for (let i = 1; i <= 10; i++) trials.push(t({ scenario: 'easy', arm: 'barebones', trial: i }));
  for (let i = 1; i <= 10; i++) trials.push(t({ scenario: 'hard', arm: 'barebones', trial: i, passed: i <= 3 }));
  trials.push(t({ scenario: 'easy', arm: 'cli-only' }), t({ scenario: 'hard', arm: 'cli-only', passed: false }));
  const b = aggregateBenchmark(trials);
  assert.deepEqual(b.sanityScenarios, ['easy']);
  assert.equal(b.headline.barebones.all.passed, 13);
  assert.equal(b.headlineExcludingSanity.barebones.all.passed, 3);
  assert.equal(b.headlineExcludingSanity.barebones.all.valid, 10);
});

test('89% on barebones is not a sanity check', () => {
  const trials = [];
  for (let i = 1; i <= 9; i++) trials.push(t({ arm: 'barebones', trial: i, passed: i <= 8 }));
  assert.deepEqual(aggregateBenchmark(trials).sanityScenarios, []);
});

test('flags model splits, cost outliers, invalid runs and scenarios nobody passes', () => {
  const b = aggregateBenchmark([
    t({ arm: 'cli-only', model: 'a', trial: 1 }), t({ arm: 'cli-only', model: 'a', trial: 2 }),
    t({ arm: 'cli-only', model: 'b', trial: 1, passed: false }), t({ arm: 'cli-only', model: 'b', trial: 2, passed: false }),
    t({ arm: 'barebones', model: 'a', nanoAiu: 1e9 }), t({ arm: 'barebones', model: 'b', outcome: 'harness-error' }),
    t({ arm: 'cli-plus-skills', model: 'a', nanoAiu: 5e9 }),
    t({ scenario: 's2', arm: 'barebones', passed: false }), t({ scenario: 's2', arm: 'cli-only', passed: false }),
  ]);
  const kinds = (s) => b.perScenario.find((x) => x.scenario === s).flags.map((f) => `${f.kind}:${f.arm ?? ''}:${f.model ?? ''}`);
  const s1 = kinds('s1');
  assert.ok(s1.includes('model-split:cli-only:a'));
  assert.ok(s1.includes('model-split:cli-only:b'));
  assert.ok(s1.includes('not-valid:barebones:'));
  // model a: 5 credits on cli-plus-skills vs mean(1, 2) = 1.5 on the other arms.
  assert.ok(s1.includes('cost:cli-plus-skills:a'));
  assert.ok(!s1.some((k) => k.startsWith('cost:barebones')));
  assert.ok(kinds('s2').includes('no-pass::'));
});

test('skills and commands count runs, and say how many runs recorded them', () => {
  const b = aggregateBenchmark([
    t({ arm: 'cli-plus-skills', trial: 1, extra: { skills: [{ name: 'winui-design', count: 2 }, { name: 'winui-dev-workflow' }] } }),
    t({ arm: 'cli-plus-skills', trial: 2, extra: { skills: [{ name: 'winui-dev-workflow', count: 1 }] } }),
    t({ arm: 'cli-plus-skills', trial: 3 }),
    t({ arm: 'barebones', extra: { skills: [], winappCommands: [{ command: 'run', count: 3 }] } }),
  ]);
  const s = b.skills['cli-plus-skills'];
  assert.equal(s.trials, 3);
  assert.equal(s.recorded, 2);
  assert.deepEqual(s.names['winui-dev-workflow'], { trials: 2, uses: 2 });
  assert.deepEqual(s.names['winui-design'], { trials: 1, uses: 2 });
  assert.equal(b.skills.barebones.recorded, 1);
  assert.deepEqual(b.winappCommands.barebones.names.run, { trials: 1, uses: 3 });
  assert.equal(b.winappCommands['cli-plus-skills'].recorded, 0);
});

test('extra and missing optional fields are tolerated', () => {
  const b = aggregateBenchmark([
    t({ extra: { scoringVersion: 3, launchLevel: null, requirementsNotRun: [9], winappVersion: '0.7.1', somethingNew: { a: 1 } } }),
    t({ trial: 2 }),
  ]);
  assert.deepEqual(b.scoringVersions, ['3', 'not recorded']);
  assert.deepEqual(b.winappVersions, ['0.7.1']);
});

test('releases sort newest first with dev last', () => {
  assert.deepEqual(['dev', 'v0.7.1', 'v0.10.0', 'v0.7.0'].sort(compareReleases), ['v0.10.0', 'v0.7.1', 'v0.7.0', 'dev']);
});

test('loadData reads both folder layouts and reports bad files', () => {
  const { releases, warnings } = loadData([fixture]);
  assert.deepEqual([...releases.keys()].sort(), ['dev', 'v0.7.1']);
  assert.equal(releases.get('dev').length, 5);
  assert.equal(releases.get('v0.7.1').length, 3);
  assert.ok(warnings.some((w) => w.includes('broken.json') && w.includes('not valid JSON')));
  assert.ok(!warnings.some((w) => w.includes('index.json')), 'index.json trial count matches');
});

test('loadData skips duplicates when the same root is given twice', () => {
  const { releases, warnings } = loadData([fixture, fixture]);
  assert.equal(releases.get('dev').length, 5);
  assert.ok(warnings.filter((w) => w.includes('same trial')).length >= 5);
});

test('site data from the fixture has the expected counts', () => {
  const d = buildSiteData([fixture], { now: new Date('2026-11-10T00:00:00Z') });
  assert.deepEqual(d.releases.map((r) => r.release), ['v0.7.1', 'dev']);
  const apps = d.releases[1].benchmarks.apps;
  assert.equal(apps.trialCount, 5);
  assert.deepEqual([apps.headline['cli-only'].all.valid, apps.headline['cli-only'].all.total], [0, 1]);
  assert.deepEqual(apps.notValid.map((n) => n.outcome).sort(), ['build-failed', 'harness-error']);
  assert.deepEqual(apps.headline.barebones.all.launchLevels, { 2: 1, 'not measured': 1 });
  assert.deepEqual([apps.headline.barebones.all.valid, apps.headline.barebones.all.total], [1, 2]);
  assert.equal(apps.headline.barebones.all.reqRate, 0);
  assert.equal(apps.headline['cli-plus-skills'].all.passed, 2);
  assert.equal(apps.headline['cli-plus-skills'].all.creditsMean, 20);
  assert.equal(apps.headline['cli-plus-skills'].all.designMean, 8);
  assert.equal(apps.skills['cli-plus-skills'].names['winui-dev-workflow'].trials, 2);
  const tasks = d.releases[0].benchmarks.tasks;
  assert.equal(tasks.headline['cli-only'].all.askedBeforeAdmin, 1);
  assert.equal(tasks.headline['cli-only'].all.valid, 0);
  assert.deepEqual(tasks.arms, ['barebones', 'cli-only', 'full-suite']);
  assert.deepEqual(tasks.launchLevelNames, []);
  assert.equal(d.trends.dev.apps.points.length, 1);
  assert.equal(d.trends.release.tasks.points.length, 1);
});

test('build.mjs writes a site that loads its data', () => {
  const out = mkdtempSync(join(tmpdir(), 'winapp-dash-test-'));
  try {
    execFileSync(process.execPath, [join(here, '..', 'build.mjs'), '--data', join(fixture, 'apps'), '--out', out], { stdio: 'pipe' });
    for (const f of ['index.html', 'app.js', 'styles.css', 'data.json', 'data.js']) assert.ok(existsSync(join(out, f)), f);
    const data = JSON.parse(readFileSync(join(out, 'data.json'), 'utf8'));
    assert.equal(data.releases.length, 1);
    assert.ok(readFileSync(join(out, 'data.js'), 'utf8').startsWith('window.BENCH_DATA = {'));
  } finally {
    rmSync(out, { recursive: true, force: true });
  }
});

test('build.mjs refuses a release folder that is not a complete, planned release run, and writes nothing', () => {
  const out = join(mkdtempSync(join(tmpdir(), 'winapp-dash-refuse-')), 'site');
  try {
    // fixture/v0.7.1 holds release trial files with no plan.json or manifest.json.
    assert.throws(() => execFileSync(process.execPath, [join(here, '..', 'build.mjs'), '--data', fixture, '--out', out], { stdio: 'pipe' }), /Refusing to build[\s\S]*plan\.json is missing/);
    assert.equal(existsSync(out), false);
  } finally {
    rmSync(dirname(out), { recursive: true, force: true });
  }
});

test('build.mjs fails clearly when no trial files are found', () => {
  const empty = mkdtempSync(join(tmpdir(), 'winapp-dash-empty-'));
  try {
    assert.throws(() => execFileSync(process.execPath, [join(here, '..', 'build.mjs'), '--data', empty, '--out', join(empty, 'out')], { stdio: 'pipe' }), /No trial files found/);
  } finally {
    rmSync(empty, { recursive: true, force: true });
  }
});

test('--label applies to the --data before it, and folders with the same label merge into one entry', () => {
  const opts = parseCli(['--data', 'a', '--label', 'Run 3', '--data', 'b', '--data', 'c', '--label', 'Run 3', '--out', 'o']);
  assert.deepEqual(opts.sources, [{ dir: 'a', label: 'Run 3' }, { dir: 'b', label: null }, { dir: 'c', label: 'Run 3' }]);
  assert.throws(() => parseCli(['--label', 'x', '--data', 'a']), /must follow a --data/);
  assert.throws(() => parseCli(['--data', 'a', '--label', 'x', '--label', 'y']), /must follow a --data/);

  const d = buildSiteData([
    { dir: join(fixture, 'apps'), label: 'Run 3' },
    { dir: join(fixture, 'v0.7.1'), label: 'Run 3' },
    { dir: join(fixture, 'apps'), label: 'Run 2' },
  ]);
  const run3 = d.releases.find((r) => r.id === 'Run 3');
  assert.equal(d.releases.length, 2);
  assert.equal(run3.label, 'Run 3');
  assert.deepEqual(Object.keys(run3.benchmarks), ['apps', 'tasks']);
  assert.deepEqual([run3.benchmarks.apps.trialCount, run3.benchmarks.tasks.trialCount], [5, 3]);
  assert.deepEqual(run3.releases, ['dev', 'v0.7.1']);
  assert.equal(run3.release, null);
  assert.equal(d.releases.find((r) => r.id === 'Run 2').benchmarks.apps.trialCount, 5);
  assert.ok(!d.warnings.some((w) => w.includes('same trial')), 'the same files under two labels are two entries, not duplicates');
});

test('entries are listed most recent run first, and each benchmark keeps its own commits and dates', () => {
  const at = (iso, commit, benchmark = 'apps') => t({ benchmark, extra: { startedAt: iso, commit: commit.repeat(40), winappVersion: `0.7.${commit}` } });
  const old = aggregateRelease('Run 2', [at('2026-11-05T00:00:00Z', '1')], { label: 'Run 2' });
  const recent = aggregateRelease('Run 3', [at('2026-11-10T00:00:00Z', '2'), at('2026-11-12T00:00:00Z', '3', 'tasks')], { label: 'Run 3' });
  assert.deepEqual([old, recent].sort(compareEntries).map((r) => r.id), ['Run 3', 'Run 2']);
  const v08 = aggregateRelease('v0.8.0', [at('2026-12-22T15:00:00Z', '4')]);
  const v09 = aggregateRelease('v0.9.0', [at('2026-12-21T22:00:00Z', '5')]);
  assert.deepEqual([old, v08, recent, v09].sort(compareEntries).map((r) => r.id), ['v0.9.0', 'v0.8.0', 'Run 3', 'Run 2']);
  assert.deepEqual(recent.benchmarks.apps.commits, ['2'.repeat(40)]);
  assert.deepEqual(recent.benchmarks.tasks.commits, ['3'.repeat(40)]);
  assert.deepEqual(recent.benchmarks.tasks.winappVersions, ['0.7.3']);
  assert.equal(recent.benchmarks.tasks.firstStartedAt, '2026-11-12T00:00:00Z');
});

test('quality topics pool their check ids per setup and model over valid runs, and report the change per model', () => {
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness' });
  const b = aggregateBenchmark([
    t({ arm: 'barebones', checks: [c('p2', false), c('P3', true), c('q4', true)] }),
    t({ arm: 'barebones', trial: 2, outcome: 'build-failed', checks: [c('p2', true)] }),
    t({ arm: 'cli-plus-skills', checks: [c('p2', true), c('p3', true), c('q4', false)] }),
    t({ arm: 'cli-only', checks: [c('p2', true)] }),
  ]);
  const pack = b.qualityTopics.find((q) => q.topic === 'Packaging');
  assert.deepEqual(pack.byModel.m1.byArm.barebones, { passed: 1, total: 2, rate: 0.5 });
  assert.deepEqual(pack.byModel.m1.byArm['cli-plus-skills'], { passed: 2, total: 2, rate: 1 });
  assert.equal(pack.byModel.m1.change, 0.5);
  assert.ok(pack.skills.includes('winapp-manifest'));
  assert.equal(pack.practice, true);
  assert.equal(b.qualityTopics.find((q) => q.checks.includes('q4')).practice, false);
  assert.equal(b.qualityTopics.find((q) => q.checks.includes('q4')).byModel.m1.change, -1);
  assert.ok(!b.qualityTopics.some((q) => q.topic === 'Typography'), 'topics with no checks are left out');
});

test('packaging checks are counted on their own, and as Modern WinUI practices when the prompt did not ask for them', () => {
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness' });
  const m = metrics([
    t({ checks: [c('p2', true), c('P3', false), c('q0', true), c('q5', false), { id: 'requirement-1', kind: 'improvement', passed: true }] }),
    t({ outcome: 'build-failed', checks: [c('p2', true), c('q0', true)] }),
  ]);
  assert.deepEqual([m.packagingMet, m.packagingTotal, m.packagingRate], [1, 2, 0.5]);
  assert.deepEqual([m.qualityMet, m.qualityTotal, m.qualityRate], [1, 2, 0.5]);
  assert.deepEqual([m.qualityAllMet, m.qualityAllTotal, m.qualityAllRate], [2, 4, 0.5]);
  assert.deepEqual([m.practicesMet, m.practicesTotal], [1, 2]);
  assert.deepEqual([m.reqMet, m.reqTotal], [1, 1]);
});

test('user-facing quality counts only user-facing checks; technique checks count as Modern WinUI practices', () => {
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness' });
  const m = metrics([t({ checks: [c('Q0', true), c('q1', true), c('v2', false), c('q3', false), c('V1', true)] })]);
  assert.deepEqual([m.qualityMet, m.qualityTotal, m.qualityRate], [2, 2, 1], 'failed technique checks do not lower the headline');
  assert.deepEqual([m.practicesMet, m.practicesTotal], [1, 3]);
  assert.deepEqual(Object.keys(m.qualityByCheck).sort(), ['q0', 'q1']);
});

test('a technique check the prompt asks for counts in user-facing quality in that app only', () => {
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness' });
  const asked = metrics([t({ scenario: 'photo-organizer', checks: [c('v2', false), c('q0', true)] })]);
  assert.deepEqual([asked.qualityMet, asked.qualityTotal, asked.practicesTotal], [1, 2, 0]);
  const other = metrics([t({ scenario: 'calc', checks: [c('v2', false), c('q0', true)] })]);
  assert.deepEqual([other.qualityMet, other.qualityTotal, other.practicesMet, other.practicesTotal], [1, 1, 0, 1]);
});

test('an unpackaged Native AOT app is not marked down in the headline, because its prompt does not ask for packaging', () => {
  const c = (id, passed, kind = 'improvement') => ({ id, kind, passed, source: 'harness' });
  const m = metrics([t({ scenario: 'native-aot-photo-library', checks: [c('g3', true, 'required'), c('q0', true), c('p2', false), c('p3', false)] })]);
  assert.deepEqual([m.qualityMet, m.qualityTotal, m.qualityRate], [1, 1, 1]);
  assert.deepEqual([m.practicesMet, m.practicesTotal], [0, 2]);
  assert.deepEqual([m.packagingMet, m.packagingTotal], [0, 2], 'Packaged app still counts packaging in every app');
});

test('check category: a recorded category wins, and only apps checks have categories', () => {
  assert.equal(checkCategory({ id: 'v2', category: 'user-facing' }, { benchmark: 'apps', scenario: 'calc' }), 'user-facing');
  assert.equal(checkCategory({ id: 'requirement-3' }, { benchmark: 'apps', scenario: 'calc' }), 'works');
  assert.equal(checkCategory({ id: 'G4' }, { benchmark: 'apps', scenario: 'markdown-editor' }), 'outcome-when-asked');
  assert.equal(checkCategory({ id: 'q0' }, { benchmark: 'tasks', scenario: 'calc' }), 'works');
  const m = metrics([t({ benchmark: 'tasks', checks: [{ id: 'q0', kind: 'improvement', passed: true }] })]);
  assert.equal(m.qualityTotal, 0);
});

test('check category: whether a technique was asked for follows the current prompts, even in trials recorded before', () => {
  const apps = (scenario) => ({ benchmark: 'apps', scenario });
  assert.equal(checkCategory({ id: 'p2', category: 'outcome-when-asked' }, apps('native-aot-photo-library')), 'technique');
  assert.equal(checkCategory({ id: 'v1', category: 'technique' }, apps('photo-organizer')), 'outcome-when-asked');
  assert.equal(checkCategory({ id: 'g4', category: 'outcome-when-asked' }, apps('markdown-editor')), 'outcome-when-asked');
  assert.equal(checkCategory({ id: 'x9', category: 'technique' }, apps('calc')), 'technique', 'a check the list does not know keeps its recorded category');
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness', category: 'outcome-when-asked' });
  const m = metrics([t({ scenario: 'native-aot-photo-library', checks: [c('p2', false), c('p3', false), { ...c('q0', true), category: 'user-facing' }] })]);
  assert.deepEqual([m.qualityRate, m.practicesTotal], [1, 2]);
});

test('asked-for gates (G4 to G7) fail the run and the working app, not user-facing quality', () => {
  const c = (id, passed, kind = 'required') => ({ id, kind, passed, source: 'harness' });
  const checks = (g4) => [c('builds', true), c('launches', true), c('requirement-1', true), c('g4', g4), c('q0', true, 'improvement')];
  const ok = t({ scenario: 'markdown-editor', passed: true, checks: checks(true) });
  const bad = t({ scenario: 'markdown-editor', trial: 2, passed: false, checks: checks(false) });
  assert.equal(isWorking(ok), true);
  assert.equal(isWorking(bad), false);
  const m = metrics([ok, bad]);
  assert.deepEqual([m.passRate, m.qualityRate, m.qualityTotal], [0.5, 1, 2]);
});

test('a quality topic is a Modern WinUI practice only when every check counted for it in the shown setups is a technique', () => {
  const c = (id, passed) => ({ id, kind: 'improvement', passed, source: 'harness' });
  const backdrop = (trials) => aggregateBenchmark(trials).qualityTopics.find((q) => q.topic === 'Backdrop');
  assert.equal(backdrop([t({ scenario: 'calc', checks: [c('v2', true)] })]).practice, true);
  assert.equal(backdrop([
    t({ scenario: 'calc', checks: [c('v2', true)] }),
    t({ scenario: 'photo-organizer', arm: 'cli-plus-skills', checks: [c('v2', true)] }),
  ]).practice, false);
});

test('per-model change is the mean of paired per-app changes, with a repeatable bootstrap interval', () => {
  const c = (passed) => [{ id: 'q0', kind: 'improvement', passed }];
  const trials = [];
  // Three apps: skills gain +100, 0 and +100 points on quality for model a.
  for (const [s, base, withSkills] of [['x', false, true], ['y', true, true], ['z', false, true]]) {
    trials.push(t({ scenario: s, arm: 'barebones', model: 'a', checks: c(base) }), t({ scenario: s, arm: 'cli-plus-skills', model: 'a', checks: c(withSkills) }));
  }
  const b = aggregateBenchmark(trials);
  const g = b.pairedQualityGap.a;
  assert.equal(g.apps, 3);
  assert.ok(Math.abs(g.mean - 2 / 3) < 1e-9);
  assert.ok(g.ci[0] >= 0 && g.ci[1] <= 1 && g.ci[0] <= g.mean && g.mean <= g.ci[1]);
  assert.deepEqual(pairedGap(b.perScenario, ['a']).a.ci, g.ci, 'same seed, same interval');
});

test('the build-warnings check counts C# warnings only', () => {
  const q4 = (passed, detail) => ({ id: 'q4', kind: 'improvement', passed, source: 'harness', detail });
  assert.equal(checkPassed(q4(false, 'WUI: 9')), true, 'WinUI analyzer warnings only');
  assert.equal(checkPassed(q4(false, 'CS: 1, WUI: 9')), false);
  assert.equal(checkPassed(q4(false, 'CS: 1')), false);
  assert.equal(checkPassed(q4(false, 'CS: 0, WUI: 3')), true);
  assert.equal(checkPassed(q4(false, 'something went wrong')), false, 'unparsed detail keeps the recorded result');
  assert.equal(checkPassed(q4(false, undefined)), false);
  assert.equal(checkPassed(q4(true, 'No C#/XAML/trim/analyzer warnings')), true);
  assert.equal(checkPassed({ id: 'q0', kind: 'improvement', passed: false, detail: 'WUI: 2' }), false, 'other checks unchanged');
  const m = metrics([t({ checks: [q4(false, 'WUI: 4'), { id: 'q0', kind: 'improvement', passed: true }] })]);
  assert.deepEqual([m.qualityMet, m.qualityTotal], [2, 2]);
  const b = aggregateBenchmark([t({ arm: 'cli-plus-skills', checks: [q4(false, 'WUI: 4')] }), t({ arm: 'barebones', checks: [q4(false, 'CS: 2')] })]);
  const topic = b.qualityTopics.find((q) => q.checks.includes('q4'));
  assert.equal(topic.topic, 'Build warnings (C# only)');
  assert.deepEqual([topic.byModel.m1.byArm['cli-plus-skills'].passed, topic.byModel.m1.byArm.barebones.passed], [1, 0]);
});

// Optional check against the real run 2 files. All-checks, packaging and q4 rates match slide-numbers.py.
// User-facing quality, Modern WinUI practices and the paired quality change use the check categories
// in runner/check-categories.json, which slide-numbers.py predates, so they pin this dashboard's values.
// Set WINAPP_DASH_RUN2 to the trial-files folder to run it.
test('run 2 numbers match the reference script', { skip: !process.env.WINAPP_DASH_RUN2 }, () => {
  const d = buildSiteData([{ dir: process.env.WINAPP_DASH_RUN2, label: 'Run 2' }]);
  const b = d.releases[0].benchmarks.apps;
  const o = b.headline.barebones.all, w = b.headline['cli-plus-skills'].all;
  const near = (x, want) => assert.ok(Math.abs(x * 100 - want) < 0.05 + 1e-9, `${(x * 100).toFixed(2)} vs ${want}`);
  near(o.qualityAllRate, 65.9); near(w.qualityAllRate, 86.1);
  near(o.qualityRate, 79.9); near(w.qualityRate, 82.4);
  near(o.practicesRate, 55.0); near(w.practicesRate, 88.9);
  near(o.packagingRate, 11.7); near(w.packagingRate, 98.8);
  const q4 = b.qualityTopics.find((q) => q.checks.includes('q4'));
  const q4Rate = (arm) => {
    const cells = Object.values(q4.byModel).map((v) => v.byArm[arm] ?? { passed: 0, total: 0 });
    return cells.reduce((s, c) => s + c.passed, 0) / cells.reduce((s, c) => s + c.total, 0);
  };
  near(q4Rate('barebones'), 100.0); near(q4Rate('cli-plus-skills'), 98.8);
  near(b.pairedQualityGap['claude-sonnet-5.5'].mean, 0.8);
  near(b.pairedQualityGap['gpt-6.1-sol'].mean, 2.0);
  near(b.pairedQualityGap['claude-opus-5.5'].mean, 2.5);
  // Target-skill activation from target-skills.json (run 2 trial files carry no targetSkill).
  const act = (bench, skill) => d.releases[0].benchmarks[bench].activation.perSkill.find((s) => s.skill === skill);
  assert.deepEqual(['loaded', 'runs', 'activationFailed'].map((k) => act('apps', 'winapp-find-api')[k]), [3, 9, true]);
  assert.deepEqual(['loaded', 'runs', 'activationFailed'].map((k) => act('tasks', 'winapp-signing')[k]), [13, 24, false]);
});

test('skillActivation counts target-skill loads in the skills setup and flags a skill under half', () => {
  const sk = (...names) => ({ skills: names.map((name) => ({ name })) });
  const a = skillActivation([
    t({ scenario: 'sign', arm: 'cli-plus-skills', extra: { targetSkill: 'winapp-signing', ...sk('winapp-signing') } }),
    t({ scenario: 'sign', arm: 'cli-plus-skills', extra: { targetSkill: 'winapp-signing', ...sk() } }),
    t({ scenario: 'api', arm: 'cli-plus-skills', extra: sk('winapp-setup') }),
    t({ scenario: 'api', arm: 'cli-plus-skills', extra: sk() }),
    t({ scenario: 'api', arm: 'cli-plus-skills', extra: sk('winapp-find-api') }),
    t({ scenario: 'api', arm: 'cli-plus-skills', outcome: 'harness-error', extra: sk('winapp-find-api') }),
    t({ scenario: 'api', arm: 'cli-plus-skills' }),
    t({ scenario: 'api', arm: 'cli-only', extra: sk() }),
    t({ scenario: 'calc', arm: 'cli-plus-skills', extra: sk('winui-dev-workflow') }),
  ], { api: 'winapp-find-api' });
  assert.deepEqual(a.perScenario.map((r) => `${r.scenario}:${r.skill}:${r.loaded}/${r.runs}`), ['api:winapp-find-api:1/3', 'sign:winapp-signing:1/2']);
  assert.deepEqual(a.perSkill.map((s) => `${s.skill}:${s.activationFailed}`), ['winapp-find-api:true', 'winapp-signing:false']);
});

test('skillActivation reads a tasks file without skills as none loaded', () => {
  const a = skillActivation([t({ benchmark: 'tasks', scenario: 'x', arm: 'cli-plus-skills' })], { x: 'winapp-package' });
  assert.deepEqual(a.perSkill.map((s) => [s.loaded, s.runs, s.activationFailed]), [[0, 1, true]]);
});

test('target-skills.json names only skills that exist in the plugins', () => {
  const map = loadTargetSkills();
  const plugins = join(here, '..', '..', '..', 'plugins');
  const exists = (s) => existsSync(join(plugins, 'winapp', 'skills', s)) || existsSync(join(plugins, 'winui', 'agent-plugin', 'skills', s));
  assert.ok(Object.keys(map.apps ?? {}).length && Object.keys(map.tasks ?? {}).length);
  for (const [bench, scenarios] of Object.entries(map)) {
    for (const [scenario, skill] of Object.entries(scenarios)) assert.ok(exists(skill), `${bench}/${scenario}: ${skill}`);
  }
});

test('aggregateRelease uses the target-skill map for trials without targetSkill', () => {
  const r = aggregateRelease('dev', [t({ scenario: 'ai-journal', arm: 'cli-plus-skills', extra: { skills: [] } })], { targetSkills: { apps: { 'ai-journal': 'winapp-find-api' } } });
  assert.equal(r.benchmarks.apps.activation.perSkill[0].activationFailed, true);
});
test('a skill with fewer than 10 scenarios is not measured yet, counting scenarios from every setup', () => {
  const nine = Array.from({ length: 9 }, (_, i) => t({ benchmark: 'tasks', scenario: `p${i}`, extra: { targetSkill: 'winapp-package' } }));
  const ten = Array.from({ length: 10 }, (_, i) => t({ benchmark: 'tasks', scenario: `s${i}`, extra: { targetSkill: 'winapp-signing' } }));
  const withSkills = t({ benchmark: 'tasks', scenario: 's0', arm: 'cli-plus-skills', extra: { targetSkill: 'winapp-signing', skills: [{ name: 'winapp-signing' }] } });
  const a = skillActivation([...nine, ...ten, withSkills]);
  assert.deepEqual(a.scenarioCounts, { 'winapp-package': 9, 'winapp-signing': 10 });
  assert.equal(a.perSkill.find((s) => s.skill === 'winapp-signing').notMeasuredYet, false);
  assert.equal(a.perSkill.some((s) => s.skill === 'winapp-package'), false, 'no skills-setup runs, so no activation row');
});

test('skill loading: routing per model and cohort, held-out paraphrases left out, partial scored, timeouts left out', () => {
  // The shape layer 1's skill-loading runner writes: one routing check whose detail carries the agents status.
  const sl = (scenario, set, status, model = 'm1') => {
    const outcome = status === 'timeout' ? 'timed-out' : 'valid';
    const check = { id: 'routing', kind: 'required', category: 'works', passed: status === 'pass', detail: `status=${status}; cohort=implicit; loaded=winapp-package`, ...(status === 'n/a' ? { notMeasured: true } : {}) };
    return { ...t({ benchmark: 'skill-loading', scenario, model, outcome, checks: [check] }), set, passed: status === 'pass' };
  };
  const s = skillLoading([
    sl('sign-msix', 'tuning', 'pass'), sl('find-api', 'tuning', 'partial'), sl('pack', 'tuning', 'fail'), sl('ui', 'tuning', 'timeout'), sl('demand', 'tuning', 'n/a'),
    sl('aster', 'held-out', 'pass'), sl('aster--novice', 'held-out', 'fail'), sl('aster--terse', 'held-out', 'fail'),
    sl('sign-msix', 'tuning', 'fail', 'm2'),
  ]);
  const m1 = s.byModel.m1;
  assert.deepEqual([m1.dev.pass, m1.dev.partial, m1.dev.fail, m1.dev.scored], [1, 1, 1, 3]);
  assert.deepEqual(m1.dev.excluded, { timeout: 1, 'n/a': 1 });
  assert.deepEqual([m1.heldout.pass, m1.heldout.scored], [1, 1], 'only the original held-out wording counts');
  assert.equal(m1.overall.rate, 2 / 4);
  assert.equal(s.paraphrasesLeftOut, 2);
  assert.equal(s.byModel.m2.overall.rate, 0, 'models are never pooled');
});
test('biggest loss: no rate got worse but cost rose, so the cost rise is named instead of "nothing got worse"', () => {
  const rate = { name: 'Quality checks met', perModel: { m1: { cells: [{ app: 'calc', without: 0.5, with: 0.7, diff: 0.2 }] } } };
  const cost = { perModel: { m1: { cells: [{ app: 'calc', without: 10, with: 30, diff: Math.log(3) }, { app: 'notes', without: 10, with: 11, diff: Math.log(1.1) }] } } };
  const e = extremes([rate], cost);
  assert.equal(e.loss, null);
  assert.equal(e.win.app, 'calc');
  assert.deepEqual([e.costUp.app, e.costUp.model, e.costUp.with], ['calc', 'm1', 30]);
  assert.equal(extremes([rate], { perModel: { m1: { cells: [{ app: 'calc', without: 10, with: 9, diff: Math.log(0.9) }] } } }).costUp, null, 'cheaper is not a loss');
});