// Finds release folders under one or more data roots and reads their trial files.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, basename } from 'node:path';
import { checkTrial, isReleaseName } from './aggregate.mjs';

// Files next to the trials of a schema 2 run that are not trials.
export const RUN_FILES = new Set(['plan.json', 'manifest.json', 'index.json', 'run-config.json', 'timings.json', 'preflight.json', 'finished.json', 'stopped.json']);

// A schema 2 run folder (a collected release, or one box's shard of a run): plan.json and a trials folder.
export function isRunFolder(dir) {
  return existsSync(join(dir, 'plan.json')) && statSync(join(dir, 'trials'), { throwIfNoEntry: false })?.isDirectory() === true;
}

// Schema 2 track -> the benchmark name the dashboard uses.
export const TRACK_BENCHMARK = { 'app-builds': 'apps', 'skill-scenarios': 'tasks', 'skill-loading': 'skill-loading' };

// A release folder is a folder named `dev` or `vX.Y.Z` that holds JSON files, or a schema 2 run folder
// (plan.json and trials\<track>\*.json), whatever its name. It may sit directly under a root
// (`<root>\v0.7.1`, the benchmark-data layout) or up to three levels deeper (`<root>\apps\dev`,
// `<root>\runs\<run>\shard-1`). The benchmark comes from each file, not the folder.
export function findReleaseFolders(root, depth = 0) {
  const found = [];
  let entries;
  try {
    entries = readdirSync(root, { withFileTypes: true });
  } catch (e) {
    throw new Error(`Cannot read data folder ${root}: ${e.message}`);
  }
  const run = isRunFolder(root);
  if (run || (isReleaseName(basename(root)) && entries.some((e) => e.isFile() && e.name.endsWith('.json')))) {
    found.push(root);
  }
  if (depth < 3 && !run) {
    for (const e of entries) if (e.isDirectory() && !e.name.startsWith('.')) found.push(...findReleaseFolders(join(root, e.name), depth + 1));
  }
  return found;
}

// The release a folder holds: its name for `dev` and `vX.Y.Z` folders, else plan.json's release.
export function folderRelease(dir) {
  if (isReleaseName(basename(dir))) return basename(dir);
  try {
    const plan = JSON.parse(readFileSync(join(dir, 'plan.json'), 'utf8'));
    if (typeof plan.release === 'string' && isReleaseName(plan.release)) return plan.release;
  } catch { /* fall through */ }
  return 'dev';
}

// Every trial file in a folder: its own *.json (schema 1) and trials\<track>\*.json (schema 2). A schema 2 run
// folder's own files (state.json, status.json, shard-manifest.json and the like) are not trials; only its
// index.json is read.
function trialFiles(folder) {
  const run = isRunFolder(folder);
  const out = readdirSync(folder).filter((n) => n.endsWith('.json') && (!run || n === 'index.json')).sort().map((n) => ({ path: join(folder, n), name: n }));
  const trials = join(folder, 'trials');
  if (statSync(trials, { throwIfNoEntry: false })?.isDirectory()) {
    for (const track of readdirSync(trials, { withFileTypes: true }).filter((e) => e.isDirectory()).map((e) => e.name).sort()) {
      for (const n of readdirSync(join(trials, track)).filter((x) => x.endsWith('.json')).sort()) out.push({ path: join(trials, track, n), name: `trials/${track}/${n}` });
    }
  }
  return out;
}

function readJson(path) {
  try { return JSON.parse(readFileSync(path, 'utf8')); } catch { return null; }
}

// A schema 2 trial in the shape the dashboard reads: `track` becomes `benchmark` and `setup` becomes `arm`.
// Schema 1 trials pass through unchanged.
export function normalizeTrial(t) {
  if (t?.schemaVersion !== 2) return t;
  const out = { ...t, benchmark: TRACK_BENCHMARK[t.track] ?? t.track, arm: t.setup };
  if (!t.winappVersion && t.fingerprint?.winappVersion) out.winappVersion = t.fingerprint.winappVersion;
  const plugins = Object.values(t.fingerprint?.plugins ?? {});
  if (!t.pluginsCommit && plugins.length) out.pluginsCommit = plugins[0];
  return out;
}

// Each source is a folder path, or { dir, label }. Trials are grouped into entries keyed by
// the label when one is given, otherwise by the release folder name (dev, v0.7.1). Sources
// that share a label merge into one entry, such as one run's apps and tasks results.
// Returns { releases: Map<entry key, trial[]>, labels: Set<labeled keys>, warnings: string[],
// runs: Map<entry key, { dir, release, plan, manifest }[]> } (plan and manifest are null when absent).
export function loadData(sources) {
  const releases = new Map();
  const runs = new Map();
  const labels = new Set();
  const warnings = [];
  const seen = new Map();
  for (const source of sources) {
    const root = typeof source === 'string' ? source : source.dir;
    const label = typeof source === 'string' ? null : source.label ?? null;
    if (label) labels.add(label);
    if (!statSync(root, { throwIfNoEntry: false })?.isDirectory()) throw new Error(`Data folder not found: ${root}`);
    const folders = findReleaseFolders(root);
    if (!folders.length) warnings.push(`No release folders (dev or vX.Y.Z) found under ${root}`);
    for (const folder of folders) {
      const release = folderRelease(folder);
      const entry = label ?? release;
      const list = releases.get(entry) ?? [];
      releases.set(entry, list);
      (runs.get(entry) ?? runs.set(entry, []).get(entry)).push({ dir: folder, release, plan: readJson(join(folder, 'plan.json')), manifest: readJson(join(folder, 'manifest.json')) });
      let index = null;
      let read = 0;
      for (const { path, name } of trialFiles(folder)) {
        if (RUN_FILES.has(name) && name !== 'index.json') continue;
        let t;
        try {
          t = JSON.parse(readFileSync(path, 'utf8'));
        } catch (e) {
          warnings.push(`${path}: not valid JSON (${e.message}); skipped`);
          continue;
        }
        if (name === 'index.json') {
          index = t;
          continue;
        }
        t = normalizeTrial(t);
        const problems = checkTrial(t);
        if (problems.length) {
          warnings.push(`${path}: ${problems.join('; ')}; skipped`);
          continue;
        }
        if (t.release !== release) warnings.push(`${path}: release field is ${t.release} but the folder is ${release}; counted under ${release}`);
        const key = [entry, release, t.benchmark, t.scenario, t.arm, t.model, t.trial, t.copy ?? 1].join('|');
        if (seen.has(key)) {
          warnings.push(`${path}: same trial as ${seen.get(key)}; skipped`);
          continue;
        }
        seen.set(key, path);
        // A/A noise copies (copy 2 or more) never count toward a result; they're kept so run health can count them.
        list.push({ ...t, release, file: name, ...((t.copy ?? 1) > 1 ? { noiseCopy: true } : {}) });
        read++;
      }
      if (index && Number.isInteger(index.trialCount) && index.trialCount !== read) {
        warnings.push(`${join(folder, 'index.json')}: says ${index.trialCount} trials but the folder has ${read} readable trial files`);
      }
    }
  }
  for (const [r, list] of releases) if (!list.length) { releases.delete(r); runs.delete(r); }
  return { releases, labels, warnings, runs };
}
