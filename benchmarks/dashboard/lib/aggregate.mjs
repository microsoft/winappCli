// Pure functions that turn trial result files (benchmarks/RESULTS-FORMAT.md) into the
// numbers the dashboard shows. No file system access here, so tests can feed objects directly.
import { createRequire } from 'node:module';
import { benjaminiHochberg, claimLabel, compareMetric, holm, MIN_APPS_FOR_LABEL, MIN_SCENARIOS_FOR_CLAIM, mulberry32, NOISE_FLOOR } from './claims.mjs';

// The three arms, then the tasks debugging configurations.
export const ARM_ORDER = ['barebones', 'cli-only', 'cli-plus-skills', 'winapp-skills', 'winui-skills', 'full-suite'];

export const MODEL_ORDER = ['claude-sonnet-5.5', 'claude-opus-5.5', 'gpt-6.1-sol'];

// apps packaging checks (MSIX packaging), also reported on their own as "Packaged app".
export const PACKAGING = new Set(['p2', 'p3']);

// Check categories (RESULTS-FORMAT.md `checks[].category`). User-facing quality counts user-facing improvement checks,
// plus outcome-when-asked ones in the scenarios that ask for them; technique checks are Modern WinUI practices. The
// asked-for gates G4 to G7 are required checks: they count in the pass rate and working apps, not in User-facing quality.
const CATEGORIES = createRequire(import.meta.url)('../../runner/check-categories.json');

// A scenario that the `barebones` arm passes this often is a sanity check (#1253).
export const SANITY_PASS_RATE = 0.9;

// The "change" shown on the dashboard is SKILLS_ARM minus BASE_ARM.
export const BASE_ARM = 'barebones';
export const SKILLS_ARM = 'cli-plus-skills';

// Flags that tell a reader where to look closer. Thresholds are shown on the page.
// apps quality-check topics for the Skills tab: which check ids belong to each topic, and
// the skills that teach it. This is a setup-level view (barebones vs cli-plus-skills), not
// evidence that one skill helped.
export const QUALITY_TOPICS = [
  { topic: 'Packaging', checks: [...PACKAGING], skills: ['winapp-manifest', 'winui-packaging', 'winui-dev-workflow'] },
  { topic: 'Build warnings (C# only)', checks: ['q4'], note: 'Counts C# warnings only: the WinUI analyzer comes with the winapp new template, so its warnings appear mostly in cli-plus-skills projects.', skills: ['winui-dev-workflow'] },
  { topic: 'Accessible names', checks: ['q0'], skills: ['winui-design', 'winapp-ui-automation'] },
  { topic: 'Theme colors', checks: ['v5'], skills: ['winui-design'] },
  { topic: 'Typography', checks: ['v3'], skills: ['winui-design'] },
  { topic: 'Backdrop', checks: ['v2'], skills: ['winui-design'] },
  { topic: 'x:Bind', checks: ['q3'], skills: ['winui-design'] },
  { topic: 'Empty, loading and error states', checks: ['q5'], skills: ['winui-design'] },
];

// Pass rate of each topic's checks per arm and model, over valid runs. Checks are matched by id,
// case-insensitively. Topics with no matching check in any run are left out. Models are never pooled.
// A topic is a Modern WinUI practice only when every check counted for it in the shown arms is a technique there.
export function qualityTopics(trials, arms) {
  const out = [];
  const models = orderBy(trials.map((t) => t.model), MODEL_ORDER);
  const count = (arm, model, q, seen) => {
    let passed = 0, total = 0;
    for (const t of trials) {
      if (t.arm !== arm || t.model !== model || t.outcome !== 'valid') continue;
      for (const c of t.checks ?? []) {
        if (!q.checks.includes(String(c.id).toLowerCase())) continue;
        total++;
        if (checkPassed(c)) passed++;
        seen.add(checkCategory(c, t));
      }
    }
    return { passed, total, rate: ratio(passed, total) };
  };
  for (const q of QUALITY_TOPICS) {
    const byModel = {};
    const seen = new Set();
    for (const m of models) {
      const byArm = Object.fromEntries(arms.map((a) => [a, count(a, m, q, seen)]));
      if (!arms.some((a) => byArm[a].total)) continue;
      const w = byArm[SKILLS_ARM]?.rate, o = byArm[BASE_ARM]?.rate;
      byModel[m] = { byArm, change: w == null || o == null ? null : w - o };
    }
    if (Object.keys(byModel).length) out.push({ ...q, practice: [...seen].every((x) => x === 'technique'), byModel });
  }
  return out;
}

export const OUTLIER_RULES = {
  modelSplitPoints: 0.5, // a model's pass rate differs from the other models' by this much
  costMultiple: 1.5, // a model's mean credits on one arm are this many times its mean on the other arms
};

const RELEASE_RE = /^(dev|v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?)$/;

export function isReleaseName(name) {
  return RELEASE_RE.test(name);
}

function orderBy(values, order) {
  return [...new Set(values)].sort((a, b) => {
    const ia = order.indexOf(a), ib = order.indexOf(b);
    if (ia !== -1 || ib !== -1) return (ia === -1 ? Infinity : ia) - (ib === -1 ? Infinity : ib);
    return a.localeCompare(b);
  });
}

const isVersionedRelease = (e) => isReleaseName(e.id) && e.id !== 'dev';

// Releases first, newest to oldest by version; dev/labeled runs follow, most recent first.
export function compareEntries(a, b) {
  const ra = isVersionedRelease(a), rb = isVersionedRelease(b);
  if (ra && rb) return compareReleases(a.id, b.id);
  if (ra !== rb) return ra ? -1 : 1;
  return (b.lastStartedAt ?? '').localeCompare(a.lastStartedAt ?? '') || compareReleases(a.id, b.id);
}

