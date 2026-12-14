#!/usr/bin/env node
// The completeness rules for a benchmark run, in one place. run.ps1 and collect.ps1 (through RunPlan.psm1),
// publish-results.ps1 and the dashboard build all use this file, so they can never disagree about whether a run
// is complete.
//
//   node integrity.mjs --plan plan.json --trials <folder> [--policy run-config.json] [--shard N] [--shard-only]
//   node integrity.mjs --release-folder <folder> [--policy run-config.json]
// prints the verdict as JSON. Exit code 0 always; read `verdict`.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));

export const rowKey = (r) => [r.track, r.scenario, r.setup, r.model, r.trial, r.copy].join('|');
const cellKey = (r) => [r.track, r.scenario, r.setup, r.model].join('|');

export function readTrialFolder(dir) {
  const out = [];
  const walk = (d) => {
    for (const e of readdirSync(d, { withFileTypes: true })) {
      const p = join(d, e.name);
      if (e.isDirectory()) walk(p);
      else if (e.name.endsWith('.json')) {
        // One empty or corrupt trial file makes the run incomplete; it must not stop the whole check.
        try {
          const trial = JSON.parse(readFileSync(p, 'utf8'));
          if (trial === null || typeof trial !== 'object' || Array.isArray(trial)) throw new Error('not a JSON object');
          out.push({ path: p, trial });
        } catch (err) { out.push({ path: p, error: err.message }); }
      }
    }
  };
  if (existsSync(dir) && statSync(dir).isDirectory()) walk(dir);
  return out;
}

// Splits readTrialFolder's results into parsed trials and a problem for each file that couldn't be read.
export function splitTrialFiles(dir, files) {
  const name = (p) => relative(dir, p).split('\\').join('/');
  return {
    trials: files.filter((f) => !f.error).map((f) => f.trial),
    unreadable: files.filter((f) => f.error).map((f) => `Trial file ${name(f.path)} is not valid JSON (${f.error}).`),
  };
}

// plan: plan.json (rows already filtered to the shard when checking one box). trials: parsed trial files.
// policy: { maxFinalHarnessErrorShare, minValidTrialsPerCell }. unreadable: problems for trial files that aren't valid JSON. shardOnly: skip the per-cell minimum,
// because one cell's trials are spread over several boxes.
export function checkCompleteness(plan, trials, policy, { shardOnly = false, unreadable = [] } = {}) {
  const problems = [...unreadable];
  const byKey = new Map();
  for (const t of trials) {
    const k = rowKey(t);
    if (byKey.has(k)) problems.push(`Two trial files for ${k}.`);
    byKey.set(k, t);
  }
  const planned = plan.rows ?? [];
  const plannedKeys = new Set(planned.map(rowKey));
  const missing = planned.map(rowKey).filter((k) => !byKey.has(k));
  for (const k of [...byKey.keys()].filter((k) => !plannedKeys.has(k)).sort()) problems.push(`Trial ${k} is not in the plan.`);
  const present = [...byKey.values()].filter((t) => plannedKeys.has(rowKey(t)));

  const valid = present.filter((t) => t.outcome === 'valid').length;
  const harness = present.filter((t) => t.outcome === 'harness-error');
  const agentFailures = present.filter((t) => t.outcome !== 'valid' && t.outcome !== 'harness-error').length;
  const retried = present.filter((t) => (t.attempt ?? 1) > 1).length;

  // A failed build or crashed app is a real result for its setup; only harness errors leave a gap. A dev plan with
  // fewer trials per cell than the minimum needs only what it planned, and so does the skill-loading track, which plans
  // one trial per prompt by design. Every other release cell needs the full minimum.
  const cells = new Map();
  const plannedPerCell = new Map();
  for (const r of planned.filter((r) => r.copy === 1)) { cells.set(cellKey(r), 0); plannedPerCell.set(cellKey(r), (plannedPerCell.get(cellKey(r)) ?? 0) + 1); }
  for (const t of present.filter((t) => t.copy === 1 && t.outcome !== 'harness-error')) cells.set(cellKey(t), (cells.get(cellKey(t)) ?? 0) + 1);
  const need = (k) => (plan.mode === 'release' && !k.startsWith('skill-loading|') ? policy.minValidTrialsPerCell : Math.min(policy.minValidTrialsPerCell, plannedPerCell.get(k) ?? 0));
  const thinCells = shardOnly ? [] : [...cells].filter(([k, n]) => n < need(k)).map(([k]) => k).sort();

  const uniq = (xs) => [...new Set(xs)];
  const fingerprints = uniq(present.map((t) => t.fingerprint?.hash ?? null));
  const planHashes = uniq(present.map((t) => t.planHash));
  const modes = uniq(present.map((t) => t.mode));
  const releases = uniq(present.map((t) => t.release));
  const offProfile = present.filter((t) => !t.machine?.profile?.matches);
  const notV2 = present.filter((t) => t.schemaVersion !== 2);

  if (missing.length) problems.push(`${missing.length} planned trial(s) have no trial file.`);
  const maxHarness = Math.floor(policy.maxFinalHarnessErrorShare * planned.length);
  if (harness.length > maxHarness) problems.push(`${harness.length} trial(s) ended in a harness error after retries; at most ${maxHarness} (${Math.round(100 * policy.maxFinalHarnessErrorShare)}% of ${planned.length} planned) are allowed.`);
  if (thinCells.length) problems.push(`${thinCells.length} cell(s) have fewer than ${policy.minValidTrialsPerCell} measured trials (harness errors don't count).`);
  if (fingerprints.length > 1) problems.push(`Trials ran with ${fingerprints.length} different version fingerprints; one run must use one set of versions.`);
  if (planHashes.length > 1 || (planHashes.length === 1 && planHashes[0] !== plan.planHash)) problems.push('Some trials come from a different plan than plan.json.');
  if (notV2.length) problems.push(`${notV2.length} trial file(s) are not schema version 2.`);
  if (plan.mode === 'release') {
    if (present.length && (modes.length !== 1 || modes[0] !== 'release')) problems.push('Some trials were not run in release mode.');
    if (present.length && (releases.length !== 1 || releases[0] !== plan.release)) problems.push(`Some trials are not from release ${plan.release}.`);
    if (offProfile.length) problems.push(`${offProfile.length} trial(s) ran on a box that doesn't match runner-profile.json.`);
  }
  return {
    verdict: problems.length ? 'incomplete' : 'complete',
    problems,
    planned: planned.length,
    valid,
    agentFailures,
    harnessErrors: harness.length,
    missing: missing.length,
    retriedTrials: retried,
    cellsBelowMinimum: thinCells,
    missingTrials: missing,
    harnessErrorTrials: harness.map((t) => `${rowKey(t)}: ${t.error ?? ''}`),
    fingerprints,
    planHash: plan.planHash,
  };
}

