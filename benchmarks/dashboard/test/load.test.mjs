import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, readFileSync, readdirSync, renameSync, rmSync, writeFileSync, unlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { execFileSync, spawnSync } from 'node:child_process';
import { loadData, normalizeTrial } from '../lib/load.mjs';
import { aggregateRelease } from '../lib/aggregate.mjs';
import { runHealth } from '../lib/health.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const build = join(here, '..', 'build.mjs');
const hasPwsh = spawnSync('pwsh', ['-NoProfile', '-Command', 'exit 0']).status === 0;

// A complete release folder made the way run.ps1 and collect.ps1 make one (schema 2: plan.json, manifest.json,
// trials\app-builds\*.json). The site must build from it, because the release collect path depends on that.
test('builds the site from a complete schema 2 release folder, and refuses a shard of a release run', { skip: !hasPwsh && 'needs pwsh' }, () => {
  const root = mkdtempSync(join(tmpdir(), 'dash-v2-'));
  try {
    execFileSync('pwsh', ['-NoProfile', '-File', join(here, 'new-release-folder.ps1'), '-Root', root], { stdio: 'pipe' });
    const out = join(root, 'site');
    const r = spawnSync(process.execPath, [build, '--data', root, '--out', out], { encoding: 'utf8' });
    assert.equal(r.status, 0, r.stderr);
    assert.match(r.stdout, /^v0\.9\.0: 18 trials \(apps 18\)$/m);
    const data = JSON.parse(readFileSync(join(out, 'data.json'), 'utf8'));
    assert.equal(data.releases[0].release, 'v0.9.0');
    assert.deepEqual(data.releases[0].benchmarks.apps.arms, ['barebones', 'cli-only', 'cli-plus-skills']);

    // One box's shard folder of a release run is not a release: missing trials make the build refuse it.
    const shard = join(root, 'runs', 'v0.9.0', 'shard-1');
    mkdirSync(dirname(shard), { recursive: true });
    renameSync(join(root, 'v0.9.0'), shard);
    const trials = join(shard, 'trials', 'app-builds');
    unlinkSync(join(trials, readdirSync(trials)[0]));
    rmSync(out, { recursive: true, force: true });
    const refused = spawnSync(process.execPath, [build, '--data', root, '--out', out], { encoding: 'utf8' });
    assert.equal(refused.status, 1);
    assert.match(refused.stderr, /Refusing to build/);
    assert.match(refused.stderr, /shard-1/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

function v2(o = {}) {
  return {
    schemaVersion: 2, methodVersion: 4, release: 'dev', mode: 'dev', commit: 'a'.repeat(40), runId: 'dev-x', planHash: `sha256:${'f'.repeat(64)}`, planRow: 1,
    track: 'app-builds', scenario: 'calc', scenarioVersion: `sha256:${'d'.repeat(64)}`, set: 'tuning', setup: 'cli-plus-skills', model: 'claude-sonnet-5.5', modelReported: null,
    trial: 1, copy: 1, attempt: 1, retryReasons: [], startedAt: '2026-12-09T10:00:00Z', outcome: 'valid', passed: true, improvements: { met: 0, total: 0 },
    checks: [{ id: 'builds', kind: 'required', category: 'works', passed: true }], usage: { tokens: { input: 1, output: 1, cacheRead: 0 }, nanoAiu: 1e9, wallClockMs: 1 },
    fingerprint: { winappVersion: '0.9.0-dev', plugins: { winapp: 'b'.repeat(40) } }, machine: { box: 'box-1' }, ...o,
  };
}

test('a dev run folder is found by its plan.json, not its name; noise copies load but never count', () => {
  const root = mkdtempSync(join(tmpdir(), 'dash-v2dev-'));
  try {
    const shard = join(root, 'runs', 'dev-x', 'shard-1');
    mkdirSync(join(shard, 'trials', 'app-builds'), { recursive: true });
    writeFileSync(join(shard, 'plan.json'), JSON.stringify({ release: 'dev', mode: 'dev', rows: [{ track: 'app-builds', scenario: 'calc', setup: 'cli-plus-skills', model: 'claude-sonnet-5.5', trial: 1, copy: 1 }] }));
    writeFileSync(join(shard, 'trials', 'app-builds', 'calc__cli-plus-skills__claude-sonnet-5.5__1.json'), JSON.stringify(v2()));
    writeFileSync(join(shard, 'trials', 'app-builds', 'calc__cli-plus-skills__claude-sonnet-5.5__1__copy2.json'),
      JSON.stringify(v2({ copy: 2, noise: 'same-box', outcome: 'harness-error', passed: false, error: 'Desktop locked' })));
    // run.ps1's own files sit beside the trials; publish-results.ps1's index.json counts every copy.
    for (const f of ['state.json', 'status.json', 'shard-manifest.json']) writeFileSync(join(shard, f), JSON.stringify({ runId: 'dev-x' }));
    writeFileSync(join(shard, 'index.json'), JSON.stringify({ schemaVersion: 2, trialCount: 2, trials: [] }));
    const { releases, warnings } = loadData([root]);
    assert.deepEqual(warnings, []);
    const list = releases.get('dev');
    assert.equal(list.length, 2);
    const [measured, copy] = list;
    assert.equal(measured.benchmark, 'apps');
    assert.equal(measured.arm, 'cli-plus-skills');
    assert.equal(measured.winappVersion, '0.9.0-dev');
    assert.equal(measured.pluginsCommit, 'b'.repeat(40));
    assert.equal(copy.noiseCopy, true);
    const r = aggregateRelease('dev', list);
    assert.equal(r.trialCount, 1);
    assert.equal(r.benchmarks.apps.headline['cli-plus-skills'].all.total, 1);

    // Health still counts the failed noise copy, so it is never hidden.
    const h = runHealth(list, loadData([root]).runs.get('dev')).tracks.apps;
    assert.deepEqual([h.measured, h.noiseCopies, h.noiseCopiesNotValid, h.planned, h.missing], [1, 1, 1, 1, 0]);
    assert.equal(h.verdict.level, 'care');
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('health: a release that ran another winapp is not reliable; a matching complete one is', () => {
  const rel = (version) => [v2({ release: 'v0.9.0', mode: 'release', fingerprint: { winappVersion: version, plugins: {} } })].map(normalizeTrial);
  const bad = runHealth(rel('0.8.3'), []).tracks.apps;
  assert.equal(bad.freshness.state, 'mismatch');
  assert.match(bad.verdict.text, /^Not reliable: Trials ran winapp 0\.8\.3, not 0\.9\.0/);
  const good = runHealth(rel('0.9.0+abc'), []).tracks.apps;
  assert.equal(good.verdict.level, 'good');
});

test('health: a complete run with too many harness errors says so, not that 0 trials are missing', () => {
  const plan = { rows: [1, 2].map((trial) => ({ track: 'app-builds', scenario: 'calc', setup: 'cli-plus-skills', model: 'claude-sonnet-5.5', trial, copy: 1 })) };
  const trials = [v2(), v2({ trial: 2, outcome: 'harness-error', passed: false, error: 'Desktop locked' })].map(normalizeTrial);
  const h = runHealth(trials, [{ plan }]).tracks.apps;
  assert.equal(h.completeness.state, 'complete');
  assert.equal(h.verdict.level, 'bad');
  assert.doesNotMatch(h.verdict.text, /have no result yet/);
  assert.match(h.verdict.text, /1 of 2 trials ended in a harness error/);
});

test('health: skill loading counts n/a and timed-out prompts as left out of routing, not as agent failures', () => {
  const routing = (status) => ({ id: 'routing', kind: 'required', category: 'works', passed: status === 'pass', detail: `status=${status}; cohort=implicit; loaded=`, ...(status === 'n/a' ? { notMeasured: true } : {}) });
  const sl = (i, status, outcome = 'valid') => normalizeTrial(v2({ track: 'skill-loading', scenario: `p${i}`, outcome, passed: status === 'pass', checks: [routing(status)] }));
  const h = runHealth([sl(1, 'pass'), sl(2, 'fail'), sl(3, 'n/a'), sl(4, 'n/a'), sl(5, 'fail', 'timed-out'), sl(6, 'fail', 'harness-error')], []).tracks['skill-loading'];
  assert.deepEqual(h.leftOut, { na: 2, timedOut: 1 });
  assert.deepEqual([h.valid, h.harnessErrors], [4, 1]);
});