// Newest release first; `dev` last.
export function compareReleases(a, b) {
  if (a === b) return 0;
  if (a === 'dev') return 1;
  if (b === 'dev') return -1;
  const pa = a.slice(1).split(/[.-]/).map(Number), pb = b.slice(1).split(/[.-]/).map(Number);
  for (let i = 0; i < 3; i++) if (pa[i] !== pb[i]) return pb[i] - pa[i];
  return b.localeCompare(a);
}

// Returns a list of problems; an empty list means the trial can be used.
export function checkTrial(t) {
  const problems = [];
  if (!t || typeof t !== 'object' || Array.isArray(t)) return ['not a JSON object'];
  if (t.schemaVersion !== 1 && t.schemaVersion !== 2) problems.push(`schemaVersion is ${JSON.stringify(t.schemaVersion)}, expected 1 or 2`);
  if (!['apps', 'tasks', 'skill-loading'].includes(t.benchmark)) problems.push(`unknown benchmark ${JSON.stringify(t.benchmark)}`);
  for (const f of ['scenario', 'arm', 'model', 'outcome', 'release']) {
    if (typeof t[f] !== 'string' || !t[f]) problems.push(`missing ${f}`);
  }
  if (!Number.isInteger(t.trial)) problems.push('missing trial number');
  if (typeof t.passed !== 'boolean') problems.push('missing passed');
  if (!Array.isArray(t.checks)) problems.push('missing checks');
  if (!t.usage || typeof t.usage !== 'object') problems.push('missing usage');
  return problems;
}

// 95% Wilson score interval for a pass rate.
export function wilson(successes, n, z = 1.96) {
  if (!n) return null;
  const p = successes / n, z2 = z * z;
  const center = (p + z2 / (2 * n)) / (1 + z2 / n);
  const half = (z * Math.sqrt((p * (1 - p)) / n + z2 / (4 * n * n))) / (1 + z2 / n);
  return [Math.max(0, center - half), Math.min(1, center + half)];
}

function mean(values) {
  const v = values.filter((x) => typeof x === 'number' && Number.isFinite(x));
  return v.length ? v.reduce((s, x) => s + x, 0) / v.length : null;
}

const ratio = (met, total) => (total ? met / total : null);

// apps: judge `requirement-N` checks are the scenario requirements. Other improvement checks count by category
// (checkCategory): user-facing quality or Modern WinUI practices.
export function isRequirementCheck(c) {
  return /^requirement-\d+$/.test(c.id);
}

