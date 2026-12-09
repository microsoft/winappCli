// Claim labels (spec §4): paired per-app changes, an exact sign-flip test, bootstrap ranges, Holm and
// Benjamini-Hochberg corrections, and one label with one plain sentence per comparison. Pure functions.

// The smallest change worth calling real until an A/A run measures one: 3 points on a rate, 3% on a ratio.
export const NOISE_FLOOR = 0.03;
// Units every label but "Not enough evidence yet" needs (spec §4.3): apps for app builds, and scenarios that
// survived calibration for a skill. Below the scenario minimum a skill shows "Not measured yet" (decided Dec 8, 2026).
export const MIN_APPS_FOR_LABEL = 12;
export const MIN_SCENARIOS_FOR_CLAIM = 10;
// A paired change smaller than this counts as a tie in W/T/L (it rounds to 0 points).
export const TIE = 0.005;

// Deterministic PRNG so every build gives the same ranges and p-values.
export function mulberry32(seed) {
  return () => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const meanOf = (xs) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : null);

// Two-sided sign-flip test: the share of the 2^n ways of flipping each app's change whose mean is at least
// as far from zero as the observed one. Exact for up to 20 apps, otherwise 100,000 seeded random flips.
export function signFlipP(diffs, { exactMax = 20, draws = 100000, seed = 1 } = {}) {
  const d = diffs.filter((x) => Number.isFinite(x));
  if (!d.length) return null;
  const obs = Math.abs(d.reduce((a, b) => a + b, 0)) - 1e-12;
  if (d.length <= exactMax) {
    let hits = 0;
    const n = d.length, total = 2 ** n;
    for (let mask = 0; mask < total; mask++) {
      let s = 0;
      for (let i = 0; i < n; i++) s += mask & (1 << i) ? -d[i] : d[i];
      if (Math.abs(s) >= obs) hits++;
    }
    return hits / total;
  }
  const rand = mulberry32(seed);
  let hits = 0;
  for (let k = 0; k < draws; k++) {
    let s = 0;
    for (const x of d) s += rand() < 0.5 ? -x : x;
    if (Math.abs(s) >= obs) hits++;
  }
  return (hits + 1) / (draws + 1);
}

// Percentile bootstrap interval of the mean, resampling apps.
export function bootstrapRange(diffs, level = 0.95, { resamples = 5000, seed = 1 } = {}) {
  const d = diffs.filter((x) => Number.isFinite(x));
  if (!d.length) return null;
  const rand = mulberry32(seed);
  const boots = new Float64Array(resamples);
  for (let i = 0; i < resamples; i++) {
    let s = 0;
    for (let j = 0; j < d.length; j++) s += d[Math.floor(rand() * d.length)];
    boots[i] = s / d.length;
  }
  boots.sort();
  const a = (1 - level) / 2;
  return [boots[Math.floor(resamples * a)], boots[Math.ceil(resamples * (1 - a)) - 1]];
}

// Holm's step-down adjustment: controls the chance of any false claim in a fixed family.
export function holm(ps) {
  const idx = ps.map((p, i) => [p, i]).filter(([p]) => p != null).sort((a, b) => a[0] - b[0]);
  const out = ps.map(() => null);
  let run = 0;
  idx.forEach(([p, i], k) => { run = Math.max(run, Math.min(1, (idx.length - k) * p)); out[i] = run; });
  return out;
}

// Benjamini-Hochberg: controls the share of wrong claims in a family that grows (one comparison per skill).
export function benjaminiHochberg(ps) {
  const idx = ps.map((p, i) => [p, i]).filter(([p]) => p != null).sort((a, b) => a[0] - b[0]);
  const out = ps.map(() => null);
  const m = idx.length;
  let run = 1;
  for (let k = m - 1; k >= 0; k--) {
    const [p, i] = idx[k];
    run = Math.min(run, (p * m) / (k + 1));
    out[i] = Math.min(1, run);
  }
  return out;
}

export function winsTiesLosses(diffs, { lowerIsBetter = false } = {}) {
  let w = 0, t = 0, l = 0;
  for (const x of diffs) {
    const v = lowerIsBetter ? -x : x;
    if (Math.abs(v) < TIE) t++;
    else if (v > 0) w++;
    else l++;
  }
  return { wins: w, ties: t, losses: l };
}

// Paired changes for one metric. A cell is one app on one model; its change is `withArm` minus `baseArm`
// (for a ratio metric, the log of with ÷ without). Each app is one unit: its change is the mean of its models'
// changes, so the same app on several models is not counted as several tests (spec §4.1).
// perScenario: aggregateBenchmark's rows. Returns { units, perModel } where perModel[m] has the paired
// app means of each arm and the per-app changes on that model only.
export function pairedChanges(perScenario, models, key, { baseArm, withArm, ratio = false } = {}) {
  const units = [];
  const perModel = Object.fromEntries(models.map((m) => [m, { without: [], with: [], diffs: [], apps: [] }]));
  for (const s of perScenario) {
    const cellDiffs = [];
    for (const m of models) {
      const o = s.cells[baseArm]?.byModel[m], w = s.cells[withArm]?.byModel[m];
      const ov = o?.valid ? o[key] : null, wv = w?.valid ? w[key] : null;
      if (ov == null || wv == null) continue;
      if (ratio && (!(ov > 0) || !(wv > 0))) continue;
      const d = ratio ? Math.log(wv / ov) : wv - ov;
      cellDiffs.push(d);
      const pm = perModel[m];
      pm.without.push(ov); pm.with.push(wv); pm.diffs.push(d); pm.apps.push(s.scenario);
    }
    if (cellDiffs.length) units.push({ scenario: s.scenario, diff: meanOf(cellDiffs), models: cellDiffs.length });
  }
  return { units, perModel };
}

