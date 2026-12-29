#!/usr/bin/env node
// Builds the static benchmark dashboard from trial result files.
//   node benchmarks/dashboard/build.mjs --data <dir> [--label <text>] [--data <dir> [--label <text>] ...] --out <dir>
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { buildTrends, CONTROL_SHIFT, APP_SHIFT } from './lib/trends.mjs';
import { aggregateRelease, compareEntries, isReleaseName, ACTIVATION_MIN_RATE, MIN_SCENARIOS_FOR_CLAIM, BASE_ARM, SKILLS_ARM, OUTLIER_RULES, SANITY_PASS_RATE, COST_CAVEAT } from './lib/aggregate.mjs';
import { loadData, findReleaseFolders, folderRelease } from './lib/load.mjs';
import { runHealth, MAX_HARNESS_ERROR_SHARE } from './lib/health.mjs';
import { MIN_APPS_FOR_LABEL, NOISE_FLOOR } from './lib/claims.mjs';
import { checkReleaseFolder } from '../runner/integrity.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const DEFAULT_RAW_DATA_URL = 'https://github.com/microsoft/winappCli/tree/benchmark-data';

// Method changes: method-changes.json next to this script, plus a method-changes.json at the
// top of any --data folder. Entries with the same id are replaced by the later file.
export function loadMethodChanges(dirs, warnings = []) {
  const byId = new Map();
  for (const file of [join(here, 'method-changes.json'), ...dirs.map((d) => join(d, 'method-changes.json'))]) {
    if (!existsSync(file)) continue;
    let list;
    try {
      list = JSON.parse(readFileSync(file, 'utf8'));
    } catch (e) {
      warnings.push(`${file}: not valid JSON (${e.message}); skipped`);
      continue;
    }
    if (!Array.isArray(list)) {
      warnings.push(`${file}: expected an array of method changes; skipped`);
      continue;
    }
    for (const c of list) {
      if (!c?.id || !/^\d{4}-\d{2}-\d{2}$/.test(c.date ?? '') || !c.title) {
        warnings.push(`${file}: a method change needs id, date (YYYY-MM-DD) and title; skipped ${JSON.stringify(c?.id ?? c)}`);
        continue;
      }
      byId.set(c.id, c);
    }
  }
  return [...byId.values()].sort((a, b) => a.date.localeCompare(b.date));
}

// Target skills for trial files written before trials carried `targetSkill`: target-skills.json
// next to this script, { "apps": { "<scenario>": "<skill>" }, "tasks": { ... } }.
export function loadTargetSkills(warnings = [], file = join(here, 'target-skills.json')) {
  if (!existsSync(file)) return {};
  try {
    const map = JSON.parse(readFileSync(file, 'utf8'));
    if (map && typeof map === 'object' && !Array.isArray(map)) return map;
    warnings.push(`${file}: expected an object of benchmark -> scenario -> skill; skipped`);
  } catch (e) {
    warnings.push(`${file}: not valid JSON (${e.message}); skipped`);
  }
  return {};
}

// sources: folder paths, or { dir, label } pairs. See loadData.
export function buildSiteData(sources, { rawDataUrl = DEFAULT_RAW_DATA_URL, now = new Date() } = {}) {
  const { releases, labels, warnings, runs } = loadData(sources);
  const targetSkills = loadTargetSkills(warnings);
  const generatedAt = now.toISOString();
  const out = [...releases.keys()].map((k) => ({
    ...aggregateRelease(k, releases.get(k), { label: labels.has(k) ? k : null, targetSkills }),
    health: runHealth(releases.get(k), runs.get(k), { generatedAt }),
  })).sort(compareEntries);
  const methodChanges = loadMethodChanges(sources.map((s) => (typeof s === 'string' ? s : s.dir)), warnings);
  return {
    generatedAt,
    rawDataUrl,
    rules: { sanityPassRate: SANITY_PASS_RATE, baseArm: BASE_ARM, skillsArm: SKILLS_ARM, controlShift: CONTROL_SHIFT, appShift: APP_SHIFT, activationMinRate: ACTIVATION_MIN_RATE, minScenariosForClaim: MIN_SCENARIOS_FOR_CLAIM, minAppsForLabel: MIN_APPS_FOR_LABEL, noiseFloor: NOISE_FLOOR, maxHarnessErrorShare: MAX_HARNESS_ERROR_SHARE, costCaveat: COST_CAVEAT, ...OUTLIER_RULES },
    warnings,
    releases: out,
    methodChanges,
    trends: buildTrends(out, methodChanges),
  };
}