// apps "no build warnings" check (q4), counted by C# warnings only. The WinUI analyzer
// (WUI warnings) comes with the `winapp new` template, so it is in most cli-plus-skills
// projects and few barebones ones; counting its warnings would compare different things.
// The detail reads like "CS: 1, WUI: 9". A failed q4 passes when it reports no CS warnings;
// if the detail can't be parsed, the recorded result is kept.
export function checkPassed(c) {
  if (c.passed || String(c.id).toLowerCase() !== 'q4') return c.passed;
  const detail = String(c.detail ?? '').trim();
  if (!/^[A-Za-z#]+:\s*\d+(\s*,\s*[A-Za-z#]+:\s*\d+)*$/.test(detail)) return c.passed;
  const counts = Object.fromEntries([...detail.matchAll(/([A-Za-z#]+):\s*(\d+)/g)].map((m) => [m[1].toUpperCase(), Number(m[2])]));
  return (counts.CS ?? 0) === 0;
}

export function isPackagingCheck(c) {
  return PACKAGING.has(String(c.id).toLowerCase());
}

// A check's category: the one the runner recorded (schema 2), otherwise the same lookup as Get-CheckCategory in
// runner\lib\RunPlan.psm1. Only apps checks have categories; every other benchmark's checks are works. Whether a
// technique was asked for follows the current whenAsked list, even when a trial recorded the other one, so a
// correction to which prompts ask for a technique also applies to trials recorded before it.
const ASKABLE = new Set(['technique', 'outcome-when-asked']);
export function checkCategory(c, t = {}) {
  const apps = !t.benchmark || t.benchmark === 'apps';
  if (c.category && !(apps && ASKABLE.has(c.category))) return c.category;
  if (!apps) return CATEGORIES.default;
  const current = configCategory(String(c.id).toLowerCase(), t.scenario);
  return c.category && !ASKABLE.has(current) ? c.category : current;
}

function configCategory(id, scenario) {
  if ((CATEGORIES.whenAsked[scenario] ?? []).some((x) => x.toLowerCase() === id)) return 'outcome-when-asked';
  for (const [k, v] of Object.entries(CATEGORIES.checks)) {
    const key = k.toLowerCase();
    if (key === id || (key.endsWith('*') && id.startsWith(key.slice(0, -1)))) return v;
  }
  return CATEGORIES.default;
}

export function credits(t) {
  const n = t.usage?.nanoAiu;
  return typeof n === 'number' ? n / 1e9 : null;
}

export function minutes(t) {
  const ms = t.usage?.wallClockMs;
  return typeof ms === 'number' ? ms / 60000 : null;
}

// A working app (apps) passed builds, launches, every other required check (gates such as an installer the prompt
// asked for) and every requirement-* check, with at least one requirement. A tasks run works when it fully passed.
// Runs other than valid ones are never working.
export function isWorking(t) {
  if (t.outcome !== 'valid') return false;
  if (t.benchmark === 'tasks') return t.passed === true;
  const checks = t.checks ?? [];
  const ok = (id) => checks.some((c) => c.id === id && c.passed);
  const reqs = checks.filter(isRequirementCheck);
  return ok('builds') && ok('launches') && checks.every((c) => c.kind !== 'required' || c.passed) && reqs.length > 0 && reqs.every((c) => c.passed);
}

// Credits per working app: credits spent on every run except harness errors (app-failed runs
// count), divided by the number of working apps. Null when nothing worked.
export function workingCost(trials) {
  const counted = trials.filter((t) => t.outcome !== 'harness-error');
  const spent = counted.reduce((s, t) => s + (credits(t) ?? 0), 0);
  const working = counted.filter(isWorking).length;
  return { attempts: counted.length, working, creditsPerWorking: working ? spent / working : null };
}

const MODEL_NAMES = { 'claude-sonnet-5.5': 'Sonnet 5.5', 'claude-opus-5.5': 'Opus 5.5', 'gpt-6.1-sol': 'GPT-6.1 Sol' };
const ratioPhrase = (r) => {
  const d = Math.round((r - 1) * 100);
  return d === 0 ? 'the same' : `${Math.abs(d)}% ${d > 0 ? 'more' : 'less'}`;
};
const pctPhrase = (w, o) => ratioPhrase(w / o);

// Cost per scenario x model cell (skills and barebones only, harness errors left out), the unit
// for the typical-app ratio and the per-working-app interval.
function costCells(trials, model) {
  const cells = new Map();
  for (const t of trials) {
    if (t.outcome === 'harness-error' || (t.arm !== SKILLS_ARM && t.arm !== BASE_ARM) || (model && t.model !== model)) continue;
    const k = `${t.scenario}\u0000${t.model}`;
    const c = cells.get(k) ?? { [SKILLS_ARM]: [], [BASE_ARM]: [] };
    c[t.arm].push(t);
    cells.set(k, c);
  }
  return [...cells.values()].filter((c) => c[SKILLS_ARM].length && c[BASE_ARM].length);
}

// Typical-app credit ratio: geometric mean over cells of (skills mean credits / barebones mean credits),
// so a few expensive apps don't dominate it the way they dominate total spend.
export function typicalCostRatio(trials, model) {
  const logs = [];
  for (const c of costCells(trials, model)) {
    const w = mean(c[SKILLS_ARM].map(credits)), o = mean(c[BASE_ARM].map(credits));
    if (w > 0 && o > 0) logs.push(Math.log(w / o));
  }
  return logs.length ? Math.exp(logs.reduce((s, x) => s + x, 0) / logs.length) : null;
}

// Ratio of credits per working app (skills / barebones) with a 95% bootstrap interval over cells.
// `significant` is true only when the interval excludes 1.
export function workingCostInterval(trials, model, { resamples = 5000, seed = 1 } = {}) {
  const cells = costCells(trials, model);
  if (cells.length < 2) return null;
  const cpw = (cs, arm) => {
    const ts = cs.flatMap((c) => c[arm]);
    const w = ts.filter(isWorking).length;
    return w ? ts.reduce((s, t) => s + (credits(t) ?? 0), 0) / w : null;
  };
  const ratio = (cs) => {
    const w = cpw(cs, SKILLS_ARM), o = cpw(cs, BASE_ARM);
    return w == null || o == null ? null : w / o;
  };
  const obs = ratio(cells);
  if (obs == null) return null;
  const rand = mulberry32(seed), draws = [];
  for (let i = 0; i < resamples; i++) {
    const r = ratio(cells.map(() => cells[Math.floor(rand() * cells.length)]));
    if (r != null) draws.push(r);
  }
  draws.sort((a, b) => a - b);
  const lo = draws[Math.floor(0.025 * draws.length)], hi = draws[Math.floor(0.975 * draws.length)];
  return { ratio: obs, lo, hi, significant: lo > 1 || hi < 1 };
}

// Template sentences for the Cost tab: no free text. A part is skipped when its data is missing.
// extra: { typical: typical-app ratio, working: workingCostInterval result }.
export function costSentence(skill, base, subject = 'Skills', extra = {}) {
  const parts = [];
  const total = skill?.creditsMean != null && base?.creditsMean ? skill.creditsMean / base.creditsMean : null;
  if (extra.typical != null) {
    parts.push(`about ${ratioPhrase(extra.typical)} per attempt for a typical app${total != null ? ` (${ratioPhrase(total)} in total spend)` : ''}`);
  } else if (total != null) {
    parts.push(`${ratioPhrase(total)} per attempt`);
  }
  const w = skill?.creditsPerWorking, o = base?.creditsPerWorking;
  if (w != null && o != null) {
    const sig = extra.working ? `; ${extra.working.significant ? 'significant' : 'not yet significant'}` : '';
    parts.push(`${pctPhrase(w, o)} per working app (${w.toFixed(1)} vs ${o.toFixed(1)} credits${sig})`);
  }
  return parts.length ? `${subject} cost ${parts.join(' and ')}.` : null;
}

export const COST_CAVEAT = 'About 26 trials per model and setup; differences under ~10% may be noise. A typical app is the geometric mean over app × model cells, so the most expensive apps don\'t dominate it; "significant" means the 95% bootstrap interval over those cells excludes no difference.';

export function costBottomLine(headline, models, trials = []) {
  const skill = headline[SKILLS_ARM], base = headline[BASE_ARM];
  if (!skill || !base) return [];
  const extra = (m) => (trials.length ? { typical: typicalCostRatio(trials, m), working: workingCostInterval(trials, m) } : {});
  // One line per model: models are never pooled into one number.
  const lines = [];
  for (const m of models) lines.push(costSentence(skill.byModel[m], base.byModel[m], `${MODEL_NAMES[m] ?? m}: skills`, extra(m)));
  return lines.filter(Boolean);
}

export function tokenField(t, key) {
  const v = t.usage?.tokens?.[key];
  return typeof v === 'number' ? v : null;
}

// Credits with skills divided by credits with no tools (cli-plus-skills / barebones), overall
// and per model. Credits already include each model's price, so no price constants are used.
export function costRatio(byArm) {
  const skill = byArm[SKILLS_ARM], base = byArm[BASE_ARM];
  if (!skill || !base) return null;
  const r = (w, o) => (w?.creditsMean == null || !o?.creditsMean ? null : w.creditsMean / o.creditsMean);
  const byModel = {};
  for (const m of Object.keys(skill.byModel)) byModel[m] = r(skill.byModel[m], base.byModel[m]);
  return { all: r(skill.all, base.all), byModel };
}

export function tokens(t) {
  const tk = t.usage?.tokens;
  if (!tk) return null;
  return (tk.input ?? 0) + (tk.output ?? 0);
}

// Metrics for any group of trials. Rates and means use valid trials only; `total` and
// `outcomes` count every trial so nothing is hidden.
export function metrics(trials) {
  const valid = trials.filter((t) => t.outcome === 'valid');
  const passed = valid.filter((t) => t.passed).length;
  let qualityMet = 0, qualityTotal = 0, reqMet = 0, reqTotal = 0, impMet = 0, impTotal = 0;
  let packMet = 0, packTotal = 0, allMet = 0, allTotal = 0, practMet = 0, practTotal = 0;
  // Per check, so trends can leave out checks that earlier runs rarely measured.
  const qualityByCheck = {};
  for (const t of valid) {
    impMet += t.improvements?.met ?? 0;
    impTotal += t.improvements?.total ?? 0;
    for (const c of t.checks ?? []) {
      if (isRequirementCheck(c)) {
        reqTotal++;
        if (checkPassed(c)) reqMet++;
      } else if (c.kind === 'improvement') {
        allTotal++;
        if (checkPassed(c)) allMet++;
        if (isPackagingCheck(c)) {
          packTotal++;
          if (checkPassed(c)) packMet++;
        }
        const category = checkCategory(c, t);
        if (category === 'technique') {
          practTotal++;
          if (checkPassed(c)) practMet++;
        } else if (category === 'user-facing' || category === 'outcome-when-asked') {
          qualityTotal++;
          if (checkPassed(c)) qualityMet++;
          const id = String(c.id).toLowerCase();
          qualityByCheck[id] ??= { met: 0, total: 0 };
          qualityByCheck[id].total++;
          if (checkPassed(c)) qualityByCheck[id].met++;
        }
      }
    }
  }
  const outcomes = {};
  for (const t of trials) outcomes[t.outcome] = (outcomes[t.outcome] ?? 0) + 1;
  // apps only: launchLevel is omitted when level 2 could not be measured.
  const launchLevels = {};
  for (const t of trials.filter((x) => x.benchmark === 'apps')) {
    const k = Number.isInteger(t.launchLevel) ? String(t.launchLevel) : 'not measured';
    launchLevels[k] = (launchLevels[k] ?? 0) + 1;
  }
  // Required checks the harness couldn't measure because of what the agent built (an installer that can't be installed
  // unattended). They are never a pass, and they're counted so no setup can avoid a check unnoticed.
  const notMeasuredChecks = {};
  for (const t of trials) {
    for (const id of new Set((t.checks ?? []).filter((c) => c.notMeasured).map((c) => c.id))) notMeasuredChecks[id] = (notMeasuredChecks[id] ?? 0) + 1;
  }
  const design = valid.map((t) => t.judge?.designScore).filter((x) => typeof x === 'number');
  // apps only: "works" means the app built and launched, out of valid runs. Runs our harness
  // failed (harness errors, and run 2's MSB4062 build-gate failures labeled build-failed) are not the agent's work.
  const apps = valid.filter((t) => t.benchmark === 'apps');
  const hasPassed = (t, id) => (t.checks ?? []).some((c) => c.id === id && c.passed);
  const worked = apps.filter((t) => hasPassed(t, 'builds') && hasPassed(t, 'launches')).length;
  return {
    total: trials.length,
    valid: valid.length,
    worked,
    worksTotal: apps.length,
    worksRate: ratio(worked, apps.length),
    passed,
    passRate: ratio(passed, valid.length),
    passCi: wilson(passed, valid.length),
    improvementsMet: impMet,
    improvementsTotal: impTotal,
    improvementsRate: ratio(impMet, impTotal),
    qualityMet,
    qualityTotal,
    // User-facing quality: improvement checks that are user-facing or outcome-when-asked. Required checks, including
    // the asked-for gates G4 to G7, count in passRate instead. qualityAll* is every non-requirement improvement check.
    qualityRate: ratio(qualityMet, qualityTotal),
    qualityByCheck,
    qualityAllMet: allMet,
    qualityAllTotal: allTotal,
    qualityAllRate: ratio(allMet, allTotal),
    practicesMet: practMet,
    practicesTotal: practTotal,
    practicesRate: ratio(practMet, practTotal),
    packagingMet: packMet,
    packagingTotal: packTotal,
    packagingRate: ratio(packMet, packTotal),
    reqMet,
    reqTotal,
    reqRate: ratio(reqMet, reqTotal),
    designMean: mean(design),
    designN: design.length,
    creditsMean: mean(valid.map(credits)),
    creditsSpent: trials.reduce((s, t) => s + (credits(t) ?? 0), 0),
    ...workingCost(trials),
    minutesMean: mean(valid.map(minutes)),
    tokensMean: mean(valid.map(tokens)),
    inputTokensMean: mean(valid.map((t) => tokenField(t, 'input'))),
    outputTokensMean: mean(valid.map((t) => tokenField(t, 'output'))),
    cacheReadTokensMean: mean(valid.map((t) => tokenField(t, 'cacheRead'))),
    askedBeforeAdmin: outcomes['asked-before-admin'] ?? 0,
    launchLevels,
    notMeasuredChecks,
    outcomes,
  };
}

// Metrics for every arm, overall and per model.
function byArmModel(trials, arms, models) {
  const out = {};
  for (const arm of arms) {
    const at = trials.filter((t) => t.arm === arm);
    out[arm] = { all: metrics(at), byModel: {} };
    for (const model of models) out[arm].byModel[model] = metrics(at.filter((t) => t.model === model));
  }
  return out;
}

const pct = (x) => `${Math.round(x * 100)}%`;

function scenarioFlags(cells, arms, models) {
  const flags = [];
  for (const arm of arms) {
    const cell = cells[arm];
    if (!cell) continue;
    for (const m of models) {
      const mc = cell.byModel[m];
      if (!mc?.valid) continue;
      const others = models.filter((o) => o !== m).map((o) => cell.byModel[o]).filter((o) => o?.valid);
      const oValid = others.reduce((s, o) => s + o.valid, 0);
      const oPassed = others.reduce((s, o) => s + o.passed, 0);
      if (oValid && Math.abs(mc.passRate - oPassed / oValid) >= OUTLIER_RULES.modelSplitPoints) {
        flags.push({ kind: 'model-split', arm, model: m, text: `${m} on ${arm} passes ${mc.passed} of ${mc.valid}; the other models pass ${oPassed} of ${oValid}` });
      }
      // Compare a model with itself on the other arms: models differ in price, arms should not.
      const otherArms = mean(arms.filter((a) => a !== arm).map((a) => cells[a]?.byModel[m]?.creditsMean));
      if (otherArms && mc.creditsMean != null && mc.creditsMean > OUTLIER_RULES.costMultiple * otherArms) {
        flags.push({ kind: 'cost', arm, model: m, text: `${m} on ${arm} uses ${mc.creditsMean.toFixed(1)} credits per run, ${(mc.creditsMean / otherArms).toFixed(1)}x its ${otherArms.toFixed(1)} on the other arms` });
      }
    }
    const nonValid = cell.all.total - cell.all.valid;
    if (nonValid) flags.push({ kind: 'not-valid', arm, text: `${nonValid} of ${cell.all.total} runs on ${arm} are not valid` });
  }
  const base = cells.barebones?.all;
  if (base?.valid && base.passRate >= SANITY_PASS_RATE) {
    flags.push({ kind: 'sanity', arm: 'barebones', text: `barebones passes ${base.passed} of ${base.valid} valid runs (${pct(base.passRate)})` });
  }
  if (arms.some((a) => cells[a]?.all.valid) && arms.every((a) => !cells[a]?.all.passed)) {
    flags.push({ kind: 'no-pass', text: 'No setup passes this scenario. Check the checker for a bug' });
  }
  return flags;
}

function usageByArm(trials, arms, field, nameKey) {
  const out = {};
  for (const arm of arms) {
    const at = trials.filter((t) => t.arm === arm);
    const recorded = at.filter((t) => Array.isArray(t[field]));
    const names = {};
    for (const t of recorded) {
      for (const s of t[field]) {
        const name = s?.[nameKey];
        if (!name) continue;
        names[name] ??= { trials: 0, uses: 0 };
        names[name].trials++;
        names[name].uses += s.count ?? 1;
      }
    }
    out[arm] = { trials: at.length, recorded: recorded.length, names };
  }
  return out;
}

// A skill that loads in fewer than half of its target runs gets no value claim.
export const ACTIVATION_MIN_RATE = 0.5;

// Label minimums live in claims.mjs, with the other label rules.
export { MIN_SCENARIOS_FOR_CLAIM };


// Skill activation in the skills setup: for each scenario that names a target skill (the trial's
// `targetSkill`, or else the scenario's entry in target-skills.json), how many runs loaded it.
// Harness errors are left out. tasks always records skills, so a tasks file without `skills`
// means none loaded; an apps file without it was not recorded and is left out.
export function skillActivation(trials, targets = {}) {
  const rows = new Map();
  // Every scenario that targets the skill, in any setup: a skill's claim needs MIN_SCENARIOS_FOR_CLAIM of them.
  const scenariosBySkill = new Map();
  for (const t of trials) {
    const sk = t.targetSkill ?? targets[t.scenario];
    if (sk) (scenariosBySkill.get(sk) ?? scenariosBySkill.set(sk, new Set()).get(sk)).add(t.scenario);
  }
  for (const t of trials) {
    const skill = t.targetSkill ?? targets[t.scenario];
    if (!skill || t.arm !== SKILLS_ARM || t.outcome === 'harness-error') continue;
    const loaded = Array.isArray(t.skills) ? t.skills.map((s) => s?.name) : t.benchmark === 'tasks' ? [] : null;
    if (!loaded) continue;
    const row = rows.get(t.scenario) ?? { scenario: t.scenario, skill, runs: 0, loaded: 0 };
    row.runs++;
    if (loaded.includes(skill)) row.loaded++;
    rows.set(t.scenario, row);
  }
  const perScenario = [...rows.values()].sort((a, b) => a.scenario.localeCompare(b.scenario));
  const bySkill = new Map();
  for (const r of perScenario) {
    const s = bySkill.get(r.skill) ?? { skill: r.skill, scenarios: [], runs: 0, loaded: 0 };
    s.scenarios.push(r.scenario);
    s.runs += r.runs;
    s.loaded += r.loaded;
    bySkill.set(r.skill, s);
  }
  const perSkill = [...bySkill.values()].map((s) => {
    const scenarioCount = scenariosBySkill.get(s.skill)?.size ?? s.scenarios.length;
    return { ...s, scenarioCount, notMeasuredYet: scenarioCount < MIN_SCENARIOS_FOR_CLAIM, activationFailed: s.runs > 0 && s.loaded / s.runs < ACTIVATION_MIN_RATE };
  })
    .sort((a, b) => a.skill.localeCompare(b.skill));
  // Scenarios per target skill across every setup, including skills with no skills-setup runs yet.
  const scenarioCounts = Object.fromEntries([...scenariosBySkill].sort(([a], [b]) => a.localeCompare(b)).map(([k, v]) => [k, v.size]));
  return { arm: SKILLS_ARM, perScenario, perSkill, scenarioCounts };
}

function diffMetrics(a, b) {
  const d = (k) => (a?.[k] == null || b?.[k] == null ? null : a[k] - b[k]);
  return {
    passRate: d('passRate'), worksRate: d('worksRate'), reqRate: d('reqRate'), qualityRate: d('qualityRate'),
    qualityAllRate: d('qualityAllRate'), packagingRate: d('packagingRate'), practicesRate: d('practicesRate'),
    designMean: d('designMean'), creditsMean: d('creditsMean'), minutesMean: d('minutesMean'),
  };
}

// Effect: cli-plus-skills minus barebones, overall and per model. Null when either arm is missing.
export function armDiff(byArm) {
  const skill = byArm[SKILLS_ARM], base = byArm[BASE_ARM];
  if (!skill || !base) return null;
  const byModel = {};
  for (const m of Object.keys(skill.byModel)) byModel[m] = diffMetrics(skill.byModel[m], base.byModel[m]);
  return { arm: SKILLS_ARM, base: BASE_ARM, all: diffMetrics(skill.all, base.all), byModel };
}


// Per model: mean over apps of (cli-plus-skills minus barebones) for one rate, paired by app,
// with a 95% bootstrap interval over apps (5000 resamples). Apps missing either side are skipped.
export function pairedGap(perScenario, models, key = 'qualityRate', { resamples = 5000, seed = 1 } = {}) {
  const out = {};
  for (const m of models) {
    const xs = [];
    for (const s of perScenario) {
      const w = s.cells[SKILLS_ARM]?.byModel[m]?.[key], o = s.cells[BASE_ARM]?.byModel[m]?.[key];
      if (w != null && o != null) xs.push(w - o);
    }
    if (!xs.length) continue;
    const rand = mulberry32(seed);
    const boots = [];
    for (let i = 0; i < resamples; i++) {
      let sum = 0;
      for (let j = 0; j < xs.length; j++) sum += xs[Math.floor(rand() * xs.length)];
      boots.push(sum / xs.length);
    }
    boots.sort((a, b) => a - b);
    const lo = boots[Math.floor(resamples * 0.025)], hi = boots[Math.ceil(resamples * 0.975) - 1];
    out[m] = { mean: xs.reduce((a, b) => a + b, 0) / xs.length, ci: [lo, hi], apps: xs.length };
  }
  return out;
}

// Skill-loading track (agents runner): did the expected skill load for a prompt. One trial is one prompt on one
// model, with one check, `routing`, whose detail reads "status=<pass|partial|fail|n/a>; cohort=<prompt type>;
// loaded=<skills>". The dev and held-out cohorts come from `set`; the detail's cohort is the prompt type, not that.
export function routingOf(t) {
  const cohort = t.set === 'held-out' ? 'heldout' : 'dev';
  const variant = /--(novice|terse)$/.exec(t.scenario)?.[1] ?? 'base';
  const check = (t.checks ?? []).find((c) => c.id === 'routing');
  let status;
  if (t.outcome === 'timed-out') status = 'timeout';
  else if (t.outcome !== 'valid') status = 'harness-error';
  else status = /status=([^;]+)/.exec(check?.detail ?? '')?.[1]?.trim() ?? (check?.notMeasured ? 'n/a' : t.passed ? 'pass' : 'fail');
  return { cohort, variant, status };
}

// Routing pass rate per model, overall and per cohort. Scored statuses are pass, partial and fail (partial counts as
// scored, not passed); n/a, timeouts and harness errors are excluded and counted. Held-out paraphrases are left out,
// so each held-out scenario counts once, like a dev scenario.
export function skillLoading(trials) {
  const models = orderBy(trials.map((t) => t.model), MODEL_ORDER);
  const rows = trials.map((t) => ({ t, ...routingOf(t) }));
  const paraphrases = rows.filter((r) => r.cohort === 'heldout' && r.variant !== 'base').length;
  const kept = rows.filter((r) => !(r.cohort === 'heldout' && r.variant !== 'base'));
  const tally = (list) => {
    const n = { pass: 0, partial: 0, fail: 0, excluded: {} };
    for (const r of list) {
      if (r.status in n && r.status !== 'excluded') n[r.status]++;
      else n.excluded[r.status] = (n.excluded[r.status] ?? 0) + 1;
    }
    const scored = n.pass + n.partial + n.fail;
    return { ...n, scored, rate: ratio(n.pass, scored), ci: wilson(n.pass, scored) };
  };
  const byModel = {};
  for (const m of models) {
    const mine = kept.filter((r) => r.t.model === m);
    byModel[m] = { overall: tally(mine), dev: tally(mine.filter((r) => r.cohort === 'dev')), heldout: tally(mine.filter((r) => r.cohort === 'heldout')) };
  }
  return { models, byModel, trials: trials.length, prompts: kept.length, paraphrasesLeftOut: paraphrases, skills: orderBy(trials.map((t) => t.targetSkill).filter(Boolean), []) };
}

// targets: scenario -> target skill, for trials that don't carry `targetSkill` (see target-skills.json).
// The .NET target the agent's app built for, from the optional `app` object: "net8.0", "net10.0 self-contained", or "—".
export function dotnetTarget(t) {
  const tfm = t.app?.targetFramework;
  if (!tfm) return '—';
  const short = tfm.split('-')[0];
  return t.app.selfContained === true ? `${short} self-contained` : short;
}

// "net10.0 ×7, net8.0 ×2", most common first; null when no trial records a target.
export function dotnetTargetCounts(trials) {
  const counts = {};
  for (const t of trials) {
    const v = dotnetTarget(t);
    if (v !== '—') counts[v] = (counts[v] ?? 0) + 1;
  }
  const list = Object.entries(counts).sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  return list.length ? list.map(([v, n]) => `${v} ×${n}`).join(', ') : null;
}

// The headline family (spec §4.4), in the order the bottom line reads. Holm-corrected together. Technique checks
// (Modern WinUI practices, and packaging when the prompt doesn't ask for it) are compared but never labeled or put
// in the bottom line.
export const HEADLINE = [
  { key: 'worksRate', name: 'Built and launched' },
  { key: 'reqRate', name: 'Requirements met' },
  { key: 'qualityRate', name: 'User-facing quality' },
];
export const TECHNIQUE = [{ key: 'practicesRate', name: 'Modern WinUI practices' }, { key: 'packagingRate', name: 'Packaged app' }];
// Cost has no noise floor until an A/A run measures one, so it is shown per model but never labeled, and stays out
// of the Holm family.
export const COST_UNLABELED = 'Not labeled yet: no noise floor for cost until the A/A run.';

function headlineClaims(perScenario, models, trials, { provisional }) {
  const opts = { baseArm: BASE_ARM, withArm: SKILLS_ARM };
  const family = HEADLINE.map((h) => ({ ...h, ...compareMetric(perScenario, models, h.key, opts) }));
  const adj = holm(family.map((f) => f.pRaw));
  family.forEach((f, i) => {
    f.p = adj[i];
    f.label = claimLabel(f, { minUnits: MIN_APPS_FOR_LABEL, unit: 'app' });
  });
  const technique = TECHNIQUE.map((h) => ({ ...h, ...compareMetric(perScenario, models, h.key, opts) }));
  const perAttempt = { key: 'creditsMean', name: 'Credits per attempt', ratio: true, lowerIsBetter: true, note: COST_UNLABELED, ...compareMetric(perScenario, models, 'creditsMean', { ...opts, ratio: true, lowerIsBetter: true }) };
  const perWorking = { key: 'creditsPerWorking', name: 'Credits per working app', ratio: true, lowerIsBetter: true, note: COST_UNLABELED, perModel: {} };
  for (const m of models) {
    const arm = (a) => metrics(trials.filter((t) => t.arm === a && t.model === m));
    const o = arm(BASE_ARM), w = arm(SKILLS_ARM);
    if (!o.attempts || !w.attempts) continue;
    const iv = workingCostInterval(trials, m);
    const ratioNow = w.creditsPerWorking != null && o.creditsPerWorking ? w.creditsPerWorking / o.creditsPerWorking : null;
    perWorking.perModel[m] = {
      apps: costCells(trials, m).length, without: o.creditsPerWorking, with: w.creditsPerWorking,
      change: ratioNow ? Math.log(ratioNow) : null, ci95: iv ? [Math.log(iv.lo), Math.log(iv.hi)] : null,
    };
  }
  return { provisional, familySize: family.length, minUnits: MIN_APPS_FOR_LABEL, noiseFloor: NOISE_FLOOR, family, technique, cost: [perAttempt, perWorking], extremes: extremes(family, perAttempt) };
}

// Biggest win and biggest loss: one app on one model, over the headline rates. Separately, the biggest rise in credits
// per attempt, because cost is a headline measure too.
export function extremes(family, perAttempt) {
  const TIE = 0.005;
  const cells = [];
  for (const f of family) for (const [m, v] of Object.entries(f.perModel)) for (const x of v.cells) cells.push({ ...x, model: m, name: f.name });
  const best = cells.length ? cells.reduce((a, b) => (b.diff > a.diff ? b : a)) : null;
  const worst = cells.length ? cells.reduce((a, b) => (b.diff < a.diff ? b : a)) : null;
  const costCells = Object.entries(perAttempt?.perModel ?? {}).flatMap(([m, v]) => v.cells.map((x) => ({ ...x, model: m })));
  const costUp = costCells.length ? costCells.reduce((a, b) => (b.diff > a.diff ? b : a)) : null;
  return {
    win: best && best.diff > TIE ? best : null,
    loss: worst && worst.diff < -TIE ? worst : null,
    costUp: costUp && costUp.diff > TIE ? costUp : null,
  };
}

// Per-skill labels: a skill with MIN_SCENARIOS_FOR_CLAIM scenarios that loaded in at least half its target runs is
// compared on the pass rate of its scenarios, Benjamini-Hochberg-corrected across skills. Others keep their gate.
function skillClaims(activation, perScenario, models, { provisional }) {
  const eligible = activation.perSkill.filter((s) => !s.notMeasuredYet && !s.activationFailed);
  const stats = eligible.map((s) => compareMetric(perScenario.filter((x) => s.scenarios.includes(x.scenario)), models, 'passRate', { baseArm: BASE_ARM, withArm: SKILLS_ARM }));
  const adj = benjaminiHochberg(stats.map((x) => x.pRaw));
  eligible.forEach((s, i) => {
    const st = { ...stats[i], p: adj[i] };
    s.claim = { provisional, n: st.n, p: st.p, wtl: st.wtl, effect: st.effect, ci95: st.ci95, label: claimLabel(st, { minUnits: MIN_SCENARIOS_FOR_CLAIM, unit: 'scenario' }) };
  });
}

export function aggregateBenchmark(trials, { targets = {}, provisional = false } = {}) {
  const arms = orderBy(trials.map((t) => t.arm), ARM_ORDER);
  const models = orderBy(trials.map((t) => t.model), MODEL_ORDER);
  const scenarios = orderBy(trials.map((t) => t.scenario), []);
  const headline = byArmModel(trials, arms, models);

  const perScenario = scenarios.map((scenario) => {
    const st = trials.filter((t) => t.scenario === scenario);
    const cells = byArmModel(st, arms, models);
    const flags = scenarioFlags(cells, arms, models);
    return { scenario, set: st[0].set ?? null, cells, flags, sanity: flags.some((f) => f.kind === 'sanity'), effect: armDiff(cells) };
  });

  const sanityScenarios = perScenario.filter((s) => s.sanity).map((s) => s.scenario);
  const headlineExcludingSanity = byArmModel(trials.filter((t) => !sanityScenarios.includes(t.scenario)), arms, models);

  const notValid = trials
    .filter((t) => t.outcome !== 'valid')
    .map((t) => ({ file: t.file ?? null, scenario: t.scenario, arm: t.arm, model: t.model, trial: t.trial, outcome: t.outcome, error: t.error ?? null, credits: credits(t), minutes: minutes(t), dotnetTarget: dotnetTarget(t) }));

  const activation = skillActivation(trials, targets);
  const claims = trials[0]?.benchmark === 'apps' ? headlineClaims(perScenario, models, trials, { provisional }) : null;
  skillClaims(activation, perScenario, models, { provisional });

  return {
    arms,
    models,
    scenarios,
    outcomeNames: orderBy(trials.map((t) => t.outcome), ['valid', 'app-failed', 'build-failed', 'timed-out', 'harness-error', 'asked-before-admin']),
    launchLevelNames: orderBy(Object.keys(metrics(trials).launchLevels), ['0', '1', '2', '3', 'not measured']),
    notMeasuredNames: Object.keys(metrics(trials).notMeasuredChecks).sort(),
    trialCount: trials.length,
    headline,
    headlineExcludingSanity,
    effect: armDiff(headline),
    costRatio: costRatio(headline),
    costBottomLine: costBottomLine(headline, models, trials),
    pairedQualityGap: pairedGap(perScenario, models, 'qualityRate'),
    effectExcludingSanity: armDiff(headlineExcludingSanity),
    sanityScenarios,
    perScenario,
    notValid,
    claims,
    dotnetTargets: dotnetTargetCounts(trials),
    skills: usageByArm(trials, arms, 'skills', 'name'),
    activation,
    qualityTopics: qualityTopics(trials, arms),
    winappCommands: usageByArm(trials, arms, 'winappCommands', 'command'),
    scoringVersions: orderBy(trials.map((t) => (t.scoringVersion == null ? 'not recorded' : String(t.scoringVersion))), []),
    winappVersions: orderBy(trials.map((t) => t.winappVersion).filter(Boolean), []),
    // Run info per benchmark, so an entry that merges runs from different commits shows them.
    commits: orderBy(trials.map((t) => t.commit).filter(Boolean), []),
    // Optional: the commit the plugins came from, when the harness records it.
    pluginsCommits: orderBy(trials.map((t) => t.pluginsCommit).filter(Boolean), []),
    firstStartedAt: trials.map((t) => t.startedAt).filter(Boolean).sort()[0] ?? null,
    lastStartedAt: trials.map((t) => t.startedAt).filter(Boolean).sort().at(-1) ?? null,
  };
}

// Aggregates one dropdown entry. `id` is the --label when one was given, otherwise the
// release folder name. `release` is the release value the trials share, or null if mixed.
// targetSkills: { apps: { scenario: skill }, tasks: { ... } }, used when trials lack `targetSkill`.
export function aggregateRelease(id, allTrials, { label = null, targetSkills = {} } = {}) {
  // A/A noise copies never count toward a result.
  const trials = allTrials.filter((t) => !t.noiseCopy);
  const releaseValues = orderBy(trials.map((t) => t.release), []);
  const started = trials.map((t) => t.startedAt).filter(Boolean).sort();
  const benchmarks = {};
  for (const name of orderBy(trials.map((t) => t.benchmark), ['apps', 'tasks']).filter((n) => n === 'apps' || n === 'tasks')) {
    benchmarks[name] = aggregateBenchmark(trials.filter((t) => t.benchmark === name), { targets: targetSkills[name] ?? {}, provisional: releaseValues.includes('dev') });
  }
  return {
    id,
    label,
    release: releaseValues.length === 1 ? releaseValues[0] : null,
    releases: releaseValues,
    commits: orderBy(trials.map((t) => t.commit).filter(Boolean), []),
    models: orderBy(trials.map((t) => t.model), MODEL_ORDER),
    firstStartedAt: started[0] ?? null,
    lastStartedAt: started.at(-1) ?? null,
    trialCount: trials.length,
    benchmarks,
    skillLoading: trials.some((t) => t.benchmark === 'skill-loading') ? skillLoading(trials.filter((t) => t.benchmark === 'skill-loading')) : null,
  };
}