const LABELS = {
  clear: { better: 'Clearly better', worse: 'Clearly worse' },
  likely: { better: 'Likely better', worse: 'Likely worse' },
};

const pEq = (p) => (p != null && p < 0.001 ? 'p < 0.001' : `p = ${pText(p)}`);
const cap1 = (s) => s[0].toUpperCase() + s.slice(1);
const pText = (p) => (p == null ? 'n/a' : p < 0.001 ? '< 0.001' : p.toFixed(p < 0.01 ? 3 : 2));

// One label for one comparison, from the fixed thresholds in spec §4.3. Returns the label key
// (clear | likely | none | not-enough), its display text, its direction and one plain sentence that
// also says what is missing for a stronger label.
// Rates only: cost has no noise floor until an A/A run measures one, so it is never labeled.
// stats: { n, effect, ci95, ci90, p (already corrected), wtl }. opts: { minUnits, unit, complete }.
export function claimLabel(stats, { minUnits = MIN_APPS_FOR_LABEL, unit = 'app', complete = true, floor = NOISE_FLOOR } = {}) {
  const { n = 0, effect = null, ci95 = null, ci90 = null, p = null, wtl = { wins: 0, ties: 0, losses: 0 } } = stats;
  const units = (k) => `${k} ${unit}${k === 1 ? '' : 's'}`;
  const floorText = `±${Math.round(floor * 100)} points`;
  // No pooled change in the sentence: a label row carries only units, wins, ties, losses and p.
  const evidence = n ? `${wtl.wins} won, ${wtl.ties} tied, ${wtl.losses} lost (${pEq(p)})` : `no ${unit} had both setups`;
  const size = effect == null ? 0 : Math.abs(effect);
  const bigEnough = size >= floor;
  const enough = n >= minUnits;
  const up = effect > 0;
  const dir = up ? 'better' : 'worse';
  const lim = floor;
  const missing = [];
  if (!complete) missing.push('the run is not complete');
  if (!enough) missing.push(`needs at least ${minUnits} ${unit}s for any label; only ${n} compared`);

  if (complete && enough && p != null && p < 0.01 && bigEnough && ci95 && (ci95[0] > 0 || ci95[1] < 0)) {
    return { key: 'clear', direction: dir, text: LABELS.clear[dir], sentence: `${LABELS.clear[dir]}: ${evidence}.` };
  }
  if (complete && enough && p != null && p < 0.05 && bigEnough) {
    const need = [p >= 0.01 ? 'p below 0.01' : null, ci95 && ci95[0] <= 0 && ci95[1] >= 0 ? 'a 95% range that excludes no change' : null].filter(Boolean);
    return { key: 'likely', direction: dir, text: LABELS.likely[dir], sentence: `${LABELS.likely[dir]}: ${evidence}. Needs ${need.join(' and ') || 'a larger change'} for "Clear".` };
  }
  if (complete && enough && ci90 && ci90[0] > -lim && ci90[1] < lim) {
    return { key: 'none', direction: null, text: 'No meaningful difference', sentence: `No meaningful difference: ${evidence}. The 90% range lies inside ${floorText}.` };
  }
  if (enough && n && p != null && p >= 0.05) missing.push('needs p below 0.05 for "Likely"');
  if (enough && n && !bigEnough) missing.push(`the change is inside the noise floor (${floorText})`);
  if (enough && n && ci90 && !(ci90[0] > -lim && ci90[1] < lim)) missing.push('the range is too wide to call it "No meaningful difference"');
  return { key: 'not-enough', direction: null, text: 'Not enough evidence yet', sentence: `Not enough evidence yet: ${evidence}. ${cap1(missing.join('; ') || `needs more ${unit}s`)}.` };
}

// Every statistic for one metric: label row (W/T/L across apps, p, label) and per-model rows (paired app
// means, change and 95% range on that model alone). The label row carries no pooled percentage.
export function compareMetric(perScenario, models, key, { baseArm, withArm, ratio = false, lowerIsBetter = false, seed = 1 } = {}) {
  const { units, perModel } = pairedChanges(perScenario, models, key, { baseArm, withArm, ratio });
  const diffs = units.map((u) => u.diff);
  const rows = {};
  for (const m of models) {
    const pm = perModel[m];
    if (!pm.diffs.length) continue;
    const change = meanOf(pm.diffs);
    rows[m] = {
      apps: pm.diffs.length,
      without: meanOf(pm.without),
      with: meanOf(pm.with),
      change,
      ci95: bootstrapRange(pm.diffs, 0.95, { seed }),
      ...winsTiesLosses(pm.diffs, { lowerIsBetter }),
      cells: pm.apps.map((app, i) => ({ app, without: pm.without[i], with: pm.with[i], diff: pm.diffs[i] })),
    };
  }
  return {
    n: units.length,
    effect: meanOf(diffs),
    ci95: bootstrapRange(diffs, 0.95, { seed }),
    ci90: bootstrapRange(diffs, 0.90, { seed }),
    pRaw: signFlipP(diffs, { seed }),
    wtl: winsTiesLosses(diffs, { lowerIsBetter }),
    perApp: units,
    perModel: rows,
  };
}