// Release folders (vX.Y.Z) are public results, so each one must be a complete, planned release run: the same
// check publish-results.ps1 runs (runner/integrity.mjs), recomputed here rather than trusted. Development data
// (folders named dev) is built with a "development run" banner and never needs this.
export function checkPublishable(sources, { methodChanges = loadMethodChanges(sources.map((s) => (typeof s === 'string' ? s : s.dir))) } = {}) {
  const known = methodChanges.map((c) => c.methodVersion).filter((v) => Number.isInteger(v));
  const refused = [];
  for (const s of sources) {
    const root = typeof s === 'string' ? s : s.dir;
    // Every folder the loader would show as a release (anything but dev, including schema 2 run folders
    // whose plan names a release), plus planned release folders.
    const releaseDirs = new Set(findReleaseFolders(root).filter((d) => folderRelease(d) !== 'dev'));
    for (const d of findPlannedReleaseFolders(root)) releaseDirs.add(d);
    for (const dir of releaseDirs) {
      const r = checkReleaseFolder(dir, { knownMethodVersions: known });
      if (!r.ok) refused.push({ dir, problems: r.problems });
    }
  }
  return refused;
}

const isReleaseTag = (name) => isReleaseName(name) && name !== 'dev';
function findPlannedReleaseFolders(root, depth = 0) {
  const out = [];
  let entries;
  try { entries = readdirSync(root, { withFileTypes: true }); } catch { return out; }
  if (isReleaseTag(basename(root)) && entries.some((e) => e.name === 'plan.json' || e.name === 'trials')) out.push(root);
  if (depth < 3) for (const e of entries) if (e.isDirectory() && !e.name.startsWith('.')) out.push(...findPlannedReleaseFolders(join(root, e.name), depth + 1));
  return out;
}
const USAGE = 'Usage: node build.mjs --data <folder> [--label <text>] [--data <folder> [--label <text>] ...] --out <folder> [--raw-data-url <url>]';

// --label applies to the --data just before it, so the order of the arguments matters.
export function parseCli(argv) {
  const opts = { sources: [], out: null, rawDataUrl: null, help: false };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const value = () => {
      const v = argv[++i];
      if (v === undefined || v.startsWith('--')) throw new Error(`${a} needs a value`);
      return v;
    };
    if (a === '--data') opts.sources.push({ dir: value(), label: null });
    else if (a === '--label') {
      const last = opts.sources.at(-1);
      if (!last || last.label) throw new Error('--label must follow a --data folder');
      last.label = value();
    } else if (a === '--out') opts.out = value();
    else if (a === '--raw-data-url') opts.rawDataUrl = value();
    else if (a === '--help' || a === '-h') opts.help = true;
    else throw new Error(`Unknown argument: ${a}`);
  }
  return opts;
}

function main() {
  let opts;
  try {
    opts = parseCli(process.argv.slice(2));
  } catch (e) {
    console.error(`${e.message}\n${USAGE}`);
    process.exit(2);
  }
  if (opts.help || !opts.sources.length || !opts.out) {
    console.log(USAGE);
    process.exit(opts.help ? 0 : 2);
  }
  const sources = opts.sources.map((s) => ({ dir: resolve(s.dir), label: s.label }));
  const outDir = resolve(opts.out);
  const refused = checkPublishable(sources);
  if (refused.length) {
    console.error('Refusing to build: these release folders are not complete, planned release runs. Nothing was written.');
    for (const r of refused) {
      console.error(`  ${r.dir}`);
      for (const p of r.problems) console.error(`    - ${p}`);
    }
    process.exit(1);
  }
  const data = buildSiteData(sources, { rawDataUrl: opts.rawDataUrl ?? DEFAULT_RAW_DATA_URL });
  if (!data.releases.length) {
    console.error('No trial files found. Point --data at a folder that contains dev or vX.Y.Z release folders.');
    process.exit(1);
  }

  mkdirSync(outDir, { recursive: true });
  for (const f of readdirSync(join(here, 'site'))) copyFileSync(join(here, 'site', f), join(outDir, f));
  const json = JSON.stringify(data);
  writeFileSync(join(outDir, 'data.json'), json);
  // data.js lets index.html open straight from disk, where browsers block fetch().
  writeFileSync(join(outDir, 'data.js'), `window.BENCH_DATA = ${json};\n`);
  // Tag local asset links with a content hash so a rebuilt page never runs a cached app.js or data.js.
  const indexPath = join(outDir, 'index.html');
  const stamp = createHash('sha256').update(readFileSync(join(outDir, 'app.js'))).update(readFileSync(join(outDir, 'styles.css'))).update(json).digest('hex').slice(0, 10);
  writeFileSync(indexPath, readFileSync(indexPath, 'utf8').replace(/(src|href)="(app\.js|data\.js|styles\.css)"/g, `$1="$2?v=${stamp}"`));

  for (const r of data.releases) {
    const parts = Object.entries(r.benchmarks).map(([b, v]) => `${b} ${v.trialCount}`);
    if (r.skillLoading) parts.push(`skill-loading ${r.skillLoading.trials}`);
    console.log(`${r.id}: ${r.trialCount} trials (${parts.join(', ')})`);
  }
  for (const w of data.warnings) console.warn(`warning: ${w}`);
  console.log(`Wrote ${join(outDir, 'index.html')}`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main();