// Whether a release folder (plan.json, manifest.json, trials\) may be published or shown as a release.
// Recomputes completeness rather than trusting manifest.json, and refuses a manifest that disagrees.
export function checkReleaseFolder(dir, { knownMethodVersions = null, policy = null } = {}) {
  const problems = [];
  const need = (f) => {
    const p = join(dir, f);
    if (!existsSync(p)) { problems.push(`${f} is missing.`); return null; }
    try { return JSON.parse(readFileSync(p, 'utf8')); } catch (e) { problems.push(`${f} is not valid JSON (${e.message}).`); return null; }
  };
  const plan = need('plan.json');
  const manifest = need('manifest.json');
  if (!plan || !manifest) return { ok: false, problems };
  const pol = policy ?? JSON.parse(readFileSync(join(here, 'run-config.json'), 'utf8')).completeness;
  const trialsDir = join(dir, 'trials');
  const { trials, unreadable } = splitTrialFiles(trialsDir, readTrialFolder(trialsDir));
  const result = checkCompleteness(plan, trials, pol, { unreadable });
  if (plan.mode !== 'release') problems.push(`plan.json is a ${plan.mode} run; only release runs are published.`);
  problems.push(...result.problems);
  if (manifest.verdict !== 'complete') problems.push(`manifest.json says the run is ${manifest.verdict}.`);
  if (manifest.verdict !== result.verdict || manifest.planHash !== plan.planHash || manifest.valid !== result.valid || manifest.planned !== result.planned) {
    problems.push('manifest.json does not match the trial files (recomputed counts differ).');
  }
  if (knownMethodVersions && !knownMethodVersions.includes(plan.methodVersion)) problems.push(`Method version ${plan.methodVersion} is not in method-changes.json.`);
  return { ok: problems.length === 0, problems, result, plan, manifest };
}

function main(argv) {
  const opt = { policy: join(here, 'run-config.json'), policyGiven: false };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--plan') opt.plan = argv[++i];
    else if (a === '--trials') opt.trials = argv[++i];
    else if (a === '--policy') { opt.policy = argv[++i]; opt.policyGiven = true; }
    else if (a === '--shard') opt.shard = Number(argv[++i]);
    else if (a === '--shard-only') opt.shardOnly = true;
    else if (a === '--release-folder') opt.releaseFolder = argv[++i];
    else throw new Error(`Unknown argument ${a}`);
  }
  if (opt.releaseFolder) {
    // publish-results.ps1 passes the run-config.json from the run's harness commit; without it, this checkout's applies.
    let policy = null;
    if (opt.policyGiven) { const cfg = JSON.parse(readFileSync(opt.policy, 'utf8')); policy = cfg.completeness ?? cfg; }
    const r = checkReleaseFolder(resolve(opt.releaseFolder), { policy });
    process.stdout.write(JSON.stringify({ ok: r.ok, problems: r.problems, result: r.result ?? null }, null, 2));
    return;
  }
  const plan = JSON.parse(readFileSync(opt.plan, 'utf8'));
  if (opt.shard) plan.rows = plan.rows.filter((r) => r.shard === opt.shard);
  const cfg = JSON.parse(readFileSync(opt.policy, 'utf8'));
  const { trials, unreadable } = splitTrialFiles(opt.trials, readTrialFolder(opt.trials));
  process.stdout.write(JSON.stringify(checkCompleteness(plan, trials, cfg.completeness ?? cfg, { shardOnly: !!opt.shardOnly, unreadable }), null, 2));
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main(process.argv.slice(2));
