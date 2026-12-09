import { test } from 'node:test';
import assert from 'node:assert/strict';
import { claimLabel, compareMetric, holm, pairedChanges, signFlipP } from '../lib/claims.mjs';

// perScenario rows as aggregateBenchmark builds them, from { app: { model: [without, with] } }.
function rows(spec) {
  return Object.entries(spec).map(([scenario, byModel]) => {
    const cell = (i) => ({ byModel: Object.fromEntries(Object.entries(byModel).map(([m, v]) => [m, { valid: 3, r: v[i] }])) });
    return { scenario, cells: { barebones: cell(0), 'cli-plus-skills': cell(1) } };
  });
}
const opts = { baseArm: 'barebones', withArm: 'cli-plus-skills' };
const apps = (n, f) => Object.fromEntries(Array.from({ length: n }, (_, i) => [`app${i}`, f(i)]));
const label = (spec, o = {}) => {
  const st = compareMetric(rows(spec), Object.keys(Object.values(spec)[0]), 'r', { ...opts, ...o });
  return { st, l: claimLabel({ ...st, p: st.pRaw }, o) };
};

test('sign-flip p is exact: every app better gives 2 of 2^n flips', () => {
  assert.equal(signFlipP([0.1, 0.1, 0.1, 0.1, 0.1]), 2 / 32);
  assert.equal(signFlipP(Array(12).fill(0.1)), 2 / 4096);
  assert.equal(signFlipP([]), null);
});

test('Holm adjusts a fixed family step-down', () => {
  assert.deepEqual(holm([0.01, 0.04, 0.03, null]).map((x) => x && +x.toFixed(4)), [0.03, 0.06, 0.06, null]);
});

test('each app counts once: its models are averaged, never counted as separate tests', () => {
  const { units, perModel } = pairedChanges(rows({ a: { m1: [0.5, 0.7], m2: [0.5, 0.5] } }), ['m1', 'm2'], 'r', opts);
  assert.deepEqual(units.map((u) => [u.scenario, +u.diff.toFixed(3), u.models]), [['a', 0.1, 2]]);
  assert.deepEqual(perModel.m1.diffs.map((x) => +x.toFixed(3)), [0.2]);
});

test('labels follow the spec thresholds and say what is missing', () => {
  const up = (i) => ({ m1: [0.5, 0.6 + (i % 3) * 0.01] });
  assert.equal(label(apps(12, up)).l.text, 'Clearly better');
  const eleven = label(apps(11, up)).l;
  assert.equal(eleven.text, 'Not enough evidence yet');
  assert.equal(eleven.sentence, 'Not enough evidence yet: 11 won, 0 tied, 0 lost (p < 0.001). Needs at least 12 apps for any label; only 11 compared.');
  assert.equal((eleven.sentence.match(/p [=<]/g) ?? []).length, 1, 'p is said once');
  assert.doesNotMatch(eleven.sentence, /pts|×/, 'a label sentence never carries a change pooled across models');
  const down = label(apps(12, (i) => ({ m1: [0.6, 0.5 - (i % 3) * 0.01] }))).l;
  assert.equal(down.text, 'Clearly worse');
  const flat = label(apps(12, (i) => ({ m1: [0.5, 0.5 + (i % 2 ? 0.004 : -0.004)] }))).l;
  assert.equal(flat.text, 'No meaningful difference');
  const one = label({ a: { m1: [0.5, 0.5] } }).l;
  assert.equal(one.text, 'Not enough evidence yet', 'one app never earns "No meaningful difference"');
  // Cost is compared as a ratio (a loss when it costs more) but never labeled: there is no noise floor for it yet.
  const cost = compareMetric(rows(apps(12, () => ({ m1: [10, 12] }))), ['m1'], 'r', { ...opts, ratio: true, lowerIsBetter: true });
  assert.deepEqual(cost.wtl, { wins: 0, ties: 0, losses: 12 });
  assert.equal(+Math.exp(cost.perModel.m1.change).toFixed(2), 1.2);
});

test('a not-enough sentence names what each stronger label needs, saying p once', () => {
  const st = { n: 12, effect: 0.05, ci95: [-0.05, 0.15], ci90: [-0.04, 0.14], p: 0.72, wtl: { wins: 5, ties: 5, losses: 2 } };
  assert.equal(claimLabel(st).sentence, 'Not enough evidence yet: 5 won, 5 tied, 2 lost (p = 0.72). Needs p below 0.05 for "Likely"; the range is too wide to call it "No meaningful difference".');
});