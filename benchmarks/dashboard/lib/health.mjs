// Run health for the top of every page: what was planned, what ran, what failed for reasons that aren't the
// agent's, whether the run tested the release it is shown as, and one trust verdict per track. Pure functions.
import { TRACK_BENCHMARK } from './load.mjs';

// Harness errors after retries may be at most this share of planned trials (spec §3.1).
export const MAX_HARNESS_ERROR_SHARE = 0.02;

const BENCHMARK_TRACK = Object.fromEntries(Object.entries(TRACK_BENCHMARK).map(([k, v]) => [v, k]));
const trialKey = (track, t) => [track, t.scenario, t.setup ?? t.arm, t.model, t.trial].join('|');
const uniq = (xs) => [...new Set(xs.filter(Boolean))].sort();
const versionBase = (v) => String(v).replace(/^v/, '').split('+')[0];

// trials: every trial of one entry, including A/A noise copies. runs: the entry's folders from loadData.
export function runHealth(trials, runs = [], { generatedAt = new Date().toISOString() } = {}) {
  const releases = uniq(trials.map((t) => t.release));
  const release = releases.length === 1 && releases[0] !== 'dev' ? releases[0] : null;
  const plans = runs.map((r) => r.plan).filter(Boolean);
  const manifests = runs.map((r) => r.manifest).filter(Boolean);
  const plannedRows = new Map();
  for (const p of plans) for (const row of p.rows ?? []) if ((row.copy ?? 1) === 1) plannedRows.set([row.track, row.scenario, row.setup, row.model, row.trial].join('|'), row);

  const tracks = {};
  for (const benchmark of uniq(trials.map((t) => t.benchmark))) {
    const track = BENCHMARK_TRACK[benchmark] ?? benchmark;
    const all = trials.filter((t) => t.benchmark === benchmark);
    const measured = all.filter((t) => !t.noiseCopy);
    const copies = all.filter((t) => t.noiseCopy);
    const harness = measured.filter((t) => t.outcome === 'harness-error').length;
    const valid = measured.filter((t) => t.outcome === 'valid').length;
    const plannedHere = [...plannedRows.entries()].filter(([, r]) => r.track === track);
    // A track no plan mentions has no plan: its missing trials can't be counted.
    const planned = plannedHere.length ? plannedHere.length : null;
    const present = new Set(measured.map((t) => trialKey(track, t)));
    const missing = planned == null ? null : plannedHere.filter(([k]) => !present.has(k)).length;
    const harnessShare = harness / Math.max(planned ?? 0, measured.length, 1);

    let completeness;
    if (release) completeness = { state: 'complete', text: manifests.length ? 'Complete: the build checked plan.json and manifest.json.' : 'Complete: the build checked it.' };
    else if (planned == null) completeness = { state: 'unknown', text: 'No plan.json, so missing trials can’t be counted.' };
    else if (missing === 0 && harnessShare <= MAX_HARNESS_ERROR_SHARE) completeness = { state: 'complete', text: `Every one of the ${planned} planned trials has a result.` };
    else completeness = { state: 'incomplete', text: `${missing} of ${planned} planned trials have no result yet.` };

    const versions = uniq(measured.map((t) => t.winappVersion));
    const plugins = uniq(measured.map((t) => t.pluginsCommit));
    const commits = uniq(measured.map((t) => t.commit));
    const last = measured.map((t) => t.startedAt).filter(Boolean).sort().at(-1) ?? null;
    const ageDays = last ? Math.max(0, Math.floor((Date.parse(generatedAt) - Date.parse(last)) / 86400000)) : null;
    let freshness;
    if (!release) freshness = { state: 'dev', text: `Development run: not compared with a release. Tested ${versions.length ? `winapp ${versions.join(', ')}` : `commit ${commits.map((c) => c.slice(0, 8)).join(', ') || 'not recorded'}`}.` };
    else if (!versions.length) freshness = { state: 'unknown', text: `The trials don’t record which winapp they ran, so this can’t be checked against ${release}.` };
    else if (versions.every((v) => versionBase(v) === versionBase(release))) freshness = { state: 'match', text: `Every trial ran winapp ${versionBase(release)}, the release shown.` };
    else freshness = { state: 'mismatch', text: `Trials ran winapp ${versions.join(', ')}, not ${versionBase(release)}.` };

    const bad = [], care = [];
    if (harnessShare > MAX_HARNESS_ERROR_SHARE) bad.push(`${harness} of ${planned ?? measured.length} trials ended in a harness error (the limit is ${Math.round(MAX_HARNESS_ERROR_SHARE * 100)}%)`);
    if (completeness.state === 'incomplete') bad.push(completeness.text.replace(/\.$/, ''));
    if (freshness.state === 'mismatch') bad.push(freshness.text.replace(/\.$/, ''));
    if (!release) care.push('development run, so every label is provisional');
    if (completeness.state === 'unknown') care.push('no plan, so missing trials can’t be counted');
    if (freshness.state === 'unknown') care.push('the winapp version wasn’t recorded');
    const level = bad.length ? 'bad' : care.length ? 'care' : 'good';
    const lead = { bad: 'Not reliable', care: 'Use with care', good: 'Reliable' }[level];
    const reasons = bad.length ? bad : care.length ? care : [`complete release run, ${harness ? `${harness} harness error${harness === 1 ? '' : 's'} (within the limit)` : 'no harness errors'}, and every trial tested this release`];
    tracks[benchmark] = {
      track, total: all.length, measured: measured.length, noiseCopies: copies.length, noiseCopiesNotValid: copies.filter((t) => t.outcome !== 'valid').length,
      valid, agentFailures: measured.length - valid - harness, harnessErrors: harness, harnessShare, retried: measured.filter((t) => (t.attempt ?? 1) > 1).length,
      // Skill loading has no agent failures: n/a and timed-out prompts are left out of the routing rate instead.
      ...(benchmark === 'skill-loading' ? { leftOut: {
        na: measured.filter((t) => t.outcome === 'valid' && (t.checks ?? []).some((c) => c.id === 'routing' && (c.notMeasured || /status=n\/a/.test(c.detail ?? '')))).length,
        timedOut: measured.filter((t) => t.outcome === 'timed-out').length,
      } } : {}),
      planned, missing, completeness, freshness: { ...freshness, versions, plugins, commits, lastStartedAt: last, ageDays },
      verdict: { level, text: `${lead}: ${reasons.join('; ')}.` },
    };
  }
  return { release, provisional: !release, tracks };
}
